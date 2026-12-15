using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.RegularExpressions;

namespace Pinmeld.Api.Features.Assistant;

/// <summary>
/// What the server's model is told: the same instructions and messages as Claude Code gets on people's own computers
/// (claude-plugin/improve/pinmeld-claude-host.mjs; a client test keeps the copies here the same), without telling the
/// model it's Claude.
/// </summary>
public static partial class AssistantPrompts
{
    /// <summary>The most of a chat's earlier turns passed on, in characters: the newest are kept.</summary>
    public const int MaxHistory = 100_000;

    public static string Improve { get; } = Read("improve-prompt.txt");

    public static string Chat { get; } = Read("chat-prompt.txt")
        .Replace("You are Claude, inside Pinmeld", "You are the assistant inside Pinmeld", StringComparison.Ordinal);

    private static string Read(string name)
    {
        using var stream = typeof(AssistantPrompts).Assembly.GetManifestResourceStream($"Pinmeld.Api.Assistant.{name}")
            ?? throw new InvalidOperationException($"The assistant's {name} isn't built in.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>"qwen3:14b" → "Qwen3", as @pinmeld/claude's assistantName: letters, digits and . _ + - only, as "via" allows.</summary>
    public static string NameOf(string model)
    {
        var last = model.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        var kept = NotAllowedInName().Replace(last.Split(':')[0], "");
        kept = kept.TrimStart('.', '_', '+', '-');
        kept = kept.Length > 40 ? kept[..40] : kept;
        return kept.Length == 0 ? "The model" : char.ToUpperInvariant(kept[0]) + kept[1..];
    }

    [GeneratedRegex("[^A-Za-z0-9._+-]")]
    private static partial Regex NotAllowedInName();

    private static string? Cut(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length > max ? value[..max] : value;

    /// <summary>The draft and its page, each part in a tag of its own (capped as the extension caps them).</summary>
    public static string ForImprove(AssistantImproveRequest request)
    {
        var parts = new List<string>();
        void Add(string tag, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                parts.Add($"<{tag}>\n{value}\n</{tag}>");
            }
        }

        var page = request.Page;
        Add("page_url", Cut(request.Url, 2000));
        Add("page_title", Cut(page?.Title, 300));
        Add("page_description", Cut(page?.Description, 500));
        if (page?.Outline is { Count: > 0 } outline)
        {
            Add("page_headings", string.Join("\n", outline.Take(40).Select(h => Cut(h, 200)).OfType<string>()));
        }

        Add("section_text", Cut(page?.Section, 4000));
        if (page?.Element is { } element)
        {
            var about = new[] { $"tag: {Cut(element.Tag, 40)}", $"selector: {Cut(element.Selector, 1000)}", Cut(element.Label, 300) is { } label ? $"label: {label}" : null };
            Add("element", string.Join("\n", about.OfType<string>()));
            Add("element_text", Cut(element.Text, 3000));
            Add("element_html", Cut(element.Html, 3000));
        }

        Add("highlighted_text", Cut(page?.Quote, 1000));
        Add("draft", request.Text);
        return string.Join("\n", parts);
    }

    /// <summary>One chat turn: what was attached, then what the person wrote.</summary>
    public static string ForChat(string message, string? context)
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(context))
        {
            text.Append("<attached>\n").Append(context).Append("\n</attached>\n");
        }

        return text.Append("<message>\n").Append(message).Append("\n</message>").ToString();
    }

    /// <summary>The messages for a chat turn: the instructions, the newest earlier turns that fit, then this one.</summary>
    public static List<AssistantMessage> ChatMessages(AssistantChatRequest request)
    {
        var kept = new List<AssistantMessage>();
        var size = 0;
        foreach (var turn in (request.History ?? []).Reverse())
        {
            if (turn is null || turn.Text is null || (turn.Role != "user" && turn.Role != "assistant"))
            {
                continue;
            }

            size += turn.Text.Length + (turn.Role == "user" ? turn.Context?.Length ?? 0 : 0);
            if (size > MaxHistory)
            {
                break;
            }

            kept.Insert(0, turn.Role == "user"
                ? new AssistantMessage("user", ForChat(turn.Text, turn.Context))
                : new AssistantMessage("assistant", turn.Text));
        }

        // An answer whose question didn't fit goes too: some APIs refuse a conversation the assistant begins.
        while (kept.Count > 0 && kept[0].Role == "assistant")
        {
            kept.RemoveAt(0);
        }

        return [new AssistantMessage("system", Chat), .. kept, new AssistantMessage("user", ForChat(request.Message!.Trim(), request.Context))];
    }
}

/// <summary>A message to the model, as OpenAI-compatible APIs take it.</summary>
public sealed record AssistantMessage(string Role, string Content);

public sealed record AssistantImproveRequest(
    [property: Required, StringLength(10_000)] string? Text,
    [property: StringLength(2000)] string? Url = null,
    AssistantPage? Page = null);

/// <summary>The page around a comment (see the extension's PageForImprove). Long fields are cut, not refused.</summary>
public sealed record AssistantPage(string? Title, string? Description, IReadOnlyList<string>? Outline, string? Section, AssistantElement? Element, string? Quote);

public sealed record AssistantElement(string? Tag, string? Selector, string? Label, string? Text, string? Html);

/// <param name="Context">What's attached with this message (threads, the page), as text.</param>
/// <param name="History">The turns before this one, oldest first (the server keeps no chats).</param>
public sealed record AssistantChatRequest(
    [property: Required, StringLength(10_000)] string? Message,
    [property: StringLength(60_000)] string? Context = null,
    [property: MaxLength(200)] IReadOnlyList<AssistantTurn>? History = null);

/// <param name="Role">"user" or "assistant".</param>
public sealed record AssistantTurn(string Role, [property: StringLength(60_000)] string? Text, [property: StringLength(60_000)] string? Context = null);

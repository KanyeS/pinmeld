using System.Text.RegularExpressions;

namespace Pinmeld.Domain.Docs;

/// <summary>
/// A <c>[[link]]</c> found in markdown or a comment. Exactly one of <see cref="Target"/>, <see cref="CommentId"/>,
/// <see cref="TaskKey"/> and <see cref="FigmaFileKey"/> is set.
/// </summary>
/// <param name="Target">The doc as written: <c>Title</c> or <c>Folder/Title</c>.</param>
/// <param name="Heading">After <c>#</c>, if any.</param>
/// <param name="Alias">After <c>|</c>, if any: the text to show.</param>
/// <param name="TaskKey">For <c>[[task:WEB-12]]</c>: the task's key, in capitals.</param>
/// <param name="FigmaFileKey">For <c>[[figma:KEY/12:34]]</c>: the Figma file, with the frame in <see cref="FigmaNodeId"/>.</param>
public sealed record WikiLink(
    string? Target, string? Heading, string? Alias, Guid? CommentId, bool Embed, string? TaskKey = null, string? FigmaFileKey = null, string? FigmaNodeId = null)
{
    /// <summary>The lowercase key used to find the doc: <c>title</c> or <c>folder/title</c>.</summary>
    public string? Key => Target?.ToLowerInvariant();

    /// <summary>For a task link, its key's prefix (<c>WEB</c>): the kanban it's on.</summary>
    public string? TaskPrefix => TaskKey?[..TaskKey.LastIndexOf('-')];
}

/// <summary>
/// Finds links and tags in markdown, following Obsidian's syntax:
/// <list type="bullet">
/// <item><c>[[Title]]</c>, <c>[[Folder/Title]]</c>, <c>[[Title#Heading]]</c>, <c>[[Title|shown text]]</c>, and <c>![[...]]</c> to embed.</item>
/// <item><c>[[comment:&lt;id&gt;]]</c> links a page comment; <c>[[task:WEB-12]]</c> a task on a kanban; <c>![[figma:KEY/12:34]]</c> shows a Figma frame.</item>
/// <item><c>![[metric:Name]]</c> and <c>![[snapshot:&lt;id&gt;]]</c> are charts, not links (see <see cref="SnapshotIds"/>);
/// <c>![[table:Source/schema.table]]</c> and <c>![[schema:Source]]</c> are a data source's tables, and <c>![[feed:https://…]]</c> a feed: not links either.</item>
/// <item><c>#tag</c> and <c>#nested/tag</c>, at the start of a line or after a space; not headings, not all digits.</item>
/// </list>
/// Nothing inside fenced code blocks or inline code counts. The client has the same rules (<c>docMarkdown.ts</c>).
/// </summary>
public static partial class DocMarkdown
{
    public const string CommentPrefix = "comment:";

    public const string TaskPrefix = "task:";

    /// <summary>
    /// <c>![[metric:Name]]</c> and <c>![[snapshot:&lt;id&gt;]]</c> are charts, and <c>![[table:...]]</c> and <c>![[schema:...]]</c>
    /// a data source's tables, drawn by the viewer; <c>![[feed:https://…]]</c> is an RSS or Atom feed's entries, and
    /// <c>[[countdown:2027-01-31 17:00]]</c> a countdown, and <c>![[video:https://…]]</c> a video. Never links to docs.
    /// </summary>
    public static readonly string[] ChartPrefixes = ["metric:", "snapshot:", "table:", "schema:", "feed:", "countdown:", "video:"];

    public const string FigmaPrefix = "figma:";

    /// <summary>The Figma frames a doc shows (<c>![[figma:…]]</c>): file key and node id.</summary>
    public static IReadOnlyList<(string FileKey, string NodeId)> FigmaFrames(string? markdown) =>
        [.. Extract(markdown).Links.Where(l => l.Embed && l.FigmaFileKey is not null).Select(l => (l.FigmaFileKey!, l.FigmaNodeId!)).Distinct()];

    public static (IReadOnlyList<WikiLink> Links, IReadOnlyList<string> Tags) Extract(string? markdown)
    {
        var links = new List<WikiLink>();
        var tags = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var line in ProseLines(markdown ?? ""))
        {
            foreach (Match m in LinkPattern().Matches(line))
            {
                if (Parse(m.Groups["inner"].Value, m.Groups["embed"].Success) is { } link)
                {
                    links.Add(link);
                }
            }

            // Tags can't come from inside a link.
            foreach (Match m in TagPattern().Matches(LinkPattern().Replace(line, " ")))
            {
                var tag = m.Groups["tag"].Value.TrimEnd('/');
                if (tag.Length > 0 && !tag.All(c => char.IsAsciiDigit(c) || c is '/' or '-' or '_'))
                {
                    tags.Add(tag.ToLowerInvariant());
                }
            }
        }

        return (links, [.. tags]);
    }

    /// <summary>
    /// Rewrites the doc links in plain text (a comment body) whose target <paramref name="newTarget"/> returns a new name for,
    /// keeping headings, aliases and embeds. Used when a linked doc is renamed or moved.
    /// </summary>
    public static string RewriteLinks(string text, Func<WikiLink, string?> newTarget) =>
        LinkPattern().Replace(text, m =>
        {
            var link = Parse(m.Groups["inner"].Value, m.Groups["embed"].Success);
            if (link?.Target is null || newTarget(link) is not { } target)
            {
                return m.Value;
            }

            return $"{(link.Embed ? "!" : "")}[[{target}{(link.Heading is null ? "" : "#" + link.Heading)}{(link.Alias is null ? "" : "|" + link.Alias)}]]";
        });

    /// <summary>The frozen charts (<c>![[snapshot:&lt;id&gt;]]</c>) in markdown, outside code, in order and once each.</summary>
    public static IReadOnlyList<Guid> SnapshotIds(string? markdown)
    {
        var ids = new List<Guid>();
        foreach (var line in ProseLines(markdown ?? ""))
        {
            foreach (Match m in LinkPattern().Matches(line))
            {
                var inner = m.Groups["inner"].Value;
                var pipe = inner.IndexOf('|', StringComparison.Ordinal);
                inner = (pipe >= 0 ? inner[..pipe] : inner).Trim();
                if (inner.StartsWith("snapshot:", StringComparison.OrdinalIgnoreCase)
                    && Guid.TryParse(inner["snapshot:".Length..].Trim(), out var id) && !ids.Contains(id))
                {
                    ids.Add(id);
                }
            }
        }

        return ids;
    }

    /// <summary>The links in plain text, such as a comment body. Comments have no code blocks, but backticks still exclude.</summary>
    public static IReadOnlyList<WikiLink> Links(string? text) => Extract(text).Links;

    private static WikiLink? Parse(string inner, bool embed)
    {
        string? alias = null;
        var pipe = inner.IndexOf('|', StringComparison.Ordinal);
        if (pipe >= 0)
        {
            alias = inner[(pipe + 1)..].Trim();
            inner = inner[..pipe];
        }

        inner = inner.Trim();
        if (inner.StartsWith(CommentPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return Guid.TryParse(inner[CommentPrefix.Length..].Trim(), out var id) ? new WikiLink(null, null, alias, id, embed) : null;
        }

        if (inner.StartsWith(FigmaPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var frame = FigmaFrame().Match(inner[FigmaPrefix.Length..].Trim());
            return frame.Success
                ? new WikiLink(null, null, string.IsNullOrEmpty(alias) ? null : alias, null, embed, null, frame.Groups[1].Value, frame.Groups[2].Value.Replace('-', ':'))
                : null;
        }

        if (inner.StartsWith(TaskPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var key = inner[TaskPrefix.Length..].Trim().ToUpperInvariant();
            return TaskKey().IsMatch(key) ? new WikiLink(null, null, string.IsNullOrEmpty(alias) ? null : alias, null, embed, key) : null;
        }

        if (ChartPrefixes.Any(p => inner.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
        {
            return null;
        }

        string? heading = null;
        var hash = inner.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            heading = inner[(hash + 1)..].Trim();
            inner = inner[..hash].Trim();
        }

        // [[#Heading]] links within the same doc: not a link to another doc.
        if (inner.Length == 0)
        {
            return null;
        }

        var target = string.Join('/', inner.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (target.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            target = target[..^3];
        }

        return target.Length is 0 or > Doc.MaxFolderLength + Doc.MaxTitleLength ? null
            : new WikiLink(target, string.IsNullOrEmpty(heading) ? null : heading, string.IsNullOrEmpty(alias) ? null : alias, null, embed);
    }

    /// <summary>The lines outside fenced code blocks, with inline code blanked out.</summary>
    private static IEnumerable<string> ProseLines(string markdown)
    {
        string? fence = null;
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var trimmed = line.TrimStart();
            if (fence is null && (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)))
            {
                fence = trimmed[..3];
                continue;
            }

            if (fence is not null)
            {
                if (trimmed.StartsWith(fence, StringComparison.Ordinal))
                {
                    fence = null;
                }

                continue;
            }

            yield return InlineCode().Replace(line, m => new string(' ', m.Length));
        }
    }

    [GeneratedRegex(@"(?<embed>!)?\[\[(?<inner>[^\[\]\n]+?)\]\]")]
    private static partial Regex LinkPattern();

    [GeneratedRegex(@"(?<=^|\s)#(?<tag>[\p{L}\p{N}_/-]+)")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"(`+)[^`]*?\1")]
    private static partial Regex InlineCode();

    /// <summary>A task's key: its kanban's prefix (2–10 capitals or digits, starting with a letter), a dash and a number.</summary>
    [GeneratedRegex("^[A-Z][A-Z0-9]{1,9}-[0-9]{1,9}$")]
    private static partial Regex TaskKey();

    /// <summary><c>KEY/12:34</c>, or <c>KEY/12-34</c> as Figma's addresses write node ids. The same as the client's.</summary>
    [GeneratedRegex(@"^([A-Za-z0-9]{10,64})/(I?\d+[:-]\d+(?:;\d+[:-]\d+)*)$")]
    private static partial Regex FigmaFrame();
}

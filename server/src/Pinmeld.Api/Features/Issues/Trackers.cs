using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Issues;

namespace Pinmeld.Api.Features.Issues;

/// <summary>The non-secret settings of a tracker connection.</summary>
public sealed record TrackerSettings(string? Owner = null, string? Repo = null, string? ApiUrl = null,
    string? Site = null, string? ProjectKey = null, string? IssueType = null, string? Email = null, string? TeamId = null);

public sealed record CreatedIssue(string ExternalId, string Key, string Url);

/// <summary>An issue that already exists in the tracker, found by search or by its address or number.</summary>
/// <param name="State">Open or closed; a pull request can also be merged.</param>
/// <param name="Recent">Linked to a comment recently in this tracker (by you first): offered before searching.</param>
public sealed record FoundIssue(string ExternalId, string Key, string Title, string Url,
    [property: AllowedValues(IssueStates.Open, IssueStates.Closed, IssueStates.Merged)] string State, bool Recent = false);

/// <summary>A comment on a tracker issue. <see cref="Body"/> is plain text or markdown.</summary>
public sealed record TrackerComment(string ExternalId, string AuthorName, string? AuthorUrl, string Body, DateTime CreatedAt, DateTime UpdatedAt);

/// <summary>
/// How to sign requests to a tracker: a shared token, in the tracker's own scheme (GitHub's token, GitLab's
/// <c>PRIVATE-TOKEN</c>, Jira's email and API token, Linear's API key, Azure DevOps' personal access token), or someone's own
/// OAuth access token (<see cref="OAuth"/>), sent as a bearer token. <see cref="ApiBase"/> replaces the API's address where
/// OAuth needs another (Jira: <c>https://api.atlassian.com/ex/jira/&lt;cloud id&gt;</c>).
/// </summary>
internal sealed record TrackerAuth(string Token, bool OAuth = false, string? ApiBase = null)
{
    public static implicit operator TrackerAuth(string token) => new(token);

    public static TrackerAuth FromString(string token) => new(token);
}

/// <summary>Talks to one issue tracker. Methods throw with a readable message when the tracker refuses.</summary>
internal interface IIssueTracker
{
    Task TestAsync(TrackerSettings settings, TrackerAuth token, CancellationToken ct);

    Task<CreatedIssue> CreateAsync(TrackerSettings settings, TrackerAuth token, string title, string markdown, CancellationToken ct);

    /// <summary><see cref="IssueStates.Open"/> or <see cref="IssueStates.Closed"/>.</summary>
    Task<string> StateAsync(TrackerSettings settings, TrackerAuth token, string externalId, CancellationToken ct);

    Task CloseAsync(TrackerSettings settings, TrackerAuth token, string externalId, CancellationToken ct);

    /// <summary>
    /// The issue a pasted address or number points to (<c>#12</c>, <c>12</c>, <c>ABC-12</c>, <c>ENG-5</c>, or its URL).
    /// Throws <see cref="InvalidOperationException"/> when the reference belongs to another repository or project.
    /// </summary>
    Task<FoundIssue> GetAsync(TrackerSettings settings, TrackerAuth token, string reference, CancellationToken ct);

    /// <summary>Up to 10 open issues whose title matches <paramref name="query"/>, recently updated first; all open ones if it's empty.</summary>
    Task<IReadOnlyList<FoundIssue>> SearchAsync(TrackerSettings settings, TrackerAuth token, string query, CancellationToken ct);

    /// <summary>The issue's comments added or edited after <paramref name="since"/> (all of them, up to 100, when null), oldest first.</summary>
    Task<IReadOnlyList<TrackerComment>> CommentsAsync(TrackerSettings settings, TrackerAuth token, string externalId, DateTime? since, CancellationToken ct);

    /// <summary>Posts a comment on the issue; returns the comment's id.</summary>
    Task<string> AddCommentAsync(TrackerSettings settings, TrackerAuth token, string externalId, string markdown, CancellationToken ct);
}

/// <summary>A status issues can be in, and the kind of status it is: todo, doing or done (Jira's status categories).</summary>
internal sealed record BoardStatus(string Id, string Name, string Category);

/// <summary>A link from one issue to another: blocks, relates, duplicates or clones, from <see cref="BoardIssue"/>'s side.</summary>
internal sealed record BoardLink(string Type, string OtherKey, bool Outward);

/// <summary>An issue as a kanban task sees it. <see cref="Description"/> is plain text; dates are yyyy-mm-dd.</summary>
internal sealed record BoardIssue(
    string Id, string Key, string Url, string Title, string Description, string StatusId, string StatusCategory, string? AssigneeAccountId,
    string? AssigneeName, string? Due, IReadOnlyList<string> Labels, string? Priority, string Type, string? ParentKey, DateTime Updated,
    IReadOnlyList<BoardLink> Links);

/// <summary>Fields to change on an issue; null leaves one as it is. <see cref="Due"/> and <see cref="Assignee"/> are set (or cleared) when their Set flag is.</summary>
internal sealed record BoardChange(
    string? Title = null, string? Description = null, bool SetDue = false, string? Due = null, IReadOnlyList<string>? Labels = null, string? Priority = null,
    bool SetAssignee = false, string? Assignee = null)
{
    public bool IsEmpty => Title is null && Description is null && !SetDue && Labels is null && Priority is null && !SetAssignee;
}

/// <summary>A tracker whose project can be kept in step with a kanban board (Jira).</summary>
internal interface IBoardSync
{
    Task<IReadOnlyList<BoardStatus>> StatusesAsync(TrackerSettings settings, TrackerAuth token, CancellationToken ct);

    /// <summary>The project's issues changed in the last <paramref name="minutes"/> minutes (null: the open ones, and those done in the last 30 days), at most 500.</summary>
    Task<IReadOnlyList<BoardIssue>> ChangedAsync(TrackerSettings settings, TrackerAuth token, int? minutes, CancellationToken ct);

    Task UpdateAsync(TrackerSettings settings, TrackerAuth token, string key, BoardChange change, CancellationToken ct);

    /// <summary>Moves the issue into the status, by whichever of its workflow's transitions leads there.</summary>
    Task TransitionAsync(TrackerSettings settings, TrackerAuth token, string key, string statusId, CancellationToken ct);

    /// <summary>Links two issues: <paramref name="fromKey"/> blocks (relates to, duplicates, clones) <paramref name="toKey"/>.</summary>
    Task LinkAsync(TrackerSettings settings, TrackerAuth token, string type, string fromKey, string toKey, CancellationToken ct);

    /// <summary>The tracker's account for this email address, if it has one it shows.</summary>
    Task<string?> FindAccountAsync(TrackerSettings settings, TrackerAuth token, string email, CancellationToken ct);

    /// <summary>A new issue of this kind of task (task, bug, story, epic), under <paramref name="parentKey"/> when it's a sub-task.</summary>
    Task<CreatedIssue> CreateTaskAsync(TrackerSettings settings, TrackerAuth token, string title, string description, string type, string? parentKey, CancellationToken ct);
}

/// <summary>A tracker whose projects have their own issue types (Azure DevOps work item types, Jira issue types).</summary>
internal interface IIssueTypes
{
    /// <summary>The types issues can be created as in the project, in the tracker's order; hidden types and sub-tasks left out.</summary>
    Task<IReadOnlyList<string>> IssueTypesAsync(TrackerSettings settings, TrackerAuth token, CancellationToken ct);
}

/// <summary>A tracker that can create an issue under another: a Jira sub-task (or an issue in an epic), an Azure DevOps child work item.</summary>
internal interface IChildIssues
{
    /// <param name="parentExternalId">The parent's <see cref="FoundIssue.ExternalId"/>, from <see cref="IIssueTracker.GetAsync"/>.</param>
    Task<CreatedIssue> CreateUnderAsync(TrackerSettings settings, TrackerAuth token, string title, string markdown, string parentExternalId, CancellationToken ct);
}

/// <summary>
/// Pull requests (GitLab: merge requests) in the connection's repository or project: GitHub, GitLab, Forgejo, Azure DevOps.
/// Numbers here are the tracker's own (<c>12</c>), without Pinmeld's <c>pr:</c> prefix.
/// </summary>
internal interface IPullRequests
{
    /// <summary>The pull request a pasted address or number points to. Throws when it's in another repository or project.</summary>
    Task<FoundIssue> GetPullRequestAsync(TrackerSettings settings, TrackerAuth token, string reference, CancellationToken ct);

    /// <summary>Up to 10 open pull requests whose title matches <paramref name="query"/>, recently updated first; all open ones if it's empty.</summary>
    Task<IReadOnlyList<FoundIssue>> SearchPullRequestsAsync(TrackerSettings settings, TrackerAuth token, string query, CancellationToken ct);

    /// <summary><see cref="IssueStates.Open"/>, <see cref="IssueStates.Merged"/> or <see cref="IssueStates.Closed"/> (closed without merging).</summary>
    Task<string> PullRequestStateAsync(TrackerSettings settings, TrackerAuth token, string number, CancellationToken ct);

    /// <summary>Posts a comment on the pull request; returns its id, to edit it later.</summary>
    Task<string> AddPullRequestCommentAsync(TrackerSettings settings, TrackerAuth token, string number, string markdown, CancellationToken ct);

    Task EditPullRequestCommentAsync(TrackerSettings settings, TrackerAuth token, string number, string commentId, string markdown, CancellationToken ct);
}

/// <summary>
/// A file to put in an issue: the screenshot, the full-page screenshot, a video. <see cref="Label"/> heads it in the text.
/// Its bytes are read only when it's sent (<see cref="ContentAsync"/>), and streamed: a comment's files can come to 58 MB,
/// and loading them all for each issue ran the server out of memory with a few issues being made at once.
/// </summary>
internal sealed record IssueFile(string Label, string FileName, string ContentType, long Size, Func<CancellationToken, Task<Stream>> Open)
{
    public bool IsImage => ContentType.StartsWith("image/", StringComparison.Ordinal);

    /// <summary>The file as a request body, read from where it's kept as it's sent. Each call opens it afresh, so a retry can send it again.</summary>
    public async Task<HttpContent> ContentAsync(string contentType, CancellationToken ct)
    {
        var content = new StreamContent(await Open(ct), 81920);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        content.Headers.ContentLength = Size;
        return content;
    }

    /// <summary>Markdown showing the file at <paramref name="url"/>: an image inline, anything else as a link.</summary>
    public string Markdown(string url) => IsImage ? $"![{Label}]({url})" : $"[{Label}]({url})";
}

/// <summary>
/// A tracker that takes files, so they're kept and served by the tracker. <see cref="Upfront"/>: uploaded before the issue
/// (or note) is written, and shown in it (GitLab, Azure DevOps, Linear). Otherwise attached to the issue once it exists
/// (Jira, Forgejo). GitHub takes none: its issues link to Pinmeld's copy.
/// </summary>
internal interface IIssueFiles
{
    bool Upfront { get; }

    /// <summary>
    /// Upfront: uploads the file and returns the Markdown that shows it. Otherwise attaches it to
    /// <paramref name="issueExternalId"/> and returns null.
    /// </summary>
    Task<string?> UploadAsync(TrackerSettings settings, TrackerAuth token, string? issueExternalId, IssueFile file, CancellationToken ct);
}

internal sealed class Trackers(IHttpClientFactory httpClients)
{
    public IIssueTracker For(string kind) => kind switch
    {
        TrackerKinds.GitHub => new GitHubTracker(httpClients),
        TrackerKinds.Jira => new JiraTracker(httpClients),
        TrackerKinds.Linear => new LinearTracker(httpClients),
        TrackerKinds.AzureDevOps => new AzureDevOpsTracker(httpClients),
        TrackerKinds.GitLab => new GitLabTracker(httpClients),
        TrackerKinds.Forgejo => new ForgejoTracker(httpClients),
        _ => throw new InvalidOperationException($"Unknown tracker {kind}."),
    };

    /// <summary>A multipart form with one file, under <paramref name="field"/>.</summary>
    internal static async Task<MultipartFormDataContent> FileFormAsync(string field, IssueFile file, CancellationToken ct) =>
        new() { { await file.ContentAsync(file.ContentType, ct), field, file.FileName } };

    internal static async Task<JsonNode?> SendAsync(IHttpClientFactory factory, HttpRequestMessage request, CancellationToken ct)
    {
        using var client = factory.CreateClient(Notifications.NotificationDispatcher.HttpClientName);
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            var detail = text.Length > 200 ? text[..200] + "…" : text;
            throw new HttpRequestException((int)response.StatusCode switch
            {
                401 or 403 => $"The tracker refused the token ({(int)response.StatusCode}). Check it has access. {detail}",
                404 => $"Not found (404). Check the repository, project or team. {detail}",
                _ => $"The tracker answered {(int)response.StatusCode}: {detail}",
            }, null, response.StatusCode);
        }

        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    internal static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    internal static StringContent Json(object body, string mediaType) => new(JsonSerializer.Serialize(body), Encoding.UTF8, mediaType);

    /// <summary>The issue number in <c>#12</c>, <c>12</c>, or an address whose path matches <paramref name="pathPattern"/> followed by <c>/12</c>.</summary>
    /// <param name="pathPattern">A regular expression for the path before the number, such as the escaped <c>/acme/shop/issues</c>.</param>
    /// <param name="where">Names the repository or project in the error, such as <c>acme/shop</c>.</param>
    internal static string IssueNumber(string reference, string pathPattern, string where, string noun = "issue")
    {
        var text = reference.Trim();
        // GitLab and Azure DevOps write merge and pull requests as !12.
        if (noun != "issue" && Regex.Match(text, @"^!(\d{1,12})$") is { Success: true } bang)
        {
            return bang.Groups[1].Value;
        }

        if (Regex.Match(text, @"^#?(\d{1,12})$") is { Success: true } plain)
        {
            return plain.Groups[1].Value;
        }

        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var path = Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/');
            if (Regex.Match(path, $"^{pathPattern}/(\\d{{1,12}})(?:/.*)?$", RegexOptions.IgnoreCase) is { Success: true } inUrl)
            {
                return inUrl.Groups[1].Value;
            }

            throw new InvalidOperationException($"That address isn't {(noun == "issue" ? "an" : "a")} {noun} in {where}.");
        }

        throw new InvalidOperationException($"Give the {noun}'s number, such as #12, or its address.");
    }

    /// <summary>The path of an instance address, for instances served under a folder (<c>https://acme.com/git</c> → <c>/git</c>).</summary>
    internal static string SitePath(string? site) =>
        site is { Length: > 0 } && Uri.TryCreate(site, UriKind.Absolute, out var uri) ? Uri.UnescapeDataString(uri.AbsolutePath).TrimEnd('/') : "";

    /// <summary>A timestamp from a tracker, in UTC. Accepts ISO 8601, including Jira's <c>+0000</c> offsets.</summary>
    internal static DateTime Time(JsonNode? node)
    {
        var text = node?.GetValue<string>();
        if (text is null)
        {
            return DateTime.UnixEpoch;
        }

        text = Regex.Replace(text, @"([+-]\d{2})(\d{2})$", "$1:$2");
        return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).UtcDateTime;
    }

    /// <summary>A UTC timestamp as ISO 8601 with a Z, for trackers' <c>since</c> filters.</summary>
    internal static string Iso(DateTime time) =>
        DateTime.SpecifyKind(time, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>The id a tracker gives as a number or a string, as a string.</summary>
    internal static string Id(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<long>(out var n) => n.ToString(CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<string>(out var t) => t,
        _ => throw new InvalidOperationException("The tracker's answer had no id."),
    };

    /// <summary>HTML (Azure DevOps comments and descriptions) as plain text: line breaks kept, tags dropped, entities decoded.</summary>
    internal static string TextFromHtml(string html)
    {
        var text = HtmlTokens.Text(html, tag => tag.IsStart("br") || LineEnds.Any(tag.IsEnd) ? "\n" : "");
        return Regex.Replace(text, "\n{3,}", "\n\n").Trim();
    }

    /// <summary>Elements whose end ends a line.</summary>
    private static readonly string[] LineEnds = ["p", "div", "li", "h1", "h2", "h3", "h4", "h5", "h6"];

    /// <summary>Line breaks are kept and bare addresses become links, as in a comment; HTML is shown as written.</summary>
    private static readonly MarkdownPipeline ToHtml = new MarkdownPipelineBuilder().DisableHtml().UseSoftlineBreakAsHardlineBreak().UseAutoLinks().Build();

    /// <summary>Markdown as HTML, for trackers that take HTML. Only web and email addresses become links, and only web ones pictures.</summary>
    internal static string HtmlFromText(string text)
    {
        MarkdownDocument document;
        try
        {
            document = Markdown.Parse(text, ToHtml);
        }
        catch (ArgumentException)
        {
            // Nested deeper than the parser goes (hundreds of quotes in quotes): nothing anyone wrote to be formatted.
            return WebUtility.HtmlEncode(text).ReplaceLineEndings("<br>");
        }

        foreach (var link in document.Descendants<LinkInline>().ToList())
        {
            if (!IsWebAddress(link.Url) && (link.IsImage || !IsEmailAddress(link.Url)))
            {
                link.ReplaceBy(new ContainerInline()); // its text stays
            }
        }

        foreach (var link in document.Descendants<AutolinkInline>().ToList())
        {
            if (!link.IsEmail && !IsWebAddress(link.Url) && !IsEmailAddress(link.Url))
            {
                link.ReplaceBy(new LiteralInline(link.Url));
            }
        }

        return document.ToHtml(ToHtml).Trim();
    }

    private static bool IsWebAddress(string? url) =>
        url is not null && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

    private static bool IsEmailAddress(string? url) => url?.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Comments edited after <paramref name="since"/>, oldest first, for trackers that can't filter themselves.</summary>
    internal static IReadOnlyList<TrackerComment> After(IEnumerable<TrackerComment> comments, DateTime? since) =>
        [.. comments.Where(c => since is null || c.UpdatedAt > since).OrderBy(c => c.CreatedAt)];
}

using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// A GitHub repository's releases or deployments, as marks on charts ("v2.3 shipped here"). Settings: <c>url</c>, for
/// GitHub Enterprise (<c>https://github.example.com/api/v3</c>); empty for github.com. Secret: <c>token</c>, needed for
/// private repositories and deployments. Query: <c>{"repo":"owner/name","events":"releases"}</c> or
/// <c>{"repo":"owner/name","events":"deployments","environment":"production"}</c>. Answers with one row and one mark
/// per event in the range.
/// </summary>
internal sealed partial class GitHubAdapter : IDataSourceAdapter
{
    public const string PublicApi = "https://api.github.com/";

    /// <summary>The most events read: one page.</summary>
    private const int PageSize = 100;

    public string Kind => DataSourceKinds.GitHub;

    public string DisplayName => "GitHub releases and deploys";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("url", "API address", Placeholder: "https://api.github.com", Help: "Leave empty for github.com. For GitHub Enterprise: https://your-host/api/v3."),
        new("token", "Token", Secret: true, Help: "A fine-grained token that can read the repositories' contents and deployments. Not needed for public repositories' releases."),
    ];

    public bool RawQueryNeedsAdmin => false;

    public TimeSpan CacheFor => TimeSpan.FromMinutes(5);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(settings.GetValueOrDefault("url")) && BaseUri(settings.GetValueOrDefault("url")) is null)
        {
            errors["url"] = "Give the API address, starting https://, or leave it empty for github.com.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query)
    {
        if (query.ValueKind != JsonValueKind.Object || Text(query, "repo") is not { } repo || !RepoName().IsMatch(repo))
        {
            return "Give the repository as owner/name.";
        }

        return Text(query, "events") is null or "releases" or "deployments" ? null : "Show releases or deployments.";
    }

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        using var json = await GetAsync(context, context.Secret("token") is null ? "rate_limit" : "user", ct);
    }

    public async Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct)
    {
        if (context.Secret("token") is null)
        {
            return new SourceCatalog([]);
        }

        using var json = await GetAsync(context, "user/repos?per_page=100&sort=pushed", ct);
        var repos = json.RootElement.EnumerateArray()
            .Select(r => (Name: r.GetProperty("full_name").GetString() ?? "", Description: r.TryGetProperty("description", out var d) ? d.GetString() : null))
            .Where(r => string.IsNullOrWhiteSpace(search) || r.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new SourceCatalog([.. repos.Select(r => new CatalogEntry(r.Name, r.Description, "repository"))], repos.Count >= PageSize);
    }

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var repo = Text(query, "repo")!;
        var deployments = Text(query, "events") == "deployments";
        var path = $"repos/{repo}/{(deployments ? "deployments" : "releases")}?per_page={PageSize}";
        if (deployments && Text(query, "environment") is { } environment)
        {
            path += "&environment=" + Uri.EscapeDataString(environment);
        }

        using var json = await GetAsync(context, path, ct);
        var events = json.RootElement.EnumerateArray().Select(e => ToEvent(e, deployments)).OfType<ResultMarker>()
            .Where(m => m.Time >= Unix(range.From) && m.Time <= Unix(range.To))
            .OrderBy(m => m.Time).ToList();
        return new QueryResult(
            [new ResultColumn("Time", ColumnType.Time), new ResultColumn(deployments ? "Deployment" : "Release", ColumnType.Text)],
            [.. events.Select(m => (IReadOnlyList<object?>)[m.Time, m.Label])]) { Markers = events };
    }

    /// <summary>A release (published, not a draft) or a deployment, as a mark; null for one that isn't out.</summary>
    internal static ResultMarker? ToEvent(JsonElement e, bool deployment)
    {
        if (deployment)
        {
            var environment = Text(e, "environment") ?? "deploy";
            var reference = Text(e, "ref") is { } r ? $" {r}" : "";
            return Time(e, "created_at") is { } created ? new ResultMarker(created, environment + reference) : null;
        }

        if (e.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        var label = Text(e, "name") is { Length: > 0 } name ? name : Text(e, "tag_name") ?? "Release";
        return Time(e, "published_at") is { } published ? new ResultMarker(published, label, Text(e, "html_url")) : null;
    }

    private static async Task<JsonDocument> GetAsync(SourceContext context, string path, CancellationToken ct)
    {
        var baseUri = BaseUri(context.Setting("url")) ?? new Uri(PublicApi);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, path));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (context.Secret("token") is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await AdapterHttp.SendJsonAsync(context.Http, request, ct,
            error => error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? $"GitHub: {m.GetString()}" : null);
    }

    /// <summary>The API address, ending in a slash; null if it isn't an https (or http) address without a user or query.</summary>
    internal static Uri? BaseUri(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return null;
        }

        return new Uri(uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim() is { Length: > 0 } s ? s : null;

    private static long? Time(JsonElement e, string name) =>
        Text(e, name) is { } s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? Unix(t) : null;

    private static long Unix(DateTime t) => new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]{1,100}/[A-Za-z0-9_.-]{1,100}$")]
    private static partial Regex RepoName();
}

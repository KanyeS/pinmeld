using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// A PostHog project (Cloud or self-hosted), read with a personal API key. Settings: <c>url</c> (default PostHog Cloud US),
/// <c>projectId</c>. Secret: <c>apiKey</c>. Queries are built as PostHog trends:
/// <code>{"events":["$pageview"],"math":"total","over":"time","breakdown":"$browser","limit":5}</code>
/// (<c>math</c> is <c>total</c> or <c>dau</c>, unique users), or HogQL that only organisation Admins write:
/// <c>{"hogql":"SELECT ..."}</c>, with <c>{{from}}</c> and <c>{{to}}</c> for the chart's range.
/// </summary>
internal sealed class PostHogAdapter : IDataSourceAdapter
{
    public const int MaxEvents = 5;
    private const string DefaultUrl = "https://us.posthog.com";

    public string Kind => DataSourceKinds.PostHog;

    public string DisplayName => "PostHog";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("url", "Address", Placeholder: DefaultUrl, Help: "https://us.posthog.com or https://eu.posthog.com for PostHog Cloud, or your own PostHog's address. Empty means US Cloud."),
        new("projectId", "Project ID", Required: true, Placeholder: "12345", Help: "In PostHog: Settings → Project → Project ID."),
        new("apiKey", "Personal API key", Secret: true, Required: true,
            Help: "Settings → Personal API keys → Create, with the Query and Event definitions scopes set to Read, for this project only."),
    ];

    public bool RawQueryNeedsAdmin => false;

    public TimeSpan CacheFor => TimeSpan.FromMinutes(5);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        if (settings.GetValueOrDefault("url") is { Length: > 0 } url && PrometheusAdapter.BaseUri(url) is null)
        {
            errors["url"] = "Give the address, starting https://.";
        }

        if (!long.TryParse(settings.GetValueOrDefault("projectId")?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            errors["projectId"] = "The project ID is a number.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query)
    {
        if (query.ValueKind != JsonValueKind.Object)
        {
            return "Choose what to chart.";
        }

        if (query.TryGetProperty("hogql", out var hogql))
        {
            return hogql.ValueKind == JsonValueKind.String && hogql.GetString()!.Trim().Length is > 0 and <= 20_000 ? null : "Write a HogQL query of up to 20,000 characters.";
        }

        var events = BuilderSpec.Names(query, "events");
        if (events.Count is 0 or > MaxEvents)
        {
            return $"Choose between 1 and {MaxEvents} events.";
        }

        if (BuilderSpec.Text(query, "math") is not (null or "total" or "dau"))
        {
            return "Count events, or unique users.";
        }

        if (BuilderSpec.Text(query, "over") is not (null or "time" or "total"))
        {
            return "Show it over time or as totals.";
        }

        return BuilderSpec.Text(query, "breakdown") is { Length: > 0 } && events.Count > 1 ? "Broken down, a chart shows one event." : null;
    }

    public Task<bool> NeedsAdminAsync(SourceContext context, JsonElement query, CancellationToken ct) =>
        Task.FromResult(query.ValueKind == JsonValueKind.Object && query.TryGetProperty("hogql", out _));

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        using var _ = await SendAsync(context, HttpMethod.Get, $"api/projects/{Project(context)}/", null, ct);
    }

    /// <summary>The project's events (kind <c>event</c>) and event properties (kind <c>property</c>).</summary>
    public async Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct)
    {
        var q = Uri.EscapeDataString(search?.Trim() ?? "");
        using var events = await SendAsync(context, HttpMethod.Get, $"api/projects/{Project(context)}/event_definitions/?limit=200&search={q}", null, ct);
        using var properties = await SendAsync(context, HttpMethod.Get, $"api/projects/{Project(context)}/property_definitions/?limit=200&type=event&search={q}", null, ct);
        static IEnumerable<CatalogEntry> Names(JsonDocument json, string kind) =>
            json.RootElement.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array
                ? r.EnumerateArray().Select(e => BuilderSpec.Text(e, "name")).OfType<string>().Select(n => new CatalogEntry(n, null, kind))
                : [];
        return new SourceCatalog([.. Names(events, "event"), .. Names(properties, "property")]);
    }

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        if (query.TryGetProperty("hogql", out var hogql))
        {
            var text = hogql.GetString()!.Replace("{{from}}", Literal(range.From), StringComparison.Ordinal).Replace("{{to}}", Literal(range.To), StringComparison.Ordinal);
            var body = new JsonObject { ["query"] = new JsonObject { ["kind"] = "HogQLQuery", ["query"] = text } };
            using var answer = await SendAsync(context, HttpMethod.Post, $"api/projects/{Project(context)}/query/", body.ToJsonString(), ct);
            var columns = answer.RootElement.TryGetProperty("columns", out var c) && c.ValueKind == JsonValueKind.Array
                ? c.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : x.GetRawText()).ToList()
                : [];
            var rows = answer.RootElement.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array
                ? r.EnumerateArray().Select(row => (IReadOnlyList<object?>)[.. row.EnumerateArray().Select(ResultShapes.Cell)]).ToList()
                : [];
            return ResultShapes.FromCells(columns, rows);
        }

        var overTime = (BuilderSpec.Text(query, "over") ?? "time") == "time";
        var hourly = range.To - range.From <= TimeSpan.FromDays(3);
        using var json = await SendAsync(context, HttpMethod.Post, $"api/projects/{Project(context)}/query/", Trends(query, range, hourly).ToJsonString(), ct);
        return Shape(query, json.RootElement, overTime);
    }

    /// <summary>A trends query: a series per event, counted or as unique users, broken down by an event property.</summary>
    internal static JsonObject Trends(JsonElement query, TimeRange range, bool hourly)
    {
        var math = BuilderSpec.Text(query, "math") ?? "total";
        var overTime = (BuilderSpec.Text(query, "over") ?? "time") == "time";
        var spec = BuilderSpec.From(query);
        var trends = new JsonObject
        {
            ["kind"] = "TrendsQuery",
            ["series"] = new JsonArray([.. BuilderSpec.Names(query, "events").Select(e => (JsonNode)new JsonObject { ["kind"] = "EventsNode", ["event"] = e, ["name"] = e, ["math"] = math })]),
            ["interval"] = hourly ? "hour" : "day",
            ["dateRange"] = new JsonObject { ["date_from"] = Iso(range.From), ["date_to"] = Iso(range.To), ["explicitDate"] = true },
            ["trendsFilter"] = new JsonObject { ["display"] = overTime ? "ActionsLineGraph" : "ActionsTable" },
        };
        if (BuilderSpec.Text(query, "breakdown") is { Length: > 0 } breakdown)
        {
            trends["breakdownFilter"] = new JsonObject { ["breakdown"] = breakdown, ["breakdown_type"] = "event", ["breakdown_limit"] = spec.Limit };
        }

        return new JsonObject { ["query"] = trends };
    }

    /// <summary>Trends results as a chart's table: a line per event or breakdown value, or a table of their totals.</summary>
    internal static QueryResult Shape(JsonElement query, JsonElement answer, bool overTime)
    {
        var spec = BuilderSpec.From(query);
        var results = answer.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().ToList() : [];
        var broken = BuilderSpec.Text(query, "breakdown") is { Length: > 0 };
        string Name(JsonElement s) =>
            broken && s.TryGetProperty("breakdown_value", out var b)
                ? (b.ValueKind == JsonValueKind.String ? b.GetString()! : b.ValueKind == JsonValueKind.Array ? string.Join(", ", b.EnumerateArray().Select(x => x.ToString())) : b.ToString())
                : BuilderSpec.Text(s, "label") ?? "events";
        var unit = BuilderSpec.Text(query, "math") == "dau" ? "users" : null;
        if (!overTime)
        {
            var totals = results.Select(s => (Key: (string?)Name(s), Metrics: (IReadOnlyList<double?>)[s.TryGetProperty("aggregated_value", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null]))
                .OrderByDescending(t => t.Metrics[0] ?? double.MinValue).ToList();
            return broken
                ? ResultShapes.Totals([unit ?? "count"], BuilderSpec.Text(query, "breakdown"), spec.Limit, totals, _ => null)
                : ResultShapes.FromCells(["event", unit ?? "count"], [.. totals.Select(t => (IReadOnlyList<object?>)[t.Key, t.Metrics[0]])]);
        }

        var series = results.Select(s =>
        {
            var days = s.TryGetProperty("days", out var d) && d.ValueKind == JsonValueKind.Array ? d.EnumerateArray().Select(x => ResultShapes.Time(x.GetString())).ToList() : [];
            var data = s.TryGetProperty("data", out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : (double?)null).ToList()
                : [];
            return (Name(s), (IReadOnlyList<(long?, double?)>)[.. days.Zip(data)]);
        }).ToList();
        return ResultShapes.Series(series, BuilderSpec.MaxSeries, unit);
    }

    private static string Project(SourceContext context) => context.Setting("projectId").Trim();

    private static string Iso(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static string Literal(DateTime time) => $"toDateTime('{time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}', 'UTC')";

    private static async Task<JsonDocument> SendAsync(SourceContext context, HttpMethod method, string path, string? body, CancellationToken ct)
    {
        var baseUri = PrometheusAdapter.BaseUri(context.Setting("url") is { Length: > 0 } u ? u : DefaultUrl) ?? throw new DataSourceException("The data source's address isn't right.");
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.Secret("apiKey") ?? throw new DataSourceException("The personal API key is missing."));
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return await AdapterHttp.SendJsonAsync(context.Http, request, ct, e =>
            BuilderSpec.Text(e, "detail") is { Length: > 0 } detail ? $"PostHog: {detail}" : null);
    }
}

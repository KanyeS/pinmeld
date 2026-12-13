using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// A Plausible site (plausible.io or self-hosted), through its Stats API v2. Settings: <c>url</c>, <c>siteId</c>. Secret:
/// <c>apiKey</c>. Queries are a <see cref="BuilderSpec"/> over Plausible's own metrics and dimensions.
/// </summary>
internal sealed class PlausibleAdapter : IDataSourceAdapter
{
    private const string DefaultUrl = "https://plausible.io";

    internal static readonly IReadOnlyList<CatalogEntry> Metrics =
    [
        new("visitors", "Unique visitors"), new("visits", "Visits"), new("pageviews", "Pageviews"), new("views_per_visit", "Views per visit"),
        new("bounce_rate", "Bounce rate"), new("visit_duration", "Visit duration"), new("events", "Events"),
    ];

    internal static readonly IReadOnlyList<CatalogEntry> Dimensions =
    [
        new("event:page", "Page"), new("event:goal", "Goal"), new("event:hostname", "Hostname"), new("visit:entry_page", "Entry page"),
        new("visit:exit_page", "Exit page"), new("visit:source", "Source"), new("visit:referrer", "Referrer"), new("visit:channel", "Channel"),
        new("visit:utm_source", "UTM source"), new("visit:utm_medium", "UTM medium"), new("visit:utm_campaign", "UTM campaign"),
        new("visit:device", "Device"), new("visit:browser", "Browser"), new("visit:os", "Operating system"), new("visit:country_name", "Country"),
        new("visit:city_name", "City"),
    ];

    private static readonly HashSet<string> MetricNames = [.. Metrics.Select(m => m.Name)];
    private static readonly HashSet<string> DimensionNames = [.. Dimensions.Select(d => d.Name)];

    public string Kind => DataSourceKinds.Plausible;

    public string DisplayName => "Plausible";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("url", "Address", Placeholder: DefaultUrl, Help: "Empty for plausible.io, or your own Plausible's address."),
        new("siteId", "Site", Required: true, Placeholder: "example.com", Help: "The site's domain, as Plausible lists it."),
        new("apiKey", "Stats API key", Secret: true, Required: true, Help: "In Plausible: Account settings → API keys → New API key, of the Stats API kind."),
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

        if (string.IsNullOrWhiteSpace(settings.GetValueOrDefault("siteId")))
        {
            errors["siteId"] = "Give the site's domain, like example.com.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query) => BuilderSpec.Validate(query, MetricNames, DimensionNames, matches: ["exact", "contains"]);

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        var body = new JsonObject { ["site_id"] = context.Setting("siteId").Trim(), ["metrics"] = new JsonArray("visitors"), ["date_range"] = "day" };
        using var _ = await SendAsync(context, body, ct);
    }

    public Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct) =>
        Task.FromResult(BuilderSpec.Catalog(Metrics, Dimensions, search));

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var spec = BuilderSpec.From(query);
        var hourly = range.To - range.From <= TimeSpan.FromDays(3);
        using var json = await SendAsync(context, Request(context.Setting("siteId").Trim(), spec, range, hourly), ct);
        return Shape(spec, json.RootElement);
    }

    internal static JsonObject Request(string site, BuilderSpec spec, TimeRange range, bool hourly)
    {
        var dimensions = new JsonArray();
        if (spec.OverTime)
        {
            dimensions.Add(hourly ? "time:hour" : "time:day");
        }

        if (spec.Breakdown is { } b)
        {
            dimensions.Add(b);
        }

        var request = new JsonObject
        {
            ["site_id"] = site,
            ["metrics"] = new JsonArray([.. spec.Metrics.Select(m => (JsonNode)m)]),
            ["date_range"] = hourly
                ? new JsonArray(Iso(range.From), Iso(range.To))
                : new JsonArray(range.From.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), range.To.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ["dimensions"] = dimensions,
            ["order_by"] = spec.OverTime
                ? new JsonArray(new JsonArray(hourly ? "time:hour" : "time:day", "asc"))
                : new JsonArray(new JsonArray(spec.Metrics[0], "desc")),
            ["pagination"] = new JsonObject { ["limit"] = spec.OverTime ? 10_000 : spec.Limit + 1 },
        };
        if (spec.Filter is { } f)
        {
            request["filters"] = new JsonArray(new JsonArray(f.Match == "exact" ? "is" : "contains", f.Dimension, new JsonArray(f.Value)));
        }

        return request;
    }

    internal static QueryResult Shape(BuilderSpec spec, JsonElement answer)
    {
        var rows = answer.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().ToList() : [];
        var parsed = rows.Select(row => (
            Dimensions: row.TryGetProperty("dimensions", out var d) && d.ValueKind == JsonValueKind.Array ? d.EnumerateArray().Select(x => x.ToString()).ToList() : [],
            Metrics: (IReadOnlyList<double?>)[.. (row.TryGetProperty("metrics", out var m) && m.ValueKind == JsonValueKind.Array ? m.EnumerateArray().ToList() : [])
                .Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : (double?)null)])).ToList();
        string? Unit(int i) => spec.Metrics[i] switch { "bounce_rate" => "%", "visit_duration" => "s", _ => null };
        if (!spec.OverTime)
        {
            return ResultShapes.Totals(spec.Metrics, Label(spec.Breakdown), spec.Limit, [.. parsed.Select(p => (p.Dimensions.FirstOrDefault(), p.Metrics))], Unit);
        }

        return ResultShapes.OverTime(spec.Metrics, Label(spec.Breakdown), spec.Limit,
            [.. parsed.Select(p => (ResultShapes.Time(p.Dimensions.FirstOrDefault()), p.Dimensions.ElementAtOrDefault(1), p.Metrics))], Unit);
    }

    private static string? Label(string? dimension) => dimension is null ? null : Dimensions.FirstOrDefault(d => d.Name == dimension)?.Description ?? dimension;

    private static string Iso(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static async Task<JsonDocument> SendAsync(SourceContext context, JsonObject body, CancellationToken ct)
    {
        var baseUri = PrometheusAdapter.BaseUri(context.Setting("url") is { Length: > 0 } u ? u : DefaultUrl) ?? throw new DataSourceException("The data source's address isn't right.");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "api/v2/query"))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.Secret("apiKey") ?? throw new DataSourceException("The API key is missing."));
        return await AdapterHttp.SendJsonAsync(context.Http, request, ct, e => BuilderSpec.Text(e, "error") is { Length: > 0 } error ? $"Plausible: {error}" : null);
    }
}

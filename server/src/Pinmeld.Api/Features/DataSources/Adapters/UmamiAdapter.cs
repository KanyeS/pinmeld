using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// An Umami website (Umami Cloud with an API key, or self-hosted with a login). Settings: <c>url</c> (the API's address),
/// <c>websiteId</c>, <c>username</c>. Secrets: <c>apiKey</c> or <c>password</c>. Queries are a <see cref="BuilderSpec"/>:
/// over time, pageviews and visitors; as totals, Umami's stats, or the top values of a dimension.
/// </summary>
internal sealed class UmamiAdapter(TimeProvider clock) : IDataSourceAdapter
{
    internal static readonly IReadOnlyList<CatalogEntry> Metrics =
    [
        new("pageviews", "Pageviews"), new("visitors", "Visitors"), new("visits", "Visits (totals only)"), new("bounces", "Bounces (totals only)"),
        new("totaltime", "Time on site, seconds (totals only)"),
    ];

    internal static readonly IReadOnlyList<CatalogEntry> Dimensions =
    [
        new("url", "Page"), new("title", "Page title"), new("referrer", "Referrer"), new("browser", "Browser"), new("os", "Operating system"),
        new("device", "Device"), new("country", "Country"), new("language", "Language"), new("event", "Event"),
    ];

    private static readonly HashSet<string> OverTimeMetrics = ["pageviews", "visitors"];
    private static readonly HashSet<string> MetricNames = [.. Metrics.Select(m => m.Name)];
    private static readonly HashSet<string> DimensionNames = [.. Dimensions.Select(d => d.Name)];
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Until)> _tokens = new();

    public string Kind => DataSourceKinds.Umami;

    public string DisplayName => "Umami";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("url", "API address", Required: true, Placeholder: "https://api.umami.is/v1",
            Help: "https://api.umami.is/v1 for Umami Cloud, or your own Umami's address followed by /api."),
        new("websiteId", "Website ID", Required: true, Placeholder: "00000000-0000-0000-0000-000000000000", Help: "Settings → Websites → Edit: the Website ID."),
        new("apiKey", "API key (Umami Cloud)", Secret: true, Help: "Settings → API keys. Or, for your own Umami, a username and password:"),
        new("username", "Username"),
        new("password", "Password", Secret: true),
    ];

    public bool RawQueryNeedsAdmin => false;

    public TimeSpan CacheFor => TimeSpan.FromMinutes(5);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        if (PrometheusAdapter.BaseUri(settings.GetValueOrDefault("url")) is null)
        {
            errors["url"] = "Give the API's address, starting https://.";
        }

        if (!Guid.TryParse(settings.GetValueOrDefault("websiteId")?.Trim(), out _))
        {
            errors["websiteId"] = "The website ID is a GUID, like 00000000-0000-0000-0000-000000000000.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query)
    {
        if (BuilderSpec.Validate(query, MetricNames, DimensionNames, breakdownOverTime: false) is { } problem)
        {
            return problem;
        }

        var spec = BuilderSpec.From(query);
        if (spec.OverTime && spec.Metrics.Any(m => !OverTimeMetrics.Contains(m)))
        {
            return "Over time, Umami has pageviews and visitors.";
        }

        return spec.Breakdown is not null && spec.Metrics.Count > 1 ? "Broken down, Umami counts one thing per row." : null;
    }

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        using var _ = await GetAsync(context, $"websites/{Website(context)}", ct);
    }

    public Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct) =>
        Task.FromResult(BuilderSpec.Catalog(Metrics, Dimensions, search));

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var spec = BuilderSpec.From(query);
        var window = $"startAt={Ms(range.From)}&endAt={Ms(range.To)}";
        if (spec.OverTime)
        {
            var unit = range.To - range.From <= TimeSpan.FromDays(3) ? "hour" : "day";
            using var json = await GetAsync(context, $"websites/{Website(context)}/pageviews?{window}&unit={unit}&timezone=UTC", ct);
            return OverTime(spec, json.RootElement);
        }

        if (spec.Breakdown is { } type)
        {
            using var json = await GetAsync(context, $"websites/{Website(context)}/metrics?{window}&type={type}&limit={spec.Limit + 1}", ct);
            var rows = json.RootElement.ValueKind == JsonValueKind.Array ? json.RootElement.EnumerateArray().ToList() : [];
            return ResultShapes.Totals([spec.Metrics[0]], Dimensions.First(d => d.Name == type).Description, spec.Limit,
                [.. rows.Select(r => (r.TryGetProperty("x", out var x) ? x.ToString() : null, (IReadOnlyList<double?>)[Number(r, "y")]))], _ => null);
        }

        using var stats = await GetAsync(context, $"websites/{Website(context)}/stats?{window}", ct);
        return ResultShapes.Totals(spec.Metrics, null, 1, [(null, [.. spec.Metrics.Select(m => Number(stats.RootElement, m))])], i => spec.Metrics[i] == "totaltime" ? "s" : null);
    }

    /// <summary>Umami's pageviews and sessions (its visitors), as a line each.</summary>
    internal static QueryResult OverTime(BuilderSpec spec, JsonElement answer) =>
        ResultShapes.Series([.. spec.Metrics.Select(m =>
        {
            var points = answer.TryGetProperty(m == "visitors" ? "sessions" : "pageviews", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(p => (ResultShapes.Time(BuilderSpec.Text(p, "x")), Number(p, "y"))).ToList()
                : [];
            return (m, (IReadOnlyList<(long?, double?)>)points);
        })], BuilderSpec.MaxSeries);

    /// <summary>A number, written plainly or (in older Umami) as <c>{"value": n}</c>.</summary>
    private static double? Number(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.Number ? v.GetDouble()
            : v.ValueKind == JsonValueKind.Object && v.TryGetProperty("value", out var inner) && inner.ValueKind == JsonValueKind.Number ? inner.GetDouble()
            : null
            : null;

    private static string Website(SourceContext context) => context.Setting("websiteId").Trim();

    private static long Ms(DateTime time) => new DateTimeOffset(time, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private async Task<JsonDocument> GetAsync(SourceContext context, string path, CancellationToken ct)
    {
        var baseUri = PrometheusAdapter.BaseUri(context.Setting("url")) ?? throw new DataSourceException("The data source's address isn't right.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, path));
        if (context.Secret("apiKey") is { } key)
        {
            request.Headers.Add("x-umami-api-key", key);
        }
        else
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await LoginAsync(context, baseUri, ct));
        }

        return await AdapterHttp.SendJsonAsync(context.Http, request, ct, Error);
    }

    /// <summary>A self-hosted Umami's token for the username and password, kept for an hour.</summary>
    private async Task<string> LoginAsync(SourceContext context, Uri baseUri, CancellationToken ct)
    {
        var user = context.Setting("username").Trim();
        var password = context.Secret("password");
        if (user.Length == 0 || password is null)
        {
            throw new DataSourceException("Give an API key, or a username and password.");
        }

        var cacheKey = context.SourceId + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{baseUri}\n{user}\n{password}")));
        var now = clock.GetUtcNow();
        if (_tokens.TryGetValue(cacheKey, out var kept) && kept.Until > now)
        {
            return kept.Token;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "auth/login"))
        {
            Content = new StringContent(new JsonObject { ["username"] = user, ["password"] = password }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        using var json = await AdapterHttp.SendJsonAsync(context.Http, request, ct, Error);
        var token = BuilderSpec.Text(json.RootElement, "token") ?? throw new DataSourceException("Umami didn't give a token. Check the username and password.");
        _tokens[cacheKey] = (token, now.AddHours(1));
        return token;
    }

    private static string? Error(JsonElement e) =>
        BuilderSpec.Text(e, "error") is { Length: > 0 } error ? $"Umami: {error}"
        : e.ValueKind == JsonValueKind.Object && e.TryGetProperty("error", out var o) && BuilderSpec.Text(o, "message") is { Length: > 0 } m ? $"Umami: {m}"
        : null;
}

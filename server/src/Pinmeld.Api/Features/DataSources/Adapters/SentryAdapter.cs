using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// A Sentry organisation (sentry.io or self-hosted): its errors and transactions, counted over time or as totals, through
/// its events API. Settings: <c>url</c>, <c>organization</c>. Secret: <c>token</c>. Queries are a <see cref="BuilderSpec"/>
/// plus <c>dataset</c> (errors or transactions), <c>project</c> (a project's id; none for all) and <c>query</c> (Sentry's
/// own search, such as <c>level:error browser.name:Chrome</c>).
/// </summary>
internal sealed class SentryAdapter : IDataSourceAdapter
{
    private const string DefaultUrl = "https://sentry.io";

    internal static readonly IReadOnlyList<CatalogEntry> Metrics =
    [
        new("count()", "Events"), new("count_unique(user)", "Users affected"), new("count_unique(issue)", "Issues (errors)"),
        new("failure_rate()", "Failure rate (transactions)"), new("apdex()", "Apdex (transactions)"),
        new("p50(transaction.duration)", "Duration p50 (transactions)"), new("p75(transaction.duration)", "Duration p75 (transactions)"),
        new("p95(transaction.duration)", "Duration p95 (transactions)"),
    ];

    internal static readonly IReadOnlyList<CatalogEntry> Dimensions =
    [
        new("release", "Release"), new("environment", "Environment"), new("transaction", "Transaction"), new("level", "Level"),
        new("browser.name", "Browser"), new("os.name", "Operating system"), new("url", "Page"),
    ];

    private static readonly HashSet<string> MetricNames = [.. Metrics.Select(m => m.Name)];
    private static readonly HashSet<string> DimensionNames = [.. Dimensions.Select(d => d.Name)];
    private static readonly HashSet<string> ErrorMetrics = ["count()", "count_unique(user)", "count_unique(issue)"];

    public string Kind => DataSourceKinds.Sentry;

    public string DisplayName => "Sentry";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("url", "Address", Placeholder: DefaultUrl, Help: "Empty for sentry.io (or https://de.sentry.io for its EU region), or your own Sentry's address."),
        new("organization", "Organization", Required: true, Placeholder: "my-company", Help: "The organization's slug, as in its address."),
        new("token", "Auth token", Secret: true, Required: true,
            Help: "In Sentry: Settings → Auth Tokens (or an internal integration) with org:read, project:read and event:read."),
    ];

    public bool RawQueryNeedsAdmin => false;

    public TimeSpan CacheFor => TimeSpan.FromMinutes(2);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        if (settings.GetValueOrDefault("url") is { Length: > 0 } url && PrometheusAdapter.BaseUri(url) is null)
        {
            errors["url"] = "Give the address, starting https://.";
        }

        if (settings.GetValueOrDefault("organization")?.Trim() is not { Length: > 0 } org || !org.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            errors["organization"] = "Give the organization's slug: letters, digits and dashes.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query)
    {
        if (BuilderSpec.Validate(query, MetricNames, DimensionNames) is { } problem)
        {
            return problem;
        }

        var dataset = Dataset(query);
        if (dataset is not ("errors" or "transactions"))
        {
            return "Chart errors or transactions.";
        }

        if (dataset == "errors" && BuilderSpec.From(query).Metrics.Any(m => !ErrorMetrics.Contains(m)))
        {
            return "Errors have events, users affected and issues: the other measures are for transactions.";
        }

        if (BuilderSpec.Text(query, "project") is { Length: > 0 } project && !project.All(char.IsAsciiDigit))
        {
            return "Choose a project.";
        }

        return BuilderSpec.Text(query, "query") is { Length: > 500 } ? "A search can be up to 500 characters." : null;
    }

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        using var _ = await GetAsync(context, $"organizations/{Org(context)}/", ct);
    }

    /// <summary>The metrics and what to break them down by, and the organisation's projects (kind <c>project</c>, by id).</summary>
    public async Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct)
    {
        var fixedEntries = BuilderSpec.Catalog(Metrics, Dimensions, search).Entries;
        using var json = await GetAsync(context, $"organizations/{Org(context)}/projects/?per_page=100", ct);
        var projects = json.RootElement.ValueKind == JsonValueKind.Array
            ? json.RootElement.EnumerateArray()
                .Select(p => new CatalogEntry(p.TryGetProperty("id", out var id) ? id.ToString() : "", BuilderSpec.Text(p, "name") ?? BuilderSpec.Text(p, "slug"), "project"))
                .Where(p => p.Name.Length > 0 && (string.IsNullOrWhiteSpace(search) || p.Description?.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase) == true))
                .ToList()
            : [];
        return new SourceCatalog([.. fixedEntries, .. projects]);
    }

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var spec = BuilderSpec.From(query);
        var hourly = range.To - range.From <= TimeSpan.FromDays(3);
        using var json = await GetAsync(context, Path(Org(context), spec, query, range, hourly), ct);
        return Shape(spec, json.RootElement);
    }

    internal static string Path(string org, BuilderSpec spec, JsonElement query, TimeRange range, bool hourly)
    {
        var parts = new List<string>
        {
            "dataset=" + Dataset(query),
            "start=" + Uri.EscapeDataString(Iso(range.From)),
            "end=" + Uri.EscapeDataString(Iso(range.To)),
        };
        if (BuilderSpec.Text(query, "project") is { Length: > 0 } project)
        {
            parts.Add("project=" + project);
        }

        if (BuilderSpec.Text(query, "query")?.Trim() is { Length: > 0 } search)
        {
            parts.Add("query=" + Uri.EscapeDataString(search));
        }

        if (!spec.OverTime)
        {
            parts.AddRange(spec.Breakdown is { } by ? ["field=" + Uri.EscapeDataString(by)] : []);
            parts.AddRange(spec.Metrics.Select(m => "field=" + Uri.EscapeDataString(m)));
            parts.Add("sort=-" + Uri.EscapeDataString(spec.Metrics[0]));
            parts.Add("per_page=" + (spec.Breakdown is null ? 1 : spec.Limit + 1).ToString(CultureInfo.InvariantCulture));
            return $"organizations/{org}/events/?{string.Join('&', parts)}";
        }

        parts.Add("interval=" + (hourly ? "1h" : "1d"));
        parts.AddRange(spec.Metrics.Select(m => "yAxis=" + Uri.EscapeDataString(m)));
        if (spec.Breakdown is { } breakdown)
        {
            parts.Add("field=" + Uri.EscapeDataString(breakdown));
            parts.Add("field=" + Uri.EscapeDataString(spec.Metrics[0]));
            parts.Add("orderby=-" + Uri.EscapeDataString(spec.Metrics[0]));
            parts.Add("topEvents=" + spec.Limit.ToString(CultureInfo.InvariantCulture));
            parts.Add("excludeOther=1");
        }

        return $"organizations/{org}/events-stats/?{string.Join('&', parts)}";
    }

    /// <summary>
    /// Totals from <c>events/</c> (<c>{"data":[{"release":"1.2","count()":5}]}</c>); series from <c>events-stats/</c>: one
    /// <c>{"data":[[seconds,[{"count":5}]]]}</c>, or one such per metric, or per breakdown value.
    /// </summary>
    internal static QueryResult Shape(BuilderSpec spec, JsonElement answer)
    {
        string? Unit(int i) => spec.Metrics[i] switch
        {
            "failure_rate()" => "%",
            var m when m.StartsWith('p') && m.Contains("duration", StringComparison.Ordinal) => "ms",
            _ => null,
        };
        double? Scaled(int i, double? v) => v is { } x && spec.Metrics[i] == "failure_rate()" ? Math.Round(x * 100, 2) : v;

        if (!spec.OverTime)
        {
            var rows = answer.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array ? data.EnumerateArray().ToList() : [];
            return ResultShapes.Totals(spec.Metrics, Label(spec.Breakdown), spec.Limit,
                [.. rows.Select(r => (spec.Breakdown is { } b && r.TryGetProperty(b, out var k) ? k.ToString() : null,
                    (IReadOnlyList<double?>)[.. spec.Metrics.Select((m, i) => Scaled(i, r.TryGetProperty(m, out var v) ? ResultShapes.Number(ResultShapes.Cell(v)) : null))]))],
                Unit);
        }

        if (spec.Breakdown is not null)
        {
            var series = answer.ValueKind == JsonValueKind.Object
                ? answer.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("data", out _))
                    .OrderBy(p => p.Value.TryGetProperty("order", out var o) && o.TryGetInt32(out var n) ? n : int.MaxValue)
                    .Select(p => (p.Name, (IReadOnlyList<(long? Time, double? Value)>)[.. Points(p.Value).Select(x => (x.Time, Scaled(0, x.Value)))]))
                    .ToList()
                : [];
            return ResultShapes.Series(series, spec.Limit, Unit(0));
        }

        // A line per metric, each from its own series (or the one series, for one metric).
        var byTime = new SortedDictionary<long, double?[]>();
        for (var i = 0; i < spec.Metrics.Count; i++)
        {
            var points = spec.Metrics.Count == 1 ? Points(answer) : answer.TryGetProperty(spec.Metrics[i], out var s) ? Points(s) : [];
            foreach (var (time, value) in points.Where(p => p.Time is not null))
            {
                if (!byTime.TryGetValue(time!.Value, out var cells))
                {
                    byTime[time.Value] = cells = new double?[spec.Metrics.Count];
                }

                cells[i] = Scaled(i, value);
            }
        }

        return ResultShapes.OverTime([.. spec.Metrics.Select(m => Metrics.First(x => x.Name == m).Description ?? m)], null, spec.Limit,
            [.. byTime.Select(t => ((long?)t.Key, (string?)null, (IReadOnlyList<double?>)t.Value))], Unit);
    }

    /// <summary><c>{"data":[[seconds,[{"count":5}]]]}</c> as points (ms since 1970).</summary>
    private static List<(long? Time, double? Value)> Points(JsonElement series)
    {
        if (!series.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. data.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Array && p.GetArrayLength() >= 2).Select(p =>
        {
            long? time = p[0].TryGetInt64(out var s) ? s * 1000 : null;
            var cell = p[1].ValueKind == JsonValueKind.Array && p[1].GetArrayLength() > 0 && p[1][0].TryGetProperty("count", out var c) ? c : default;
            return (time, cell.ValueKind == JsonValueKind.Number ? cell.GetDouble() : (double?)null);
        })];
    }

    private static string Dataset(JsonElement query) => BuilderSpec.Text(query, "dataset") ?? "errors";

    private static string? Label(string? dimension) => dimension is null ? null : Dimensions.FirstOrDefault(d => d.Name == dimension)?.Description ?? dimension;

    private static string Org(SourceContext context) => Uri.EscapeDataString(context.Setting("organization").Trim());

    private static string Iso(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    private static async Task<JsonDocument> GetAsync(SourceContext context, string path, CancellationToken ct)
    {
        var baseUri = PrometheusAdapter.BaseUri(context.Setting("url") is { Length: > 0 } u ? u : DefaultUrl) ?? throw new DataSourceException("The data source's address isn't right.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "api/0/" + path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", context.Secret("token") ?? throw new DataSourceException("The auth token is missing."));
        return await AdapterHttp.SendJsonAsync(context.Http, request, ct,
            e => BuilderSpec.Text(e, "detail") is { Length: > 0 } detail ? $"Sentry: {detail}" : null);
    }
}

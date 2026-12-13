using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// A Prometheus server (or anything with its HTTP API: Thanos, Mimir, VictoriaMetrics), queried with PromQL over a range.
/// Settings: <c>url</c>. Secrets: <c>token</c> (bearer) or <c>username</c> and <c>password</c> (basic). Query:
/// <c>{"promql":"rate(http_requests_total[5m])","legend":"{{route}}"}</c>; one column per series, named by the legend.
/// </summary>
internal sealed partial class PrometheusAdapter : IDataSourceAdapter
{
    public const int MaxSeries = 50;

    public string Kind => DataSourceKinds.Prometheus;

    public string DisplayName => "Prometheus";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("url", "Address", Required: true, Placeholder: "https://prometheus.example.com", Help: "Where the Prometheus HTTP API is: Pinmeld asks /api/v1/query_range under it."),
        new("token", "Bearer token", Secret: true, Help: "If it needs one. Or a username and password:"),
        new("username", "Username"),
        new("password", "Password", Secret: true),
    ];

    public bool RawQueryNeedsAdmin => false;

    public TimeSpan CacheFor => TimeSpan.FromSeconds(60);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        if (BaseUri(settings.GetValueOrDefault("url")) is null)
        {
            errors["url"] = "Give the address, starting https:// or http://.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query) =>
        query.ValueKind == JsonValueKind.Object && query.TryGetProperty("promql", out var p) && p.ValueKind == JsonValueKind.String && p.GetString()!.Trim().Length > 0
            ? p.GetString()!.Length > 4000 ? "The PromQL is too long." : null
            : "Write a PromQL query.";

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        using var json = await GetAsync(context, "api/v1/query?query=1", ct);
    }

    public async Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct)
    {
        using var json = await GetAsync(context, "api/v1/label/__name__/values", ct);
        var names = json.RootElement.GetProperty("data").EnumerateArray().Select(n => n.GetString() ?? "")
            .Where(n => string.IsNullOrWhiteSpace(search) || n.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToList();
        return new SourceCatalog([.. names.Take(200).Select(n => new CatalogEntry(n, Kind: Suffix(n)))], names.Count > 200);
    }

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var promql = query.GetProperty("promql").GetString()!.Trim();
        var legend = query.TryGetProperty("legend", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
        var path = "api/v1/query_range"
            + "?query=" + Uri.EscapeDataString(promql)
            + "&start=" + Unix(range.From)
            + "&end=" + Unix(range.To)
            + "&step=" + ((int)range.Step.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        using var json = await GetAsync(context, path, ct);
        return ToTable(json.RootElement.GetProperty("data"), legend);
    }

    /// <summary>A matrix (or vector/scalar) answer as a table: a time column, then one column per series.</summary>
    internal static QueryResult ToTable(JsonElement data, string? legend)
    {
        var type = data.GetProperty("resultType").GetString();
        var result = data.GetProperty("result");
        var series = type switch
        {
            "matrix" => [.. result.EnumerateArray().Select(s => (Labels: s.GetProperty("metric"), Values: s.GetProperty("values").EnumerateArray().ToList()))],
            "vector" => [.. result.EnumerateArray().Select(s => (Labels: s.GetProperty("metric"), Values: new List<JsonElement> { s.GetProperty("value") }))],
            "scalar" => new List<(JsonElement Labels, List<JsonElement> Values)> { (default, [result]) },
            _ => throw new DataSourceException($"Prometheus answered with a {type}, which can't be charted."),
        };

        var truncated = series.Count > MaxSeries;
        series = [.. series.Take(MaxSeries)];
        var names = Unique([.. series.Select(s => Name(s.Labels, legend))]);
        var rows = new SortedDictionary<long, object?[]>();
        for (var i = 0; i < series.Count; i++)
        {
            foreach (var point in series[i].Values)
            {
                var time = (long)Math.Round(point[0].GetDouble() * 1000);
                if (!rows.TryGetValue(time, out var row))
                {
                    rows[time] = row = new object?[series.Count + 1];
                    row[0] = time;
                }

                row[i + 1] = Number(point[1].GetString());
            }
        }

        return new QueryResult([new ResultColumn("time", ColumnType.Time), .. names.Select(n => new ResultColumn(n, ColumnType.Number))], [.. rows.Values])
        {
            Truncated = truncated,
        };
    }

    /// <summary>A series' name: the legend with <c>{{label}}</c>s filled in, else the metric and its labels as Prometheus writes them.</summary>
    internal static string Name(JsonElement labels, string? legend)
    {
        var values = labels.ValueKind == JsonValueKind.Object
            ? labels.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "")
            : [];
        if (!string.IsNullOrWhiteSpace(legend))
        {
            return LegendLabel().Replace(legend, m => values.GetValueOrDefault(m.Groups[1].Value, ""));
        }

        var metric = values.GetValueOrDefault("__name__", "");
        var rest = values.Where(v => v.Key != "__name__").Select(v => $"{v.Key}=\"{v.Value}\"").ToList();
        return rest.Count == 0 ? (metric.Length > 0 ? metric : "value") : $"{metric}{{{string.Join(", ", rest)}}}";
    }

    private static List<string> Unique(List<string> names)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var unique = new List<string>(names.Count);
        foreach (var name in names)
        {
            var count = seen.GetValueOrDefault(name) + 1;
            seen[name] = count;
            unique.Add(count == 1 ? name : $"{name} ({count})");
        }

        return unique;
    }

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    private static string Unix(DateTime time) => (new DateTimeOffset(time, TimeSpan.Zero).ToUnixTimeMilliseconds() / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);

    private static string? Suffix(string name) =>
        name.EndsWith("_total", StringComparison.Ordinal) ? "counter"
        : name.EndsWith("_bucket", StringComparison.Ordinal) ? "histogram"
        : null;

    private static async Task<JsonDocument> GetAsync(SourceContext context, string path, CancellationToken ct)
    {
        var baseUri = BaseUri(context.Setting("url")) ?? throw new DataSourceException("The data source has no address.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, path));
        if (context.Secret("token") is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        else if (context.Setting("username") is { Length: > 0 } user)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{context.Secret("password")}")));
        }

        var json = await AdapterHttp.SendJsonAsync(context.Http, request, ct, e =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty("error", out var m) ? $"Prometheus: {m.GetString()}" : null);
        if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("status", out var status) || status.GetString() != "success")
        {
            json.Dispose();
            throw new DataSourceException("That address answered, but not like Prometheus does. Is it the Prometheus API?");
        }

        return json;
    }

    /// <summary>The address with a trailing slash, so paths go under it; null unless it's http(s).</summary>
    internal static Uri? BaseUri(string? url) =>
        Uri.TryCreate((url ?? "").Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && string.IsNullOrEmpty(uri.UserInfo) && uri.Query.Length == 0
            ? uri
            : null;

    [GeneratedRegex(@"\{\{\s*([a-zA-Z_][a-zA-Z0-9_]*)\s*\}\}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LegendLabel();
}

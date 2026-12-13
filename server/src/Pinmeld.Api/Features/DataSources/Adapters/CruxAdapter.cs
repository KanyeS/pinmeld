using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// Real Chrome visitors' Core Web Vitals, week by week, from the Chrome UX Report's History API: a page's or a whole
/// site's 75th percentiles (and the share of visits that were good) over the last nine months or so. Setting: <c>origin</c>,
/// the site charts are about unless they name a page. Secret: <c>apiKey</c>; without one, the server's PageSpeed key
/// (<c>Pinmeld:SiteMaps:PageSpeedApiKey</c>) is used if it has one. Queries are a <see cref="BuilderSpec"/> plus
/// <c>url</c> (a page, or a site's address) and <c>formFactor</c> (PHONE, DESKTOP or TABLET; none for all).
/// </summary>
internal sealed class CruxAdapter(IOptions<SiteMapOptions> siteMaps) : IDataSourceAdapter
{
    private static readonly Uri Endpoint = new("https://chromeuxreport.googleapis.com/v1/records:queryHistoryRecord");
    private static readonly string[] FormFactors = ["PHONE", "DESKTOP", "TABLET"];

    internal static readonly IReadOnlyList<CatalogEntry> Metrics =
    [
        new("largest_contentful_paint", "Largest Contentful Paint (p75)"),
        new("interaction_to_next_paint", "Interaction to Next Paint (p75)"),
        new("cumulative_layout_shift", "Cumulative Layout Shift (p75)"),
        new("first_contentful_paint", "First Contentful Paint (p75)"),
        new("experimental_time_to_first_byte", "Time to First Byte (p75)"),
        new("largest_contentful_paint:good", "Largest Contentful Paint: good visits"),
        new("interaction_to_next_paint:good", "Interaction to Next Paint: good visits"),
        new("cumulative_layout_shift:good", "Cumulative Layout Shift: good visits"),
    ];

    internal static readonly IReadOnlyList<CatalogEntry> Dimensions = [new("formFactor", "Device")];

    private static readonly HashSet<string> MetricNames = [.. Metrics.Select(m => m.Name)];
    private static readonly HashSet<string> DimensionNames = [.. Dimensions.Select(d => d.Name)];

    public string Kind => DataSourceKinds.Crux;

    public string DisplayName => "Core Web Vitals (Chrome UX Report)";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("origin", "Site", Required: true, Placeholder: "https://www.example.com",
            Help: "The site charts are about, unless they name one of its pages. Chrome has numbers only for sites and pages with enough visitors."),
        new("apiKey", "Google API key", Secret: true,
            Help: "A key of a Google Cloud project with the Chrome UX Report API turned on. Empty: this server's PageSpeed key, if it has one."),
    ];

    public bool RawQueryNeedsAdmin => false;

    /// <summary>The report has a new week of numbers once a week.</summary>
    public TimeSpan CacheFor => TimeSpan.FromHours(6);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        if (Address(settings.GetValueOrDefault("origin")) is null)
        {
            errors["origin"] = "Give the site's address, like https://www.example.com.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query)
    {
        if (BuilderSpec.Validate(query, MetricNames, DimensionNames) is { } problem)
        {
            return problem;
        }

        if (BuilderSpec.Text(query, "url") is { Length: > 0 } url && Address(url) is null)
        {
            return "Give the page's full address, starting https://.";
        }

        return BuilderSpec.Text(query, "formFactor") is { Length: > 0 } f && !FormFactors.Contains(f) ? "Choose phones, desktops or tablets." : null;
    }

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        try
        {
            using var _ = await SendAsync(context, Body(context.Setting("origin"), null, ["largest_contentful_paint"]), ct);
        }
        catch (DataSourceException ex) when (ex.Message.Contains("enough visitors", StringComparison.Ordinal))
        {
            // The key works: Chrome just has no numbers for this site (yet).
        }
    }

    public Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct) =>
        Task.FromResult(BuilderSpec.Catalog(Metrics, Dimensions, search));

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var spec = BuilderSpec.From(query);
        var url = BuilderSpec.Text(query, "url") is { Length: > 0 } u ? u.Trim() : context.Setting("origin");
        var asked = spec.Metrics.Select(m => m.Split(':')[0]).Distinct(StringComparer.Ordinal).ToList();
        var one = BuilderSpec.Text(query, "formFactor") is { Length: > 0 } f ? f : null;
        var forms = spec.Breakdown == "formFactor" ? FormFactors.Select(x => (string?)x).ToList() : [one];
        var answers = new List<(string? Form, JsonDocument? Json)>();
        try
        {
            foreach (var form in forms)
            {
                try
                {
                    answers.Add((form, await SendAsync(context, Body(url, form, asked), ct)));
                }
                catch (DataSourceException) when (forms.Count > 1)
                {
                    answers.Add((form, null)); // no numbers for this kind of device: the others still chart
                }
            }

            return Shape(spec, [.. answers.Select(a => (a.Form, a.Json?.RootElement))], range);
        }
        finally
        {
            foreach (var (_, json) in answers)
            {
                json?.Dispose();
            }
        }
    }

    internal static JsonObject Body(string url, string? formFactor, IReadOnlyList<string> metrics)
    {
        var address = Address(url) ?? throw new DataSourceException("The page's address isn't right.");
        // A site's address on its own (nothing after the host) asks for the whole site.
        var body = address.AbsolutePath is "/" or "" && address.Query.Length == 0
            ? new JsonObject { ["origin"] = address.GetLeftPart(UriPartial.Authority) }
            : new JsonObject { ["url"] = address.ToString() };
        body["metrics"] = new JsonArray([.. metrics.Select(m => (JsonNode)m)]);
        body["collectionPeriodCount"] = 40;
        if (formFactor is not null)
        {
            body["formFactor"] = formFactor;
        }

        return body;
    }

    /// <summary>A week per row (the day it ended), from each answer: a line per metric, or per device for one metric.</summary>
    internal static QueryResult Shape(BuilderSpec spec, IReadOnlyList<(string? Form, JsonElement? Answer)> answers, TimeRange range)
    {
        var rows = new List<(long? Time, string? Key, IReadOnlyList<double?> Metrics)>();
        foreach (var (form, answer) in answers)
        {
            if (answer is not { } a || !a.TryGetProperty("record", out var record))
            {
                continue;
            }

            var weeks = record.TryGetProperty("collectionPeriods", out var p) && p.ValueKind == JsonValueKind.Array
                ? p.EnumerateArray().Select(w => w.TryGetProperty("lastDate", out var d) ? Day(d) : null).ToList()
                : [];
            var metrics = record.TryGetProperty("metrics", out var m) ? m : default;
            var series = spec.Metrics.Select(name => Values(metrics, name, weeks.Count)).ToList();
            for (var i = 0; i < weeks.Count; i++)
            {
                rows.Add((weeks[i], form is null ? null : FormName(form), [.. series.Select(s => s[i])]));
            }
        }

        // Each point covers the 28 days before it: those that end in the range, or else the latest.
        var from = new DateTimeOffset(range.From).ToUnixTimeMilliseconds();
        var to = new DateTimeOffset(range.To).ToUnixTimeMilliseconds();
        var inRange = rows.Where(r => r.Time >= from && r.Time <= to).ToList();
        if (inRange.Count == 0 && rows.Count > 0)
        {
            var latest = rows.Max(r => r.Time);
            inRange = [.. rows.Where(r => r.Time == latest)];
        }

        string? Unit(int i) => spec.Metrics[i].EndsWith(":good", StringComparison.Ordinal) ? "%" : spec.Metrics[i] == "cumulative_layout_shift" ? null : "ms";
        var breakdown = spec.Breakdown is null ? null : "Device";
        if (!spec.OverTime)
        {
            var latestRows = inRange.GroupBy(r => r.Key).Select(g => g.OrderByDescending(r => r.Time).First()).ToList();
            return ResultShapes.Totals(spec.Metrics, breakdown, spec.Limit, [.. latestRows.Select(r => (r.Key, r.Metrics))], Unit);
        }

        return ResultShapes.OverTime(spec.Metrics, breakdown, spec.Limit, inRange, Unit);
    }

    /// <summary>A metric's weekly values: the 75th percentile, or (for <c>name:good</c>) the share of visits in its first, good, bin.</summary>
    private static double?[] Values(JsonElement metrics, string name, int count)
    {
        var values = new double?[count];
        var good = name.EndsWith(":good", StringComparison.Ordinal);
        if (metrics.ValueKind != JsonValueKind.Object || !metrics.TryGetProperty(name.Split(':')[0], out var metric))
        {
            return values;
        }

        var list = good
            ? metric.TryGetProperty("histogramTimeseries", out var h) && h.ValueKind == JsonValueKind.Array && h.GetArrayLength() > 0
                && h[0].TryGetProperty("densities", out var d) ? d : default
            : metric.TryGetProperty("percentilesTimeseries", out var p) && p.TryGetProperty("p75s", out var p75) ? p75 : default;
        if (list.ValueKind != JsonValueKind.Array)
        {
            return values;
        }

        var i = 0;
        foreach (var v in list.EnumerateArray().Take(count))
        {
            var n = v.ValueKind == JsonValueKind.Number ? v.GetDouble()
                : v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && double.IsFinite(s) ? s
                : (double?)null;
            values[i++] = n is { } x && good ? Math.Round(x * 100, 1) : n;
        }

        return values;
    }

    private static long? Day(JsonElement date) =>
        date.TryGetProperty("year", out var y) && date.TryGetProperty("month", out var m) && date.TryGetProperty("day", out var d)
            ? new DateTimeOffset(y.GetInt32(), m.GetInt32(), d.GetInt32(), 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()
            : null;

    private static string FormName(string form) => form switch { "PHONE" => "Phones", "DESKTOP" => "Desktops", "TABLET" => "Tablets", _ => form };

    private static Uri? Address(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.Host.Length > 0 && u.UserInfo.Length == 0 ? u : null;

    private async Task<JsonDocument> SendAsync(SourceContext context, JsonObject body, CancellationToken ct)
    {
        var key = context.Secret("apiKey") ?? (siteMaps.Value.PageSpeedApiKey is { Length: > 0 } k ? k : null)
            ?? throw new DataSourceException("Give a Google API key: this server has none of its own.");
        // In a header, not the address: addresses end up in logs.
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Goog-Api-Key", key);
        return await AdapterHttp.SendJsonAsync(context.Http, request, ct, Error);
    }

    private static string? Error(JsonElement answer)
    {
        if (!answer.TryGetProperty("error", out var error))
        {
            return null;
        }

        var code = error.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : 0;
        return code == 404
            ? "Chrome doesn't have enough visitors' numbers for this page or site (or for this kind of device)."
            : $"Chrome UX Report: {BuilderSpec.Text(error, "message") ?? "it refused the request"}";
    }
}

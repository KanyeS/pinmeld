using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// A ChurnZero account, through its REST API (an OData service at <c>{address}/public/v1/</c>, an add-on ChurnZero turns
/// on). Settings: <c>url</c> (the ChurnZero address), <c>username</c>. Secret: <c>apiKey</c>, the user's REST API key, sent
/// with the username as HTTP Basic. Query:
/// <code>{"entity":"Account","filter":"IsActive eq true","measure":"sum","field":"TotalContractAmount","groupBy":"OwnerUserAccount","over":"total","limit":10}</code>
/// <code>{"entity":"Account","measure":"count","dateField":"StartDate","over":"time"}</code>
/// Pinmeld reads the entity's rows (at most <see cref="MaxRows"/>, filtered by ChurnZero with the OData <c>filter</c> and,
/// over time, by the chart's range on <c>dateField</c>), then counts them, or sums or averages <c>field</c>: as totals
/// (per <c>groupBy</c> value, biggest first) or over time (a point per step of <c>dateField</c>).
/// </summary>
internal sealed partial class ChurnZeroAdapter : IDataSourceAdapter
{
    public const int MaxRows = 10_000;
    private const int PageSize = 1000;

    /// <summary>The entities ChurnZero's REST API offers that are worth charting; others can be typed.</summary>
    internal static readonly IReadOnlyList<CatalogEntry> Entities =
    [
        new("Account", "Customer accounts: contract amounts, renewal dates, ChurnScore, owners", "entity"),
        new("Contact", "People at the accounts", "entity"),
        new("Event", "Events tracked for accounts and contacts", "entity"),
        new("Task", "Tasks for the CSM team", "entity"),
    ];

    private static readonly string[] Measures = ["count", "sum", "avg", "min", "max"];

    public string Kind => DataSourceKinds.ChurnZero;

    public string DisplayName => "ChurnZero";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("url", "ChurnZero address", Required: true, Placeholder: "https://yourcompany.us1app.churnzero.net",
            Help: "The address you sign in to ChurnZero at."),
        new("username", "Username", Required: true, Placeholder: "you@example.com", Help: "The ChurnZero user the API key belongs to."),
        new("apiKey", "REST API key", Secret: true, Required: true,
            Help: "In ChurnZero: Admin → API Keys. The REST API is an add-on: ask your ChurnZero Customer Success Manager to turn it on."),
    ];

    public bool RawQueryNeedsAdmin => false;

    public TimeSpan CacheFor => TimeSpan.FromMinutes(10);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        if (PrometheusAdapter.BaseUri(settings.GetValueOrDefault("url")) is not { Scheme: "https" })
        {
            errors["url"] = "Give your ChurnZero address, starting https://.";
        }

        if (string.IsNullOrWhiteSpace(settings.GetValueOrDefault("username")))
        {
            errors["username"] = "Give the username the API key belongs to.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query)
    {
        if (query.ValueKind != JsonValueKind.Object)
        {
            return "Choose what to chart.";
        }

        if (!Name().IsMatch(BuilderSpec.Text(query, "entity") ?? ""))
        {
            return "Choose what to read: Account, Contact, Event...";
        }

        var measure = BuilderSpec.Text(query, "measure") ?? "count";
        if (!Measures.Contains(measure))
        {
            return $"Count the rows, or take the {string.Join(", ", Measures.Skip(1))} of a field.";
        }

        if (measure != "count" && !Name().IsMatch(BuilderSpec.Text(query, "field") ?? ""))
        {
            return "Choose the number field to add up.";
        }

        foreach (var name in new[] { "groupBy", "dateField" })
        {
            if (BuilderSpec.Text(query, name) is { Length: > 0 } value && !Name().IsMatch(value))
            {
                return "A field's name is letters, digits and underscores.";
            }
        }

        var over = BuilderSpec.Text(query, "over") ?? "total";
        if (over is not ("time" or "total"))
        {
            return "Show it over time or as totals.";
        }

        if (over == "time" && string.IsNullOrEmpty(BuilderSpec.Text(query, "dateField")))
        {
            return "Over time, choose the date field that places each row in time.";
        }

        return (BuilderSpec.Text(query, "filter") ?? "").Length > 500 ? "Keep the filter to 500 characters." : null;
    }

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        using var _ = await GetAsync(context, Address(context, "Account", null, 1, 0), ct);
    }

    /// <summary>The entities, and the fields of an Account (from one row) to group, add up or place in time by.</summary>
    public async Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct)
    {
        var entries = new List<CatalogEntry>(Entities);
        try
        {
            using var json = await GetAsync(context, Address(context, "Account", null, 1, 0), ct);
            if (Rows(json.RootElement) is [{ ValueKind: JsonValueKind.Object } first, ..])
            {
                entries.AddRange(first.EnumerateObject().Where(p => !p.Name.StartsWith('@')).Select(p => new CatalogEntry(p.Name, p.Value.ValueKind switch
                {
                    JsonValueKind.Number => "number",
                    JsonValueKind.True or JsonValueKind.False => "yes or no",
                    JsonValueKind.String when DateTime.TryParse(p.Value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _) => "date",
                    _ => "text",
                }, "field")));
            }
        }
        catch (DataSourceException)
        {
            // The entities are enough to start; fields can be typed.
        }

        var q = search?.Trim();
        return new SourceCatalog([.. entries.Where(e => string.IsNullOrEmpty(q) || e.Name.Contains(q, StringComparison.OrdinalIgnoreCase))]);
    }

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var entity = BuilderSpec.Text(query, "entity")!;
        var measure = BuilderSpec.Text(query, "measure") ?? "count";
        var field = BuilderSpec.Text(query, "field");
        var groupBy = BuilderSpec.Text(query, "groupBy") is { Length: > 0 } g ? g : null;
        var dateField = BuilderSpec.Text(query, "dateField") is { Length: > 0 } d ? d : null;
        var overTime = BuilderSpec.Text(query, "over") == "time";
        var limit = Math.Clamp(query.TryGetProperty("limit", out var l) && l.TryGetInt32(out var n) ? n : overTime ? 5 : 10, 1, overTime ? BuilderSpec.MaxSeries : BuilderSpec.MaxRows);

        var filter = BuilderSpec.Text(query, "filter") is { Length: > 0 } f ? $"({f})" : null;
        if (overTime && dateField is not null)
        {
            var inRange = $"{dateField} ge {Iso(range.From)} and {dateField} le {Iso(range.To)}";
            filter = filter is null ? inRange : $"{filter} and {inRange}";
        }

        var rows = new List<(string? Key, long? Time, double? Value)>();
        var truncated = false;
        for (var skip = 0; ; skip += PageSize)
        {
            using var json = await GetAsync(context, Address(context, entity, filter, PageSize, skip), ct);
            var page = Rows(json.RootElement);
            foreach (var row in page)
            {
                rows.Add((groupBy is null ? null : Text(row, groupBy), dateField is null ? null : Day(row, dateField, range.Step),
                    measure == "count" ? 1 : field is null ? null : Number(row, field)));
            }

            if (page.Count < PageSize)
            {
                break;
            }

            if (rows.Count >= MaxRows)
            {
                truncated = true;
                break;
            }
        }

        var result = Shape(rows, measure, field, groupBy, overTime, limit);
        return truncated ? result with { Truncated = true } : result;
    }

    /// <summary>The rows, counted or added up per group, or per point in time.</summary>
    internal static QueryResult Shape(
        IReadOnlyList<(string? Key, long? Time, double? Value)> rows, string measure, string? field, string? groupBy, bool overTime, int limit)
    {
        var label = measure == "count" ? "count" : $"{measure} of {field}";
        double? Combine(IEnumerable<double?> values)
        {
            var present = values.Where(v => v is not null).Select(v => v!.Value).ToList();
            return measure switch
            {
                "count" => present.Count,
                _ when present.Count == 0 => null,
                "sum" => present.Sum(),
                "avg" => present.Average(),
                "min" => present.Min(),
                _ => present.Max(),
            };
        }

        if (!overTime)
        {
            var totals = rows.GroupBy(r => groupBy is null ? "" : r.Key ?? "(not set)", StringComparer.Ordinal)
                .Select(grp => (Key: (string?)grp.Key, Metrics: (IReadOnlyList<double?>)[Combine(grp.Select(r => r.Value))]))
                .OrderByDescending(r => r.Metrics[0] ?? double.MinValue).ThenBy(r => r.Key, StringComparer.Ordinal).ToList();
            if (totals.Count == 0)
            {
                totals.Add((groupBy is null ? "" : null, [measure == "count" ? 0 : null]));
            }

            return ResultShapes.Totals([label], groupBy, limit, totals, _ => null);
        }

        var points = rows.Where(r => r.Time is not null)
            .GroupBy(r => (r.Time, Key: groupBy is null ? null : r.Key ?? "(not set)"))
            .Select(grp => (grp.Key.Time, grp.Key.Key, Metrics: (IReadOnlyList<double?>)[Combine(grp.Select(r => r.Value))])).ToList();
        return ResultShapes.OverTime([label], groupBy, limit, points, _ => null);
    }

    /// <summary>The rows of an OData answer: its <c>value</c> list, or the answer itself when that's a list.</summary>
    internal static IReadOnlyList<JsonElement> Rows(JsonElement answer) =>
        answer.ValueKind == JsonValueKind.Array ? [.. answer.EnumerateArray()]
        : answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray()]
        : [];

    private static string? Text(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()
            : null;

    private static double? Number(JsonElement row, string name) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.Number ? v.GetDouble()
            : v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null
            : null;

    /// <summary>The row's date, as the start of its step (a day at least) in Unix ms.</summary>
    private static long? Day(JsonElement row, string name, TimeSpan step)
    {
        if (Text(row, name) is not { } s || !DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at))
        {
            return null;
        }

        var size = Math.Max(step.Ticks, TimeSpan.TicksPerDay);
        return new DateTimeOffset(at.Ticks - (at.Ticks % size), TimeSpan.Zero).ToUnixTimeMilliseconds();
    }

    private static string Iso(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    internal static Uri Address(SourceContext context, string entity, string? filter, int top, int skip)
    {
        var baseUri = PrometheusAdapter.BaseUri(context.Setting("url")) ?? throw new DataSourceException("The ChurnZero address isn't right.");
        var query = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"$top={top}&$skip={skip}"));
        if (filter is not null)
        {
            query.Append(CultureInfo.InvariantCulture, $"&$filter={Uri.EscapeDataString(filter)}");
        }

        return new Uri(baseUri, $"public/v1/{Uri.EscapeDataString(entity)}?{query}");
    }

    private static async Task<JsonDocument> GetAsync(SourceContext context, Uri uri, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var key = context.Secret("apiKey") ?? throw new DataSourceException("The REST API key is missing.");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{context.Setting("username").Trim()}:{key}")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return await AdapterHttp.SendJsonAsync(context.Http, request, ct, e =>
            (e.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object ? BuilderSpec.Text(err, "message") : BuilderSpec.Text(e, "message")) is { Length: > 0 } m
                ? $"ChurnZero said: {m}"
                : null);
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{0,99}$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Name();
}

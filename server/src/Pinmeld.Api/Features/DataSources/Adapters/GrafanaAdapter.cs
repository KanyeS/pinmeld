using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>A data source in Grafana, as its frontend settings list it.</summary>
internal sealed record GrafanaDataSource(string Uid, string Name, string Type, bool IsDefault);

/// <summary>A dashboard found in Grafana.</summary>
internal sealed record GrafanaDashboard(string Uid, string Title, string? Folder, string? Url);

/// <summary>
/// A Grafana server, through which Pinmeld queries any of its data sources (so also kinds Pinmeld has no adapter for), and
/// whose dashboards can be imported as boards. Settings: <c>url</c>. Secrets: <c>token</c>, a service account token (the
/// Viewer role is enough). Query: <c>{"queries":[{"refId":"A","datasource":{"uid":"...","type":"prometheus"},"expr":"..."}]}</c>,
/// the targets of a Grafana panel, sent to <c>/api/ds/query</c> as they are.
/// </summary>
internal sealed class GrafanaAdapter : IDataSourceAdapter
{
    public const int MaxQueries = 10;
    public const int MaxSeries = 50;
    public const int MaxRows = 10_000;
    private const int MaxPoints = 300;

    /// <summary>
    /// Grafana data source types whose queries only read numbers in their own query language. Queries to any other type
    /// (SQL databases, Flux, anything unknown) can read whatever Grafana's connection can, so only organisation Admins write those.
    /// </summary>
    private static readonly HashSet<string> ReadOnlyTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "prometheus", "loki", "graphite", "tempo", "jaeger", "zipkin", "elasticsearch", "grafana-opensearch-datasource", "cloudwatch",
        "stackdriver", "grafana-azure-monitor-datasource", "grafana-testdata-datasource", "testdata", "datasource", "grafana",
    };

    public string Kind => DataSourceKinds.Grafana;

    public string DisplayName => "Grafana";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("url", "Address", Required: true, Placeholder: "https://grafana.example.com",
            Help: "Your Grafana. Pinmeld asks its data sources through it, and can import its dashboards as boards."),
        new("token", "Service account token", Secret: true, Required: true,
            Help: "In Grafana: Administration → Users and access → Service accounts → Add, with the Viewer role, then Add token."),
    ];

    public bool RawQueryNeedsAdmin => false;

    public TimeSpan CacheFor => TimeSpan.FromSeconds(60);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        if (PrometheusAdapter.BaseUri(settings.GetValueOrDefault("url")) is null)
        {
            errors["url"] = "Give the address, starting https:// or http://.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query)
    {
        if (query.ValueKind != JsonValueKind.Object || !query.TryGetProperty("queries", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return "Give the Grafana queries to run.";
        }

        var count = list.GetArrayLength();
        if (count is 0 or > MaxQueries)
        {
            return $"Give between 1 and {MaxQueries} queries.";
        }

        foreach (var q in list.EnumerateArray())
        {
            if (q.ValueKind != JsonValueKind.Object || Uid(q) is null)
            {
                return "Each query needs the Grafana data source it goes to.";
            }
        }

        return null;
    }

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        using var json = await SendAsync(context, HttpMethod.Get, "api/search?limit=1", null, ct);
        if (json.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new DataSourceException("That address answered, but not like Grafana does. Is it Grafana's address?");
        }
    }

    /// <summary>Grafana's data sources: Name is the uid, Description the name people know it by, Kind its type.</summary>
    public async Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct)
    {
        var sources = (await DataSourcesAsync(context, ct))
            .Where(s => string.IsNullOrWhiteSpace(search) || s.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(s => s.IsDefault).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new SourceCatalog([.. sources.Take(200).Select(s => new CatalogEntry(s.Uid, s.Name, s.Type))], sources.Count > 200);
    }

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var queries = new JsonArray();
        var refIds = new List<string>();
        var n = 0;
        foreach (var item in query.GetProperty("queries").EnumerateArray())
        {
            if (item.TryGetProperty("hide", out var hide) && hide.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            var target = JsonNode.Parse(item.GetRawText())!.AsObject();
            var refId = target["refId"]?.GetValueKind() == JsonValueKind.String ? target["refId"]!.GetValue<string>() : "";
            if (refId.Length == 0 || refIds.Contains(refId))
            {
                refId = ((char)('A' + n)).ToString();
            }

            target["refId"] = refId;
            target["intervalMs"] = (long)range.Step.TotalMilliseconds;
            target["maxDataPoints"] = MaxPoints;
            refIds.Add(refId);
            queries.Add(target);
            n++;
        }

        if (queries.Count == 0)
        {
            throw new DataSourceException("Every query is hidden.");
        }

        var body = new JsonObject
        {
            ["from"] = Millis(range.From).ToString(CultureInfo.InvariantCulture),
            ["to"] = Millis(range.To).ToString(CultureInfo.InvariantCulture),
            ["queries"] = queries,
        };
        using var json = await SendAsync(context, HttpMethod.Post, "api/ds/query", body.ToJsonString(), ct);
        return ToTable(json.RootElement, refIds);
    }

    public async Task<bool> NeedsAdminAsync(SourceContext context, JsonElement query, CancellationToken ct) =>
        NeedsAdmin(query, await DataSourcesAsync(context, ct));

    /// <summary>Whether any of the queries goes to a data source that isn't read-only (see <see cref="ReadOnlyTypes"/>).</summary>
    internal static bool NeedsAdmin(JsonElement query, IReadOnlyList<GrafanaDataSource> sources)
    {
        if (!query.TryGetProperty("queries", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return false; // refused as invalid anyway
        }

        foreach (var q in list.EnumerateArray())
        {
            var uid = Uid(q);
            var source = sources.FirstOrDefault(s => s.Uid == uid)
                ?? throw new DataSourceException($"Grafana has no data source \"{uid}\" that this token can use.");
            if (!ReadOnlyTypes.Contains(source.Type))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Grafana's data sources, from its frontend settings (which a Viewer can read; /api/datasources needs more).</summary>
    public static async Task<List<GrafanaDataSource>> DataSourcesAsync(SourceContext context, CancellationToken ct)
    {
        using var json = await SendAsync(context, HttpMethod.Get, "api/frontend/settings", null, ct);
        if (!json.RootElement.TryGetProperty("datasources", out var all) || all.ValueKind != JsonValueKind.Object)
        {
            throw new DataSourceException("That address answered, but not like Grafana does. Is it Grafana's address?");
        }

        var sources = new List<GrafanaDataSource>();
        foreach (var p in all.EnumerateObject())
        {
            var uid = Text(p.Value, "uid");
            var type = Text(p.Value, "type") ?? "";
            if (uid is null || uid == "-- Mixed --" || uid == "-- Dashboard --" || p.Name.StartsWith("-- ", StringComparison.Ordinal) && type != "datasource")
            {
                continue;
            }

            sources.Add(new GrafanaDataSource(uid, Text(p.Value, "name") ?? p.Name, type,
                p.Value.TryGetProperty("isDefault", out var d) && d.ValueKind == JsonValueKind.True));
        }

        return sources;
    }

    public static async Task<List<GrafanaDashboard>> DashboardsAsync(SourceContext context, string? search, CancellationToken ct)
    {
        var path = "api/search?type=dash-db&limit=100" + (string.IsNullOrWhiteSpace(search) ? "" : "&query=" + Uri.EscapeDataString(search.Trim()));
        using var json = await SendAsync(context, HttpMethod.Get, path, null, ct);
        if (json.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new DataSourceException("That address answered, but not like Grafana does. Is it Grafana's address?");
        }

        return [.. json.RootElement.EnumerateArray()
            .Where(d => Text(d, "uid") is not null)
            .Select(d => new GrafanaDashboard(Text(d, "uid")!, Text(d, "title") ?? "Untitled", Text(d, "folderTitle"), Text(d, "url")))];
    }

    /// <summary>A dashboard's JSON model and its metadata (<c>{"dashboard":...,"meta":...}</c>).</summary>
    public static async Task<JsonDocument> DashboardAsync(SourceContext context, string uid, CancellationToken ct) =>
        await SendAsync(context, HttpMethod.Get, "api/dashboards/uid/" + Uri.EscapeDataString(uid), null, ct);

    /// <summary>The page in Grafana for a path it gave (e.g. a dashboard's <c>/d/uid/name</c>).</summary>
    internal static string? PageUrl(SourceContext context, string? path) =>
        PrometheusAdapter.BaseUri(context.Setting("url")) is { } baseUri && path is { Length: > 0 } && path.StartsWith('/')
            ? new Uri(baseUri, path.TrimStart('/')).AbsoluteUri
            : null;

    /// <summary>
    /// Grafana's answer (results by refId, each a list of data frames) as one table. Frames with a time field become
    /// series, joined on time; if none has one, the first frame is the table as it is.
    /// </summary>
    internal static QueryResult ToTable(JsonElement answer, IReadOnlyList<string> refIds)
    {
        var results = answer.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Object ? r : default;
        var frames = new List<JsonElement>();
        var errors = new List<string>();
        foreach (var refId in refIds)
        {
            if (results.ValueKind != JsonValueKind.Object || !results.TryGetProperty(refId, out var result))
            {
                continue;
            }

            if (Text(result, "error") is { Length: > 0 } error)
            {
                errors.Add(error);
            }

            if (result.TryGetProperty("frames", out var f) && f.ValueKind == JsonValueKind.Array)
            {
                frames.AddRange(f.EnumerateArray().Where(x => FrameFields(x).Count > 0));
            }
        }

        if (frames.Count == 0 && errors.Count > 0)
        {
            throw new DataSourceException("Grafana: " + string.Join("; ", errors.Distinct()));
        }

        var timed = frames.Where(f => FrameFields(f).Any(x => Text(x, "type") == "time")).ToList();
        return timed.Count > 0 || frames.Count == 0 ? Series(timed) : Table(frames[0]);
    }

    private static QueryResult Series(List<JsonElement> frames)
    {
        var series = new List<(string Name, List<(long Time, double? Value)> Points)>();
        var truncated = false;
        foreach (var frame in frames)
        {
            var fields = FrameFields(frame);
            var values = Values(frame);
            var timeIndex = fields.FindIndex(x => Text(x, "type") == "time");
            if (timeIndex < 0 || timeIndex >= values.Count)
            {
                continue;
            }

            var times = values[timeIndex].EnumerateArray().Select(t => t.ValueKind == JsonValueKind.Number ? t.GetInt64() : (long?)null).ToList();
            for (var i = 0; i < fields.Count && i < values.Count; i++)
            {
                if (Text(fields[i], "type") != "number")
                {
                    continue;
                }

                if (series.Count == MaxSeries)
                {
                    truncated = true;
                    break;
                }

                var points = new List<(long, double?)>();
                var j = 0;
                foreach (var v in values[i].EnumerateArray())
                {
                    if (j < times.Count && times[j] is { } time)
                    {
                        points.Add((time, v.ValueKind == JsonValueKind.Number && double.IsFinite(v.GetDouble()) ? v.GetDouble() : null));
                    }

                    j++;
                }

                series.Add((SeriesName(frame, fields[i], fields.Count(x => Text(x, "type") == "number")), points));
            }
        }

        var names = Unique([.. series.Select(s => s.Name)]);
        var rows = new SortedDictionary<long, object?[]>();
        for (var i = 0; i < series.Count; i++)
        {
            foreach (var (time, value) in series[i].Points)
            {
                if (!rows.TryGetValue(time, out var row))
                {
                    rows[time] = row = new object?[series.Count + 1];
                    row[0] = time;
                }

                row[i + 1] = value;
            }
        }

        var kept = rows.Values.TakeLast(MaxRows).ToList();
        return new QueryResult([new ResultColumn("time", ColumnType.Time), .. names.Select(n => new ResultColumn(n, ColumnType.Number))], kept)
        {
            Truncated = truncated || kept.Count < rows.Count,
        };
    }

    private static QueryResult Table(JsonElement frame)
    {
        var fields = FrameFields(frame);
        var values = Values(frame);
        var columns = fields.Select(f => new ResultColumn(
            FieldName(f), Text(f, "type") switch { "time" => ColumnType.Time, "number" => ColumnType.Number, _ => ColumnType.Text })).ToList();
        var length = values.Count == 0 ? 0 : values.Min(v => v.GetArrayLength());
        var rows = new List<IReadOnlyList<object?>>();
        for (var r = 0; r < length && r < MaxRows; r++)
        {
            var row = new object?[columns.Count];
            for (var c = 0; c < columns.Count && c < values.Count; c++)
            {
                var v = values[c][r];
                row[c] = columns[c].Type switch
                {
                    ColumnType.Time => v.ValueKind == JsonValueKind.Number ? v.GetInt64() : null,
                    ColumnType.Number => v.ValueKind == JsonValueKind.Number && double.IsFinite(v.GetDouble()) ? v.GetDouble() : null,
                    _ => v.ValueKind switch
                    {
                        JsonValueKind.String => v.GetString(),
                        JsonValueKind.Null or JsonValueKind.Undefined => null,
                        _ => v.GetRawText(),
                    },
                };
            }

            rows.Add(row);
        }

        return new QueryResult(columns, rows) { Truncated = length > MaxRows };
    }

    /// <summary>
    /// A series' name: what the source called it (Prometheus' legend), else its labels, else the frame's name, else the field's.
    /// </summary>
    private static string SeriesName(JsonElement frame, JsonElement field, int numbersInFrame)
    {
        if (field.TryGetProperty("config", out var config) && config.ValueKind == JsonValueKind.Object
            && (Text(config, "displayNameFromDS") ?? Text(config, "displayName")) is { Length: > 0 } shown)
        {
            return shown;
        }

        var name = FieldName(field);
        if (field.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Object && labels.EnumerateObject().Any())
        {
            var text = string.Join(", ", labels.EnumerateObject().Where(p => p.Name != "__name__").Select(p => $"{p.Name}=\"{p.Value.GetString()}\""));
            var metric = labels.TryGetProperty("__name__", out var m) ? m.GetString() : name is "Value" or "value" ? null : name;
            return text.Length == 0 ? metric ?? name : $"{metric}{{{text}}}";
        }

        var frameName = frame.TryGetProperty("schema", out var schema) ? Text(schema, "name") : null;
        return frameName is { Length: > 0 } && (numbersInFrame == 1 || name is "Value" or "value") ? frameName : name;
    }

    private static string FieldName(JsonElement field) => Text(field, "name") is { Length: > 0 } n ? n : "value";

    private static List<JsonElement> FrameFields(JsonElement frame) =>
        frame.TryGetProperty("schema", out var schema) && schema.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Array
            ? [.. fields.EnumerateArray()]
            : [];

    private static List<JsonElement> Values(JsonElement frame) =>
        frame.TryGetProperty("data", out var data) && data.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Array
            ? [.. values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.Array)]
            : [];

    private static List<string> Unique(List<string> names)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        return [.. names.Select(name =>
        {
            var count = seen.GetValueOrDefault(name) + 1;
            seen[name] = count;
            return count == 1 ? name : $"{name} ({count})";
        })];
    }

    private static string? Uid(JsonElement query) =>
        query.TryGetProperty("datasource", out var ds) && ds.ValueKind == JsonValueKind.Object && Text(ds, "uid") is { Length: > 0 } uid ? uid : null;

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long Millis(DateTime time) => new DateTimeOffset(time, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static async Task<JsonDocument> SendAsync(SourceContext context, HttpMethod method, string path, string? body, CancellationToken ct)
    {
        var baseUri = PrometheusAdapter.BaseUri(context.Setting("url")) ?? throw new DataSourceException("The data source has no address.");
        using var request = new HttpRequestMessage(method, new Uri(baseUri, path));
        if (context.Secret("token") is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return await AdapterHttp.SendJsonAsync(context.Http, request, ct, ErrorMessage);
    }

    /// <summary>What Grafana said went wrong: its message, or the queries' errors (a bad query answers 400 with those).</summary>
    internal static string? ErrorMessage(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (e.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Object)
        {
            var errors = results.EnumerateObject().Select(r => Text(r.Value, "error")).OfType<string>().Where(x => x.Length > 0).Distinct().ToList();
            if (errors.Count > 0)
            {
                return "Grafana: " + string.Join("; ", errors);
            }
        }

        return Text(e, "message") is { Length: > 0 } m ? $"Grafana: {m}" : null;
    }
}

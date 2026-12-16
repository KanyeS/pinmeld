using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pinmeld.Api.Features.DataSources.Schema;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// A Power BI semantic model (dataset), queried with DAX through the executeQueries REST API as a Microsoft Entra app (a
/// service principal). Settings: <c>tenantId</c>, <c>clientId</c>, <c>workspaceId</c>, <c>datasetId</c>; secret:
/// <c>clientSecret</c>. Queries are either built from the model's measures and columns, which Pinmeld writes as DAX:
/// <code>{"measures":["Total Sales"],"date":{"table":"Date","column":"Date"},"breakdown":{"table":"Product","column":"Category"},"over":"time","limit":5}</code>
/// or hand-written DAX, which only organisation Admins may save: <c>{"dax":"EVALUATE ..."}</c>, where <c>{{from}}</c> and
/// <c>{{to}}</c> become the chart's range as DAX date-times.
/// </summary>
internal sealed partial class PowerBiAdapter(TimeProvider clock) : IDataSourceAdapter, ISchemaSource
{
    public const int MaxMeasures = 5;
    public const int MaxSeries = 10;
    public const int MaxTotalRows = 50;
    private const string ApiUrl = "https://api.powerbi.com/v1.0/myorg/";
    private const string Scope = "https://analysis.windows.net/powerbi/api/.default";

    private const string SetupHelp =
        "Check that a Fabric admin turned on \"Service principals can call Fabric public APIs\" and \"Semantic model Execute Queries REST API\" "
        + "in the tenant settings, and that the app is a Member or Contributor of the workspace (or has Build permission on the model).";

    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Until)> _tokens = new();

    public string Kind => DataSourceKinds.PowerBi;

    public string DisplayName => "Power BI";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("tenantId", "Tenant ID", Required: true, Placeholder: "contoso.onmicrosoft.com or 00000000-0000-…",
            Help: "Your Microsoft Entra tenant: its ID or its domain."),
        new("clientId", "App (client) ID", Required: true, Placeholder: "00000000-0000-0000-0000-000000000000",
            Help: "The Entra app registration Pinmeld signs in as. It needs no API permissions of its own; Power BI's tenant settings and workspace access decide what it can read."),
        new("workspaceId", "Workspace ID", Required: true, Placeholder: "00000000-0000-0000-0000-000000000000",
            Help: "In Power BI, open the workspace: it's the ID after /groups/ in the address."),
        new("datasetId", "Semantic model (dataset) ID", Required: true, Placeholder: "00000000-0000-0000-0000-000000000000",
            Help: "Open the semantic model's settings: it's the ID after /datasets/ in the address."),
        new("clientSecret", "Client secret", Secret: true, Required: true, Help: "One of the app's client secrets (its value, not its ID)."),
    ];

    /// <summary>Builder queries only read measures; hand-written DAX is decided per query (<see cref="NeedsAdminAsync"/>).</summary>
    public bool RawQueryNeedsAdmin => false;

    /// <summary>Power BI allows 120 queries a minute per user, and models refresh a few times a day at most.</summary>
    public TimeSpan CacheFor => TimeSpan.FromMinutes(10);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        var tenant = settings.GetValueOrDefault("tenantId")?.Trim() ?? "";
        if (!Guid.TryParse(tenant, out _) && !TenantDomain().IsMatch(tenant))
        {
            errors["tenantId"] = "Give the tenant's ID (a GUID) or its domain, like contoso.onmicrosoft.com.";
        }

        foreach (var (name, label) in new[] { ("clientId", "The app's ID"), ("workspaceId", "The workspace ID"), ("datasetId", "The semantic model's ID") })
        {
            if (!Guid.TryParse(settings.GetValueOrDefault(name)?.Trim(), out _))
            {
                errors[name] = $"{label} is a GUID, like 00000000-0000-0000-0000-000000000000.";
            }
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query)
    {
        if (query.ValueKind != JsonValueKind.Object)
        {
            return "Choose what to chart.";
        }

        if (query.TryGetProperty("dax", out var dax))
        {
            var text = dax.ValueKind == JsonValueKind.String ? dax.GetString()!.Trim() : "";
            return text.Length is 0 or > 20_000 || !(text.StartsWith("EVALUATE", StringComparison.OrdinalIgnoreCase) || text.StartsWith("DEFINE", StringComparison.OrdinalIgnoreCase))
                ? "Write a DAX query that starts with EVALUATE (or DEFINE), of up to 20,000 characters."
                : null;
        }

        var measures = Strings(query, "measures");
        if (measures.Count is 0 or > MaxMeasures || measures.Any(m => m.Length > 200))
        {
            return $"Choose between 1 and {MaxMeasures} measures.";
        }

        var over = Text(query, "over") ?? "time";
        if (over is not ("time" or "total"))
        {
            return "Show it over time or as totals.";
        }

        var date = Column(query, "date");
        if (over == "time" && date is null)
        {
            return "Choose the date column the chart runs along.";
        }

        if (query.TryGetProperty("breakdown", out var b) && b.ValueKind != JsonValueKind.Null && Column(query, "breakdown") is null)
        {
            return "Choose a column to break it down by.";
        }

        return over == "time" && Column(query, "breakdown") is not null && measures.Count > 1
            ? "Broken down over time, a chart shows one measure."
            : null;
    }

    /// <summary>Hand-written DAX can read anything in the model: only organisation Admins write it.</summary>
    public Task<bool> NeedsAdminAsync(SourceContext context, JsonElement query, CancellationToken ct) =>
        Task.FromResult(query.ValueKind == JsonValueKind.Object && query.TryGetProperty("dax", out _));

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        var token = await TokenAsync(context, ct);
        using var _ = await SendAsync(context, token, HttpMethod.Get, $"{ApiUrl}groups/{context.Setting("workspaceId")}/datasets/{context.Setting("datasetId")}", null, ct);
        using var __ = await DaxAsync(context, token, "EVALUATE ROW(\"ok\", 1)", ct);
    }

    /// <summary>The model's measures (kind <c>measure</c>, the table they're in as the description) and columns (kind <c>column:&lt;type&gt;</c>).</summary>
    public async Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct)
    {
        var model = await ModelAsync(context, ct);
        var q = search?.Trim();
        var entries = model.Measures.Select(m => new CatalogEntry(m.Name, m.Table, "measure"))
            .Concat(model.Columns.Select(c => new CatalogEntry(c.Name, c.Table, "column:" + c.Type)))
            .Where(e => string.IsNullOrEmpty(q) || e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)
            .ToList();
        return new SourceCatalog(entries);
    }

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var token = await TokenAsync(context, ct);
        if (query.TryGetProperty("dax", out var dax))
        {
            var text = dax.GetString()!.Replace("{{from}}", Literal(range.From), StringComparison.Ordinal).Replace("{{to}}", Literal(range.To), StringComparison.Ordinal);
            using var raw = await DaxAsync(context, token, text, ct);
            return ResultShapes.FromObjects(Rows(raw.RootElement), Unbracket);
        }

        var spec = Spec.From(query);
        using var json = await DaxAsync(context, token, Build(spec, range), ct);
        return Shape(spec, Rows(json.RootElement));
    }

    /* ------------------------------------------------------------------ the builder's DAX */

    internal sealed record ColumnRef(string Table, string Column)
    {
        /// <summary>'Table'[Column], quoted the DAX way: quotes in the table's name doubled, closing brackets in the column's.</summary>
        public string Dax => $"'{Table.Replace("'", "''", StringComparison.Ordinal)}'[{Column.Replace("]", "]]", StringComparison.Ordinal)}]";
    }

    internal sealed record Spec(IReadOnlyList<string> Measures, ColumnRef? Date, ColumnRef? Breakdown, bool OverTime, int Limit)
    {
        public static Spec From(JsonElement query)
        {
            var overTime = (Text(query, "over") ?? "time") == "time";
            var limit = query.TryGetProperty("limit", out var l) && l.TryGetInt32(out var n) ? n : overTime ? 5 : 10;
            return new Spec(Strings(query, "measures"), Column(query, "date"), Column(query, "breakdown"), overTime,
                Math.Clamp(limit, 1, overTime ? MaxSeries : MaxTotalRows));
        }
    }

    private static string Measure(string name) => $"[{name.Replace("]", "]]", StringComparison.Ordinal)}]";

    /// <summary>
    /// The DAX for a builder query. Every name is quoted, so a name can't end the quote and add DAX of its own, and the range
    /// is written by Pinmeld as DATE() literals. Totals are the top rows by the first measure.
    /// </summary>
    internal static string Build(Spec spec, TimeRange range)
    {
        var groupBy = new List<string>();
        if (spec.OverTime)
        {
            groupBy.Add(spec.Date!.Dax);
        }

        if (spec.Breakdown is { } b)
        {
            groupBy.Add(b.Dax);
        }

        var args = new List<string>(groupBy);
        if (spec.Date is { } date)
        {
            args.Add($"FILTER(ALL({date.Dax}), {date.Dax} >= {Literal(range.From.Date)} && {date.Dax} <= {Literal(range.To)})");
        }

        args.AddRange(spec.Measures.Select((m, i) => $"\"m{i}\", {Measure(m)}"));
        var table = $"SUMMARIZECOLUMNS(\n    {string.Join(",\n    ", args)}\n)";
        if (spec.OverTime)
        {
            return $"EVALUATE\n{table}\nORDER BY {spec.Date!.Dax}";
        }

        return spec.Breakdown is null
            ? $"EVALUATE\n{table}"
            : $"EVALUATE\nTOPN({spec.Limit + 1}, {table}, [m0], DESC)\nORDER BY [m0] DESC";
    }

    /// <summary>The answer to a builder query as a chart's table. Cells come back in the order they were asked for, nulls included.</summary>
    internal static QueryResult Shape(Spec spec, IReadOnlyList<JsonElement> rows)
    {
        var cells = rows.Select(r => r.ValueKind == JsonValueKind.Object ? r.EnumerateObject().Select(p => ResultShapes.Cell(p.Value)).ToList() : []).ToList();
        var names = spec.Measures;
        string? Unit(int i) => null;
        var offset = (spec.OverTime ? 1 : 0) + (spec.Breakdown is null ? 0 : 1);
        IReadOnlyList<double?> Values(List<object?> r) => [.. names.Select((_, i) => ResultShapes.Number(r.ElementAtOrDefault(offset + i)))];
        string? Key(List<object?> r) => spec.Breakdown is null ? null : r.ElementAtOrDefault(spec.OverTime ? 1 : 0) is { } k ? Convert.ToString(k, CultureInfo.InvariantCulture) : null;
        if (!spec.OverTime)
        {
            return ResultShapes.Totals(names, spec.Breakdown?.Column, spec.Limit, [.. cells.Select(r => (Key(r), Values(r)))], Unit);
        }

        return ResultShapes.OverTime(names, spec.Breakdown?.Column, spec.Limit, [.. cells.Select(r => (ResultShapes.Time(r.ElementAtOrDefault(0)), Key(r), Values(r)))], Unit);
    }

    /// <summary>A moment as a DAX date-time literal.</summary>
    internal static string Literal(DateTime t) => string.Create(CultureInfo.InvariantCulture,
        $"(DATE({t.Year}, {t.Month}, {t.Day}) + TIME({t.Hour}, {t.Minute}, {t.Second}))");

    /// <summary>"Sales[Amount]" → "Amount", "[Total]" → "Total": answers' columns as people name them.</summary>
    private static string Unbracket(string name)
    {
        var open = name.LastIndexOf('[');
        return open >= 0 && name.EndsWith(']') ? name[(open + 1)..^1] : name;
    }

    /* ------------------------------------------------------------------ the model */

    internal sealed record ModelColumn(string Table, string Name, string Type);

    internal sealed record ModelMeasure(string Table, string Name);

    /// <param name="Cardinality">Like "many-one": the from side's, then the to side's.</param>
    internal sealed record ModelRelationship(string FromTable, string FromColumn, string ToTable, string ToColumn, string Cardinality, bool Active, bool BothWays);

    internal sealed record Model(IReadOnlyList<string> Tables, IReadOnlyList<ModelColumn> Columns, IReadOnlyList<ModelMeasure> Measures, IReadOnlyList<ModelRelationship> Relationships);

    /// <summary>The model's visible tables, columns, measures and relationships, read with DAX's INFO.VIEW functions.</summary>
    internal async Task<Model> ModelAsync(SourceContext context, CancellationToken ct)
    {
        var token = await TokenAsync(context, ct);
        async Task<List<Dictionary<string, object?>>> InfoAsync(string function)
        {
            using var json = await DaxAsync(context, token, $"EVALUATE {function}()", ct);
            return [.. Rows(json.RootElement).Where(r => r.ValueKind == JsonValueKind.Object)
                .Select(r => r.EnumerateObject().ToDictionary(p => Unbracket(p.Name), p => ResultShapes.Cell(p.Value), StringComparer.OrdinalIgnoreCase))];
        }

        static string S(Dictionary<string, object?> row, string name) => row.GetValueOrDefault(name) is { } v ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";
        static bool Hidden(Dictionary<string, object?> row) => row.GetValueOrDefault("IsHidden") is true or "true" or "True";

        List<Dictionary<string, object?>> tables, columns, measures;
        try
        {
            tables = await InfoAsync("INFO.VIEW.TABLES");
            columns = await InfoAsync("INFO.VIEW.COLUMNS");
            measures = await InfoAsync("INFO.VIEW.MEASURES");
        }
        catch (DataSourceException ex) when (ex.Message.Contains("INFO.VIEW", StringComparison.OrdinalIgnoreCase))
        {
            throw new DataSourceException("This model can't list its tables (INFO.VIEW needs a recent Power BI). Write the measure and column names by hand.");
        }

        List<Dictionary<string, object?>> relationships;
        try
        {
            relationships = await InfoAsync("INFO.VIEW.RELATIONSHIPS");
        }
        catch (DataSourceException)
        {
            relationships = [];
        }

        var visibleTables = tables.Where(t => !Hidden(t) && S(t, "Name").Length > 0).Select(t => S(t, "Name")).ToList();
        var visible = visibleTables.ToHashSet(StringComparer.Ordinal);
        return new Model(
            visibleTables,
            [.. columns.Where(c => !Hidden(c) && visible.Contains(S(c, "Table")) && S(c, "Name").Length > 0 && !S(c, "Name").StartsWith("RowNumber", StringComparison.Ordinal))
                .Select(c => new ModelColumn(S(c, "Table"), S(c, "Name"), TypeName(S(c, "DataType"))))],
            [.. measures.Where(m => !Hidden(m) && S(m, "Name").Length > 0).Select(m => new ModelMeasure(S(m, "Table"), S(m, "Name")))],
            [.. relationships.Select(r => new ModelRelationship(
                S(r, "FromTable"), S(r, "FromColumn"), S(r, "ToTable"), S(r, "ToColumn"),
                $"{Side(S(r, "FromCardinality"))}-{Side(S(r, "ToCardinality"))}",
                !(r.GetValueOrDefault("IsActive") is false or "false" or "False"),
                S(r, "CrossFilteringBehavior").Contains("Both", StringComparison.OrdinalIgnoreCase)))
                .Where(r => r.FromTable.Length > 0 && r.ToTable.Length > 0)]);
    }

    /// <summary>The model as a schema map: tables and their columns, and its relationships (declared, as the model has them).</summary>
    public async Task<SchemaModel> ReadSchemaAsync(SourceContext context, CancellationToken ct)
    {
        var model = await ModelAsync(context, ct);
        var measures = model.Measures.ToLookup(m => m.Table, StringComparer.Ordinal);
        var tables = model.Tables.Take(Sql.SqlAdapter.MaxTables).Select(t => new SchemaTable(
            "", t, "table", null, null,
            [.. model.Columns.Where(c => c.Table == t).Select(c => new SchemaColumn(c.Name, c.Type, true, false, null, null))],
            [],
            [.. measures[t].Select(m => m.Name)])).ToList();
        var kept = tables.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var relations = model.Relationships.Where(r => kept.Contains(r.FromTable) && kept.Contains(r.ToTable)).Select(r => new SchemaRelation(
            "", r.FromTable, [r.FromColumn], "", r.ToTable, [r.ToColumn], SchemaRelation.Declared,
            r.Cardinality + (r.Active ? "" : ", inactive") + (r.BothWays ? ", both ways" : ""))).ToList();
        return new SchemaModel(tables, relations) { Truncated = model.Tables.Count > tables.Count };
    }

    private static string Side(string cardinality) => cardinality switch
    {
        "1" or "One" => "one",
        "2" or "Many" => "many",
        _ => cardinality.ToLowerInvariant() is { Length: > 0 } c ? c : "many",
    };

    /// <summary>DAX's types, as the builder groups them: date, number or text.</summary>
    private static string TypeName(string type) => type switch
    {
        "DateTime" or "Date" or "9" => "date",
        "Int64" or "Double" or "Decimal" or "Currency" or "6" or "8" or "10" => "number",
        "Boolean" or "11" => "boolean",
        _ => "text",
    };

    /* ------------------------------------------------------------------ sign-in and requests */

    private async Task<string> TokenAsync(SourceContext context, CancellationToken ct)
    {
        var secret = context.Secret("clientSecret") ?? throw new DataSourceException("The app's client secret is missing. Add it in the source's settings.");
        var tenant = context.Setting("tenantId").Trim();
        var clientId = context.Setting("clientId").Trim();
        var cacheKey = context.SourceId + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{tenant}\n{clientId}\n{secret}")));
        var now = clock.GetUtcNow();
        if (_tokens.TryGetValue(cacheKey, out var kept) && kept.Until > now)
        {
            return kept.Token;
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://login.microsoftonline.com/{Uri.EscapeDataString(tenant)}/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = clientId, ["client_secret"] = secret, ["scope"] = Scope,
            }),
        };
        using var json = await AdapterHttp.SendJsonAsync(context.Http, request, ct, e =>
            Text(e, "error_description") is { Length: > 0 } d ? $"Microsoft refused the app: {d.Split('\n')[0].Split(" Trace ID:")[0].Trim()}" : null);
        var token = Text(json.RootElement, "access_token") ?? throw new DataSourceException("Microsoft didn't give an access token.");
        var lifetime = json.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s : 3600;
        _tokens[cacheKey] = (token, now.AddSeconds(Math.Max(60, lifetime - 300)));
        return token;
    }

    private static Task<JsonDocument> DaxAsync(SourceContext context, string token, string dax, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["queries"] = new JsonArray(new JsonObject { ["query"] = dax }),
            ["serializerSettings"] = new JsonObject { ["includeNulls"] = true },
        };
        return SendAsync(context, token, HttpMethod.Post,
            $"{ApiUrl}groups/{context.Setting("workspaceId").Trim()}/datasets/{context.Setting("datasetId").Trim()}/executeQueries", body.ToJsonString(), ct);
    }

    private static async Task<JsonDocument> SendAsync(SourceContext context, string token, HttpMethod method, string url, string? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        try
        {
            var json = await AdapterHttp.SendJsonAsync(context.Http, request, ct, ErrorMessage);
            // A query that fails can still come back 200, with the error inside its result.
            if (json.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array
                && results.EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } first && first.TryGetProperty("error", out var error))
            {
                using var wrapped = JsonDocument.Parse($"{{\"error\":{error.GetRawText()}}}");
                var message = ErrorMessage(wrapped.RootElement);
                json.Dispose();
                throw new DataSourceException(message ?? "Power BI couldn't run the query.");
            }

            return json;
        }
        catch (DataSourceException ex) when (ex.Message.StartsWith("The source refused", StringComparison.Ordinal))
        {
            throw new DataSourceException("Power BI refused the app. " + SetupHelp);
        }
        catch (DataSourceException ex) when (ex.Message.StartsWith("Not found", StringComparison.Ordinal))
        {
            throw new DataSourceException("Power BI couldn't find that workspace or semantic model, or the app isn't a member of the workspace.");
        }
    }

    /// <summary>Power BI's error in words, with what to do about the ones service principals usually meet.</summary>
    internal static string? ErrorMessage(JsonElement e)
    {
        if (!e.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var code = Text(error, "code") ?? "";
        var details = new List<string>();
        if (Text(error, "message") is { Length: > 0 } m)
        {
            details.Add(m);
        }

        if (error.TryGetProperty("pbi.error", out var pbi) && pbi.TryGetProperty("details", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            details.AddRange(list.EnumerateArray().Select(d => d.TryGetProperty("detail", out var x) ? Text(x, "value") : null).OfType<string>());
        }

        var text = string.Join(" ", details).Trim();
        var all = code + " " + text;
        if (all.Contains("row-level security", StringComparison.OrdinalIgnoreCase) || all.Contains("RLS", StringComparison.Ordinal)
            || all.Contains("effective identity", StringComparison.OrdinalIgnoreCase) || all.Contains("EffectiveIdentity", StringComparison.Ordinal))
        {
            return "This semantic model has row-level security, and Power BI doesn't let an app (a service principal) query those. "
                + "Use a model without row-level security, or a copy of it for Pinmeld's charts.";
        }

        if (code.Contains("NotAuthorized", StringComparison.OrdinalIgnoreCase) || code.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase)
            || code.Contains("Forbidden", StringComparison.OrdinalIgnoreCase) || code is "PowerBIEntityNotFound" or "ItemNotFound")
        {
            return $"Power BI refused ({code}). {SetupHelp}";
        }

        return text.Length > 0 ? $"Power BI: {text}" : code.Length > 0 ? $"Power BI: {code}" : null;
    }

    private static IReadOnlyList<JsonElement> Rows(JsonElement answer) =>
        answer.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array
        && results.EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } first
        && first.TryGetProperty("tables", out var tables) && tables.ValueKind == JsonValueKind.Array
        && tables.EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } table
        && table.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array
            ? [.. rows.EnumerateArray()]
            : [];

    private static ColumnRef? Column(JsonElement query, string name) =>
        query.TryGetProperty(name, out var c) && c.ValueKind == JsonValueKind.Object
        && Text(c, "table") is { Length: > 0 and <= 200 } table && Text(c, "column") is { Length: > 0 and <= 200 } column
            ? new ColumnRef(table, column)
            : null;

    private static List<string> Strings(JsonElement query, string name) =>
        query.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String && x.GetString()!.Trim().Length > 0).Select(x => x.GetString()!.Trim()).Distinct(StringComparer.Ordinal)]
            : [];

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9-]*(\.[A-Za-z0-9-]+)+$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TenantDomain();
}

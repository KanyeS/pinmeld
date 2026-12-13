using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// Any API that answers with JSON: an Admin gives its address (and a header with its key), and charts read rows from what
/// it answers. Settings: <c>url</c>, <c>headerName</c>. Secrets: <c>authorization</c> (sent as Authorization),
/// <c>headerValue</c>. Query:
/// <code>{"path":"stats/daily?from={{from}}&amp;to={{to}}","rows":"data.items","time":"date","fields":["visits","orders"]}</code>
/// <c>path</c> is under the address (never above it, never another host); <c>rows</c> is where the array of rows is
/// (dots and [n]; empty for the answer itself); <c>time</c> names the field holding each row's time; <c>fields</c> picks
/// the fields to keep. <c>{{from}}</c> and <c>{{to}}</c> in the path become the range (ISO 8601);
/// <c>{{fromUnix}}</c> and <c>{{toUnix}}</c>, in seconds.
/// </summary>
internal sealed partial class HttpJsonAdapter : IDataSourceAdapter
{
    public string Kind => DataSourceKinds.HttpJson;

    public string DisplayName => "JSON API";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("url", "Address", Required: true, Placeholder: "https://api.example.com/v1/",
            Help: "Charts can ask any path under this address, and only under it. End it where people's charts may start."),
        new("authorization", "Authorization header", Secret: true, Placeholder: "Bearer …", Help: "Sent as it is, if the API needs it."),
        new("headerName", "Other header", Placeholder: "X-API-Key", Help: "A header of the API's own for its key, if it uses one."),
        new("headerValue", "Other header's value", Secret: true),
    ];

    public bool RawQueryNeedsAdmin => false;

    public TimeSpan CacheFor => TimeSpan.FromSeconds(60);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        if (BaseUri(settings.GetValueOrDefault("url")) is null)
        {
            errors["url"] = "Give the address, starting https:// or http://, without a ? part.";
        }

        if (settings.GetValueOrDefault("headerName") is { Length: > 0 } header && !HeaderName().IsMatch(header))
        {
            errors["headerName"] = "A header's name is letters, digits and dashes.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query)
    {
        if (query.ValueKind != JsonValueKind.Object)
        {
            return "Say where the rows are.";
        }

        var path = BuilderSpec.Text(query, "path") ?? "";
        if (path.Length > 2000 || path.Contains("://", StringComparison.Ordinal) || path.StartsWith('/') || path.StartsWith('\\') || path.Contains('\\'))
        {
            return "The path goes under the source's address: no leading slash, no other address.";
        }

        if (path.Split('?')[0].Split('/').Any(segment => segment is ".." or "." || Uri.UnescapeDataString(segment) is ".." or "."))
        {
            return "The path can't go above the source's address.";
        }

        return (BuilderSpec.Text(query, "rows") ?? "").Length > 200 || !RowsPath().IsMatch(BuilderSpec.Text(query, "rows") ?? "")
            ? "Write where the rows are like data.items or results[0].rows."
            : null;
    }

    /// <summary>Checks the address answers. An API often has nothing at its base address, so "not found" there is fine.</summary>
    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        try
        {
            using var _ = await GetAsync(context, BaseUri(context.Setting("url"))!, ct);
        }
        catch (DataSourceException ex) when (ex.Message.StartsWith("Not found", StringComparison.Ordinal))
        {
            // It answered.
        }
    }

    /// <summary>Where the address's own answer has lists of rows (kind <c>rows</c>), to start a chart from.</summary>
    public async Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct)
    {
        JsonDocument json;
        try
        {
            json = await GetAsync(context, BaseUri(context.Setting("url"))!, ct);
        }
        catch (DataSourceException)
        {
            return new SourceCatalog([]); // nothing to suggest; charts still say where their rows are
        }

        using var _ = json;
        var found = new List<CatalogEntry>();
        void Walk(JsonElement e, string path, int depth)
        {
            if (found.Count >= 50 || depth > 4)
            {
                return;
            }

            if (e.ValueKind == JsonValueKind.Array)
            {
                var items = e.GetArrayLength();
                var first = items > 0 ? e[0] : default;
                var fields = first.ValueKind == JsonValueKind.Object ? string.Join(", ", first.EnumerateObject().Take(8).Select(p => p.Name)) : "";
                found.Add(new CatalogEntry(path, $"{items} rows" + (fields.Length > 0 ? $": {fields}" : ""), "rows"));
                if (first.ValueKind == JsonValueKind.Object)
                {
                    Walk(first, $"{path}[0]", depth + 1);
                }
            }
            else if (e.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in e.EnumerateObject().Where(p => p.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object))
                {
                    Walk(p.Value, path.Length == 0 ? p.Name : $"{path}.{p.Name}", depth + 1);
                }
            }
        }

        Walk(json.RootElement, "", 0);
        return new SourceCatalog(found);
    }

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var uri = Resolve(context.Setting("url"), BuilderSpec.Text(query, "path") ?? "", range)
            ?? throw new DataSourceException("The path goes outside the source's address.");
        using var json = await GetAsync(context, uri, ct);
        var rows = Find(json.RootElement, BuilderSpec.Text(query, "rows") ?? "")
            ?? throw new DataSourceException($"There's no list of rows at \"{BuilderSpec.Text(query, "rows")}\" in the answer.");
        var time = BuilderSpec.Text(query, "time") is { Length: > 0 } t ? t : null;
        var fields = BuilderSpec.Names(query, "fields");
        if (rows.Count > 0 && rows[0].ValueKind == JsonValueKind.Array)
        {
            // Rows as arrays: their columns are numbered.
            var width = rows.Max(r => r.ValueKind == JsonValueKind.Array ? r.GetArrayLength() : 0);
            var names = Enumerable.Range(1, width).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToList();
            return ResultShapes.FromCells(names, [.. rows.Select(r => (IReadOnlyList<object?>)[.. r.EnumerateArray().Select(ResultShapes.Cell)])], time, readNumbers: true);
        }

        var only = fields.Count == 0 ? null : time is not null && !fields.Contains(time) ? [time, .. fields] : fields;
        return ResultShapes.FromObjects(rows, timeColumn: time, only: only, readNumbers: true);
    }

    /// <summary>The path under the address, with the range filled in; null if it would leave the address.</summary>
    internal static Uri? Resolve(string? url, string path, TimeRange range)
    {
        var baseUri = BaseUri(url);
        if (baseUri is null)
        {
            return null;
        }

        var filled = path
            .Replace("{{from}}", Uri.EscapeDataString(range.From.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)), StringComparison.Ordinal)
            .Replace("{{to}}", Uri.EscapeDataString(range.To.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)), StringComparison.Ordinal)
            .Replace("{{fromUnix}}", new DateTimeOffset(range.From, TimeSpan.Zero).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{toUnix}}", new DateTimeOffset(range.To, TimeSpan.Zero).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        if (!Uri.TryCreate(baseUri, filled, out var uri))
        {
            return null;
        }

        return uri.Scheme == baseUri.Scheme && uri.Authority == baseUri.Authority
            && uri.AbsolutePath.StartsWith(baseUri.AbsolutePath, StringComparison.Ordinal)
            ? uri
            : null;
    }

    /// <summary>The rows at a path like <c>data.items</c> or <c>results[0].rows</c>; the answer itself for an empty path.</summary>
    internal static IReadOnlyList<JsonElement>? Find(JsonElement root, string path)
    {
        var e = root;
        foreach (Match part in PathPart().Matches(path))
        {
            if (part.Groups["name"].Success)
            {
                if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(part.Groups["name"].Value, out e))
                {
                    return null;
                }
            }
            else
            {
                var index = int.Parse(part.Groups["index"].Value, CultureInfo.InvariantCulture);
                if (e.ValueKind != JsonValueKind.Array || index >= e.GetArrayLength())
                {
                    return null;
                }

                e = e[index];
            }
        }

        return e.ValueKind == JsonValueKind.Array ? [.. e.EnumerateArray()] : null;
    }

    /// <summary>The address with a trailing slash; null unless it's http(s) without user info, a query or a fragment.</summary>
    internal static Uri? BaseUri(string? url) =>
        Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out var raw) && raw.Fragment.Length == 0
            ? PrometheusAdapter.BaseUri(raw.GetLeftPart(UriPartial.Path))
            : null;

    private static async Task<JsonDocument> GetAsync(SourceContext context, Uri uri, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (context.Secret("authorization") is { } authorization)
        {
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        }

        if (context.Setting("headerName") is { Length: > 0 } name && HeaderName().IsMatch(name) && context.Secret("headerValue") is { } value)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        return await AdapterHttp.SendJsonAsync(context.Http, request, ct, e =>
            (BuilderSpec.Text(e, "error") ?? BuilderSpec.Text(e, "message")) is { Length: > 0 } m ? $"The API said: {m}" : null);
    }

    [GeneratedRegex(@"^[A-Za-z0-9-]{1,100}$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex HeaderName();

    [GeneratedRegex(@"^([A-Za-z0-9_$@-]+|\[\d{1,6}\])?((\.[A-Za-z0-9_$@-]+)|(\[\d{1,6}\]))*$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex RowsPath();

    [GeneratedRegex(@"(?<name>[A-Za-z0-9_$@-]+)|\[(?<index>\d{1,6})\]", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PathPart();
}

using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// Google Analytics 4 and Search Console, with one Google service account. Settings: <c>ga4Property</c> (a GA4 property's
/// id) and/or <c>searchConsoleSite</c> (<c>sc-domain:example.com</c> or <c>https://www.example.com/</c>). Secrets:
/// <c>serviceAccount</c>, its JSON key. Queries are built from fields, never written by hand:
/// <code>{"api":"ga4","metrics":["activeUsers"],"breakdown":"country","over":"time","filter":{"dimension":"pagePath","match":"contains","value":"/blog"},"limit":5}</code>
/// <c>api</c> is <c>ga4</c> or <c>searchconsole</c>; <c>over</c> is <c>time</c> (a series a day, or an hour for short
/// ranges) or <c>total</c> (a table of the top rows by the first metric).
/// </summary>
internal sealed partial class GoogleAdapter(TimeProvider clock) : IDataSourceAdapter
{
    public const string Ga4 = "ga4";
    public const string SearchConsole = "searchconsole";
    public const int MaxMetrics = 5;
    public const int MaxSeries = 10;
    public const int MaxTotalRows = 50;
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string Ga4Url = "https://analyticsdata.googleapis.com/v1beta/";
    private const string SearchConsoleUrl = "https://www.googleapis.com/webmasters/v3/";
    private const string Scopes = "https://www.googleapis.com/auth/analytics.readonly https://www.googleapis.com/auth/webmasters.readonly";

    /// <summary>Search Console's metrics and the dimensions a chart can break them down by.</summary>
    internal static readonly IReadOnlyList<CatalogEntry> SearchConsoleFields =
    [
        new("clicks", "Clicks", "searchconsole:metric"),
        new("impressions", "Impressions", "searchconsole:metric"),
        new("ctr", "Click-through rate", "searchconsole:metric"),
        new("position", "Average position", "searchconsole:metric"),
        new("query", "Search query", "searchconsole:dimension"),
        new("page", "Page", "searchconsole:dimension"),
        new("country", "Country", "searchconsole:dimension"),
        new("device", "Device", "searchconsole:dimension"),
    ];

    private static readonly HashSet<string> SearchConsoleMetrics = ["clicks", "impressions", "ctr", "position"];
    private static readonly HashSet<string> SearchConsoleDimensions = ["query", "page", "country", "device"];

    /// <summary>Access tokens by source and key, until shortly before they run out.</summary>
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Until)> _tokens = new();

    public string Kind => DataSourceKinds.Google;

    public string DisplayName => "Google Analytics & Search Console";

    public IReadOnlyList<SettingField> Fields { get; } =
    [
        new("ga4Property", "Google Analytics 4 property ID", Placeholder: "123456789",
            Help: "In Google Analytics: Admin → Property details. Leave empty if you only want Search Console."),
        new("searchConsoleSite", "Search Console property", Placeholder: "sc-domain:example.com",
            Help: "As Search Console names it: sc-domain:example.com for a domain property, or the address with its slash, https://www.example.com/."),
        new("serviceAccount", "Service account key (JSON)", Secret: true, Required: true, Multiline: true,
            Help: "A Google Cloud service account's JSON key, with the Google Analytics Data API and Search Console API turned on in its project. "
                + "Add its email as a Viewer in Analytics (Admin → Property access management) and as a user in Search Console (Settings → Users and permissions)."),
    ];

    public bool RawQueryNeedsAdmin => false;

    /// <summary>Google keeps each property to a few thousand requests a day, and its numbers change slowly.</summary>
    public TimeSpan CacheFor => TimeSpan.FromMinutes(15);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        var property = settings.GetValueOrDefault("ga4Property");
        var site = settings.GetValueOrDefault("searchConsoleSite");
        if (string.IsNullOrWhiteSpace(property) && string.IsNullOrWhiteSpace(site))
        {
            errors["ga4Property"] = "Give a Google Analytics property, a Search Console property, or both.";
        }

        if (!string.IsNullOrWhiteSpace(property) && PropertyId(property) is null)
        {
            errors["ga4Property"] = "A GA4 property ID is a number, like 123456789.";
        }

        if (!string.IsNullOrWhiteSpace(site) && !IsSite(site))
        {
            errors["searchConsoleSite"] = "Write it as sc-domain:example.com, or an address like https://www.example.com/.";
        }

        return errors;
    }

    public IReadOnlyDictionary<string, string> ValidateSecrets(IReadOnlyDictionary<string, string> secrets)
    {
        var errors = new Dictionary<string, string>();
        if (secrets.TryGetValue("serviceAccount", out var key))
        {
            try
            {
                using var rsa = Key(key, out _);
            }
            catch (DataSourceException ex)
            {
                errors["serviceAccount"] = ex.Message;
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

        var api = Text(query, "api");
        if (api is not (Ga4 or SearchConsole))
        {
            return "Choose Google Analytics or Search Console.";
        }

        var metrics = Names(query, "metrics");
        if (metrics.Count is 0 or > MaxMetrics || metrics.Any(m => !FieldName().IsMatch(m)))
        {
            return $"Choose between 1 and {MaxMetrics} metrics.";
        }

        var breakdown = Text(query, "breakdown");
        var over = Text(query, "over") ?? "time";
        if (over is not ("time" or "total"))
        {
            return "Show it over time or as totals.";
        }

        if (breakdown is not null && !FieldName().IsMatch(breakdown))
        {
            return "That isn't a dimension.";
        }

        if (over == "time" && breakdown is not null && metrics.Count > 1)
        {
            return "Broken down over time, a chart shows one metric.";
        }

        if (api == SearchConsole && (metrics.Any(m => !SearchConsoleMetrics.Contains(m)) || breakdown is not null && !SearchConsoleDimensions.Contains(breakdown)))
        {
            return "Search Console has clicks, impressions, ctr and position, by query, page, country or device.";
        }

        if (query.TryGetProperty("filter", out var filter) && filter.ValueKind == JsonValueKind.Object)
        {
            var dimension = Text(filter, "dimension");
            if (dimension is null || !FieldName().IsMatch(dimension) || api == SearchConsole && !SearchConsoleDimensions.Contains(dimension))
            {
                return "Choose what to filter by.";
            }

            if (Text(filter, "match") is not ("exact" or "contains" or "beginsWith" or null) || (Text(filter, "value") ?? "").Length is 0 or > 500)
            {
                return "Give the filter a value of up to 500 characters.";
            }
        }

        return null;
    }

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        var token = await TokenAsync(context, ct);
        if (PropertyId(context.Setting("ga4Property")) is { } property)
        {
            using var _ = await SendAsync(context, token, HttpMethod.Get, $"{Ga4Url}properties/{property}/metadata", null, ct);
        }

        if (context.Setting("searchConsoleSite") is { Length: > 0 } site)
        {
            using var _ = await SendAsync(context, token, HttpMethod.Get, $"{SearchConsoleUrl}sites/{Uri.EscapeDataString(site)}", null, ct);
        }
    }

    /// <summary>GA4's metrics and dimensions (with the property's custom ones), and Search Console's, each kind marked by API.</summary>
    public async Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct)
    {
        var entries = new List<CatalogEntry>();
        if (PropertyId(context.Setting("ga4Property")) is { } property)
        {
            var token = await TokenAsync(context, ct);
            using var json = await SendAsync(context, token, HttpMethod.Get, $"{Ga4Url}properties/{property}/metadata", null, ct);
            foreach (var (list, kind) in new[] { ("metrics", "ga4:metric"), ("dimensions", "ga4:dimension") })
            {
                if (json.RootElement.TryGetProperty(list, out var items) && items.ValueKind == JsonValueKind.Array)
                {
                    entries.AddRange(items.EnumerateArray().Where(i => Text(i, "apiName") is not null)
                        .Select(i => new CatalogEntry(Text(i, "apiName")!, Text(i, "uiName"), kind)));
                }
            }
        }

        if (context.Setting("searchConsoleSite") is { Length: > 0 })
        {
            entries.AddRange(SearchConsoleFields);
        }

        var q = search?.Trim();
        return new SourceCatalog([.. entries.Where(e => string.IsNullOrEmpty(q)
            || e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)]);
    }

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var spec = Spec.From(query);
        var token = await TokenAsync(context, ct);
        if (spec.Api == Ga4)
        {
            var property = PropertyId(context.Setting("ga4Property")) ?? throw new DataSourceException("This source has no Google Analytics property.");
            var hourly = range.To - range.From <= TimeSpan.FromDays(3);
            using var json = await SendAsync(context, token, HttpMethod.Post, $"{Ga4Url}properties/{property}:runReport", Ga4Request(spec, range, hourly).ToJsonString(), ct);
            return Ga4Table(json.RootElement, spec, hourly);
        }

        var site = context.Setting("searchConsoleSite") is { Length: > 0 } s ? s : throw new DataSourceException("This source has no Search Console property.");
        using var answer = await SendAsync(context, token, HttpMethod.Post, $"{SearchConsoleUrl}sites/{Uri.EscapeDataString(site)}/searchAnalytics/query",
            SearchConsoleRequest(spec, range).ToJsonString(), ct);
        return SearchConsoleTable(answer.RootElement, spec);
    }

    /* ------------------------------------------------------------------ queries */

    internal sealed record Filter(string Dimension, string Match, string Value);

    internal sealed record Spec(string Api, IReadOnlyList<string> Metrics, string? Breakdown, bool OverTime, Filter? Filter, int Limit)
    {
        public static Spec From(JsonElement query)
        {
            var filter = query.TryGetProperty("filter", out var f) && f.ValueKind == JsonValueKind.Object
                ? new Filter(Text(f, "dimension")!, Text(f, "match") ?? "exact", Text(f, "value")!)
                : null;
            var overTime = (Text(query, "over") ?? "time") == "time";
            var limit = query.TryGetProperty("limit", out var l) && l.TryGetInt32(out var n) ? n : overTime ? 5 : 10;
            return new Spec(Text(query, "api")!, Names(query, "metrics"), Text(query, "breakdown"), overTime, filter,
                Math.Clamp(limit, 1, overTime ? MaxSeries : MaxTotalRows));
        }
    }

    internal static JsonObject Ga4Request(Spec spec, TimeRange range, bool hourly)
    {
        var dimensions = new JsonArray();
        if (spec.OverTime)
        {
            dimensions.Add(new JsonObject { ["name"] = hourly ? "dateHour" : "date" });
        }

        if (spec.Breakdown is { } b)
        {
            dimensions.Add(new JsonObject { ["name"] = b });
        }

        var request = new JsonObject
        {
            ["dateRanges"] = new JsonArray(new JsonObject { ["startDate"] = Day(range.From), ["endDate"] = Day(range.To) }),
            ["dimensions"] = dimensions,
            ["metrics"] = new JsonArray([.. spec.Metrics.Select(m => (JsonNode)new JsonObject { ["name"] = m })]),
            ["limit"] = spec.OverTime ? 10_000 : spec.Limit,
        };
        if (!spec.OverTime)
        {
            request["orderBys"] = new JsonArray(new JsonObject { ["metric"] = new JsonObject { ["metricName"] = spec.Metrics[0] }, ["desc"] = true });
        }

        if (spec.Filter is { } filter)
        {
            request["dimensionFilter"] = new JsonObject
            {
                ["filter"] = new JsonObject
                {
                    ["fieldName"] = filter.Dimension,
                    ["stringFilter"] = new JsonObject
                    {
                        ["matchType"] = filter.Match switch { "contains" => "CONTAINS", "beginsWith" => "BEGINS_WITH", _ => "EXACT" },
                        ["value"] = filter.Value,
                    },
                },
            };
        }

        return request;
    }

    internal static JsonObject SearchConsoleRequest(Spec spec, TimeRange range)
    {
        var dimensions = new JsonArray();
        if (spec.OverTime)
        {
            dimensions.Add("date");
        }

        if (spec.Breakdown is { } b)
        {
            dimensions.Add(b);
        }

        var request = new JsonObject
        {
            ["startDate"] = Day(range.From),
            ["endDate"] = Day(range.To),
            ["dimensions"] = dimensions,
            ["type"] = "web",
            ["dataState"] = "all",
            ["rowLimit"] = spec.OverTime ? 25_000 : spec.Limit,
        };
        if (spec.Filter is { } filter)
        {
            request["dimensionFilterGroups"] = new JsonArray(new JsonObject
            {
                ["filters"] = new JsonArray(new JsonObject
                {
                    ["dimension"] = filter.Dimension,
                    ["operator"] = filter.Match == "exact" ? "equals" : "contains",
                    ["expression"] = filter.Value,
                }),
            });
        }

        return request;
    }

    /// <summary>A runReport answer as a table: over time, a series per metric, or per breakdown value (the biggest few); else the rows as they are.</summary>
    internal static QueryResult Ga4Table(JsonElement answer, Spec spec, bool hourly)
    {
        var units = answer.TryGetProperty("metricHeaders", out var headers) && headers.ValueKind == JsonValueKind.Array
            ? headers.EnumerateArray().Select(h => Unit(Text(h, "type"))).ToList()
            : [];
        var rows = answer.TryGetProperty("rows", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().ToList() : [];
        var parsed = rows.Select(row => (
            Dimensions: Values(row, "dimensionValues"),
            Metrics: Values(row, "metricValues").Select(Number).ToList())).ToList();
        string? UnitOf(int i) => i < units.Count ? units[i] : null;
        if (!spec.OverTime)
        {
            return Totals(spec, [.. parsed.Select(p => (p.Dimensions.FirstOrDefault(), p.Metrics))], UnitOf);
        }

        return OverTime(spec, [.. parsed.Select(p => (Time: GaTime(p.Dimensions.FirstOrDefault(), hourly), Key: p.Dimensions.ElementAtOrDefault(1), p.Metrics))], UnitOf);
    }

    internal static QueryResult SearchConsoleTable(JsonElement answer, Spec spec)
    {
        var rows = answer.TryGetProperty("rows", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().ToList() : [];
        var parsed = rows.Select(row =>
        {
            var keys = row.TryGetProperty("keys", out var k) && k.ValueKind == JsonValueKind.Array ? k.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
            var metrics = spec.Metrics.Select(m => row.TryGetProperty(m, out var v) && v.ValueKind == JsonValueKind.Number
                ? (double?)(m == "ctr" ? Math.Round(v.GetDouble() * 100, 2) : m == "position" ? Math.Round(v.GetDouble(), 1) : v.GetDouble())
                : null).ToList();
            return (Keys: keys, Metrics: metrics);
        }).ToList();
        string? UnitOf(int i) => spec.Metrics[i] == "ctr" ? "%" : null;
        if (!spec.OverTime)
        {
            return Totals(spec, [.. parsed.Select(p => (p.Keys.FirstOrDefault(), p.Metrics))], UnitOf);
        }

        return OverTime(spec, [.. parsed.Select(p => (Time: ScTime(p.Keys.FirstOrDefault()), Key: p.Keys.ElementAtOrDefault(1), p.Metrics))], UnitOf);
    }

    private static QueryResult Totals(Spec spec, List<(string? Key, List<double?> Metrics)> rows, Func<int, string?> unit)
    {
        var columns = new List<ResultColumn>();
        if (spec.Breakdown is { } b)
        {
            columns.Add(new ResultColumn(b, ColumnType.Text));
        }

        columns.AddRange(spec.Metrics.Select((m, i) => new ResultColumn(m, ColumnType.Number, unit(i))));
        var kept = rows.Take(spec.Breakdown is null ? 1 : spec.Limit)
            .Select(row => (IReadOnlyList<object?>)[.. spec.Breakdown is null ? [] : new object?[] { row.Key }, .. row.Metrics.Cast<object?>()])
            .ToList();
        return new QueryResult(columns, kept) { Truncated = rows.Count > kept.Count };
    }

    private static QueryResult OverTime(Spec spec, List<(long? Time, string? Key, List<double?> Metrics)> rows, Func<int, string?> unit)
    {
        rows = [.. rows.Where(r => r.Time is not null)];
        if (spec.Breakdown is null)
        {
            var table = rows.OrderBy(r => r.Time)
                .Select(r => (IReadOnlyList<object?>)[r.Time, .. r.Metrics.Cast<object?>()]).ToList();
            return new QueryResult([new ResultColumn("time", ColumnType.Time), .. spec.Metrics.Select((m, i) => new ResultColumn(m, ColumnType.Number, unit(i)))], table);
        }

        // One series per breakdown value: the biggest few by their total.
        var keys = rows.GroupBy(r => r.Key ?? "(not set)")
            .Select(g => (Key: g.Key, Total: g.Sum(r => r.Metrics.FirstOrDefault() ?? 0)))
            .OrderByDescending(g => g.Total).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        var shown = keys.Take(spec.Limit).Select(k => k.Key).ToList();
        var index = shown.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i, StringComparer.Ordinal);
        var byTime = new SortedDictionary<long, object?[]>();
        foreach (var row in rows)
        {
            if (!index.TryGetValue(row.Key ?? "(not set)", out var i))
            {
                continue;
            }

            if (!byTime.TryGetValue(row.Time!.Value, out var cells))
            {
                byTime[row.Time.Value] = cells = new object?[shown.Count + 1];
                cells[0] = row.Time.Value;
            }

            cells[i + 1] = row.Metrics.FirstOrDefault();
        }

        return new QueryResult([new ResultColumn("time", ColumnType.Time), .. shown.Select(k => new ResultColumn(k, ColumnType.Number, unit(0)))], [.. byTime.Values])
        {
            Truncated = keys.Count > shown.Count,
        };
    }

    /* ------------------------------------------------------------------ sign-in */

    /// <summary>An access token for the service account, from a JWT it signs (Google's "two-legged" OAuth), kept until near its end.</summary>
    private async Task<string> TokenAsync(SourceContext context, CancellationToken ct)
    {
        var keyJson = context.Secret("serviceAccount") ?? throw new DataSourceException("The service account key is missing. Paste it in the source's settings.");
        var cacheKey = context.SourceId + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyJson)));
        var now = clock.GetUtcNow();
        if (_tokens.TryGetValue(cacheKey, out var kept) && kept.Until > now)
        {
            return kept.Token;
        }

        using var rsa = Key(keyJson, out var email);
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = email, scope = Scopes, aud = TokenUrl, iat = now.ToUnixTimeSeconds(), exp = now.AddHours(1).ToUnixTimeSeconds(),
        }));
        var signature = Base64Url(rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = $"{header}.{claims}.{signature}",
            }),
        };
        using var json = await AdapterHttp.SendJsonAsync(context.Http, request, ct, e =>
            Text(e, "error_description") is { Length: > 0 } d ? $"Google refused the service account: {d}" : null);
        var token = Text(json.RootElement, "access_token") ?? throw new DataSourceException("Google didn't give an access token.");
        var lifetime = json.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s : 3600;
        _tokens[cacheKey] = (token, now.AddSeconds(Math.Max(60, lifetime - 300)));
        return token;
    }

    /// <summary>The key's RSA private key and its email. Throws <see cref="DataSourceException"/> if it isn't a service account's JSON key.</summary>
    private static RSA Key(string json, out string email)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            email = Text(doc.RootElement, "client_email") ?? "";
            var pem = Text(doc.RootElement, "private_key") ?? "";
            if (Text(doc.RootElement, "type") != "service_account" || email.Length == 0 || pem.Length == 0)
            {
                throw new DataSourceException("That isn't a service account's JSON key: it needs type, client_email and private_key.");
            }

            var rsa = RSA.Create();
            try
            {
                rsa.ImportFromPem(pem);
                return rsa;
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException)
            {
                rsa.Dispose();
                throw new DataSourceException("The key's private_key can't be read. Download a new JSON key from Google Cloud.");
            }
        }
        catch (JsonException)
        {
            throw new DataSourceException("Paste the whole JSON key file Google Cloud gave you.");
        }
    }

    private static async Task<JsonDocument> SendAsync(SourceContext context, string token, HttpMethod method, string url, string? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        return await AdapterHttp.SendJsonAsync(context.Http, request, ct, e => ErrorMessage(e, context));
    }

    /// <summary>Google's error, with what to do when it's the usual one: the service account hasn't been given access.</summary>
    internal static string? ErrorMessage(JsonElement e, SourceContext context)
    {
        if (!e.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var message = Text(error, "message") ?? "Google refused.";
        if (Text(error, "status") == "PERMISSION_DENIED" || error.TryGetProperty("code", out var code) && code.TryGetInt32(out var c) && c == 403)
        {
            string? email = null;
            try
            {
                using var key = JsonDocument.Parse(context.Secret("serviceAccount") ?? "{}");
                email = Text(key.RootElement, "client_email");
            }
            catch (JsonException)
            {
                // Said elsewhere.
            }

            return $"Google: {message} Check that {email ?? "the service account"} is a Viewer of the Analytics property and a user of the Search Console property, "
                + "and that its project has the Google Analytics Data API and Search Console API turned on.";
        }

        return $"Google: {message}";
    }

    /* ------------------------------------------------------------------ small things */

    /// <summary>A GA4 property's number from "123", "properties/123" or "p123"; null if it isn't one.</summary>
    internal static string? PropertyId(string? value)
    {
        var v = (value ?? "").Trim();
        v = v.StartsWith("properties/", StringComparison.Ordinal) ? v[11..] : v.StartsWith('p') ? v[1..] : v;
        return v.Length is > 0 and <= 20 && v.All(char.IsAsciiDigit) ? v : null;
    }

    /// <summary>Whether a Search Console property is written as Google names it.</summary>
    internal static bool IsSite(string site) =>
        site.StartsWith("sc-domain:", StringComparison.Ordinal) ? site.Length > 10 && !site.Contains('/')
        : Uri.TryCreate(site, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && site.EndsWith('/');

    /// <summary>Whether a page is in a Search Console property: a domain property covers its host and subdomains; a prefix property, addresses under it.</summary>
    internal static bool Covers(string site, Uri page)
    {
        if (site.StartsWith("sc-domain:", StringComparison.Ordinal))
        {
            var domain = site[10..].ToLowerInvariant();
            var host = page.Host.ToLowerInvariant();
            return host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
        }

        return page.AbsoluteUri.StartsWith(site, StringComparison.OrdinalIgnoreCase);
    }

    private static string? Unit(string? type) => type switch
    {
        "TYPE_SECONDS" => "s",
        "TYPE_MILLISECONDS" => "ms",
        "TYPE_MINUTES" => "min",
        "TYPE_HOURS" => "h",
        _ => null,
    };

    /// <summary>GA's date (yyyyMMdd) or dateHour (yyyyMMddHH), taken as UTC, in Unix ms.</summary>
    private static long? GaTime(string? value, bool hourly) =>
        DateTime.TryParseExact(value, hourly ? "yyyyMMddHH" : "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? new DateTimeOffset(t, TimeSpan.Zero).ToUnixTimeMilliseconds()
            : null;

    private static long? ScTime(string? value) =>
        DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? new DateTimeOffset(t, TimeSpan.Zero).ToUnixTimeMilliseconds()
            : null;

    private static string Day(DateTime time) => time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static double? Number(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

    private static List<string?> Values(JsonElement row, string name) =>
        row.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array
            ? [.. values.EnumerateArray().Select(v => Text(v, "value"))]
            : [];

    private static List<string> Names(JsonElement query, string name) =>
        query.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Distinct(StringComparer.Ordinal)]
            : [];

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>GA4 and Search Console field names: letters, digits, underscores and the colon of custom ones (customEvent:plan).</summary>
    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_:]{0,99}$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex FieldName();
}

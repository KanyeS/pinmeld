using System.Globalization;
using System.Text.Json;

namespace Pinmeld.Api.Features.DataSources;

/// <summary>What a column of a result holds. Times are Unix milliseconds.</summary>
public enum ColumnType
{
    Time,
    Number,
    Text,
}

public sealed record ResultColumn(string Name, ColumnType Type, string? Unit = null);

/// <summary>A moment worth marking on a chart (a deploy, a release).</summary>
public sealed record ResultMarker(long Time, string Label, string? Url = null);

/// <summary>
/// What every data source answers with, whatever it is: a table. A time series is a table whose first column is
/// <see cref="ColumnType.Time"/> and whose other columns are series. Cells are numbers (times in Unix ms), strings or null.
/// </summary>
public sealed record QueryResult(IReadOnlyList<ResultColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows)
{
    public IReadOnlyList<ResultMarker> Markers { get; init; } = [];

    /// <summary>Set when the source had more than Pinmeld keeps (rows or series), and the rest was left out.</summary>
    public bool Truncated { get; init; }
}

/// <summary>A time range, inclusive, in UTC, with the spacing between points a chart of it needs.</summary>
public sealed record TimeRange(DateTime From, DateTime To, TimeSpan Step)
{
    /// <summary>The ranges people pick from. Anything else is given as from and to.</summary>
    public static readonly IReadOnlyList<string> Named = ["1h", "6h", "24h", "7d", "30d", "90d", "1y"];

    public static readonly TimeSpan Longest = TimeSpan.FromDays(400);

    private static readonly TimeSpan[] Steps =
    [
        TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30), TimeSpan.FromHours(1), TimeSpan.FromHours(2),
        TimeSpan.FromHours(3), TimeSpan.FromHours(6), TimeSpan.FromHours(12), TimeSpan.FromDays(1), TimeSpan.FromDays(7),
    ];

    /// <summary>
    /// The range ending now, aligned to its step so everyone asking within the same step gets the same range (and the same
    /// cached answer). Null if <paramref name="name"/> isn't a range like 1h, 24h, 7d or 30d.
    /// </summary>
    public static TimeRange? Last(string? name, DateTime now)
    {
        if (Parse(name) is not { } length)
        {
            return null;
        }

        var step = StepFor(length);
        var to = new DateTime(now.Ticks - (now.Ticks % step.Ticks), DateTimeKind.Utc);
        return new TimeRange(to - length, to, step);
    }

    /// <summary>A fixed range, or null if it's backwards or longer than <see cref="Longest"/>.</summary>
    public static TimeRange? Between(DateTime from, DateTime to)
    {
        from = DateTime.SpecifyKind(from.ToUniversalTime(), DateTimeKind.Utc);
        to = DateTime.SpecifyKind(to.ToUniversalTime(), DateTimeKind.Utc);
        return to <= from || to - from > Longest ? null : new TimeRange(from, to, StepFor(to - from));
    }

    /// <summary>A length like 90m, 24h, 7d, 2w or 1y; null otherwise.</summary>
    public static TimeSpan? Parse(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length < 2 || name.Length > 6
            || !int.TryParse(name.AsSpan(0, name.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n <= 0)
        {
            return null;
        }

        TimeSpan? length = char.ToLowerInvariant(name[^1]) switch
        {
            'm' => TimeSpan.FromMinutes(n),
            'h' => TimeSpan.FromHours(n),
            'd' => TimeSpan.FromDays(n),
            'w' => TimeSpan.FromDays(7 * n),
            'y' => TimeSpan.FromDays(365 * n),
            _ => null,
        };
        return length is { } l && l >= TimeSpan.FromMinutes(5) && l <= Longest ? l : null;
    }

    /// <summary>The smallest round step that gives at most about 300 points.</summary>
    public static TimeSpan StepFor(TimeSpan length)
    {
        var ideal = length / 300;
        return Steps.FirstOrDefault(s => s >= ideal, Steps[^1]);
    }
}

/// <summary>A field the query builder can offer (a metric name, a dimension, a column).</summary>
public sealed record CatalogEntry(string Name, string? Description = null, string? Kind = null);

public sealed record SourceCatalog(IReadOnlyList<CatalogEntry> Entries, bool Truncated = false);

/// <summary>Everything an adapter needs to reach its source. <see cref="Http"/> keeps to the networks the server allows.</summary>
internal sealed record SourceContext(Guid SourceId, IReadOnlyDictionary<string, string> Settings, IReadOnlyDictionary<string, string> Secrets, HttpClient Http)
{
    public string Setting(string name) => Settings.GetValueOrDefault(name) ?? "";

    public string? Secret(string name) => Secrets.GetValueOrDefault(name) is { Length: > 0 } s ? s : null;

    /// <summary>
    /// The source's schema map as stored, with what Admins decided (confirmed relations, hidden tables), or null until it's
    /// been read: what the chart builder joins by, where the kind has a map.
    /// </summary>
    public Func<CancellationToken, Task<Schema.SchemaModel?>>? StoredSchema { get; init; }
}

/// <summary>Why a query failed, in words to show the person. Never includes secrets.</summary>
public sealed class DataSourceException(string message) : Exception(message);

/// <summary>A setting or secret a kind of data source takes, for the apps' forms.</summary>
/// <param name="Multiline">Pasted as several lines (a key file), so shown as a text area.</param>
public sealed record SettingField(string Name, string Label, bool Secret = false, bool Required = false, string? Placeholder = null, string? Help = null, bool Multiline = false);

/// <summary>
/// One kind of data source (Prometheus, Google Analytics, Power BI...). Each is a singleton; endpoints never know which
/// kind they're talking to. Every kind answers queries with a <see cref="QueryResult"/>.
/// </summary>
internal interface IDataSourceAdapter
{
    string Kind { get; }

    string DisplayName { get; }

    /// <summary>The settings and secrets it takes.</summary>
    IReadOnlyList<SettingField> Fields { get; }

    /// <summary>Whether a hand-written query can do more than read what it's meant to (SQL, DAX): only organisation Admins write those.</summary>
    bool RawQueryNeedsAdmin { get; }

    /// <summary>How long an answer is kept before the source is asked again.</summary>
    TimeSpan CacheFor { get; }

    /// <summary>What's wrong with these settings, if anything (field name → message).</summary>
    IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings);

    /// <summary>What's wrong with the secrets being saved (only those given now), if anything (field name → message).</summary>
    IReadOnlyDictionary<string, string> ValidateSecrets(IReadOnlyDictionary<string, string> secrets) => new Dictionary<string, string>();

    /// <summary>What's wrong with this query, if anything.</summary>
    string? ValidateQuery(JsonElement query);

    /// <summary>Checks the source can be reached and the secrets work. Throws <see cref="DataSourceException"/> if not.</summary>
    Task TestAsync(SourceContext context, CancellationToken ct);

    /// <summary>What can be queried, for the builder.</summary>
    Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct);

    Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct);

    /// <summary>
    /// Whether this query is one only organisation Admins may write. Usually that's <see cref="RawQueryNeedsAdmin"/> for
    /// every query; a kind that passes queries on to other sources (Grafana) decides per query, by where it goes.
    /// </summary>
    Task<bool> NeedsAdminAsync(SourceContext context, JsonElement query, CancellationToken ct) => Task.FromResult(RawQueryNeedsAdmin);
}

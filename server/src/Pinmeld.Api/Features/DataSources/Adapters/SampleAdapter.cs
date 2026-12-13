using System.Text.Json;
using Pinmeld.Domain.DataSources;

namespace Pinmeld.Api.Features.DataSources.Adapters;

/// <summary>
/// Made-up but believable numbers for a small online shop, so charts can be tried without connecting anything (and so a
/// demo server has something to show). Query: <c>{"series":"visits"}</c>, or several, comma-separated; with
/// <c>"releases":true</c>, the shop's made-up releases (Tuesdays and Thursdays, 14:00 UTC) are marked too. The same moment
/// always gives the same number.
/// </summary>
internal sealed class SampleAdapter : IDataSourceAdapter
{
    /// <summary>Each series: (description, unit, base level, daily swing, weekly swing, noise).</summary>
    private static readonly Dictionary<string, (string Description, string Unit, double Level, double Daily, double Weekly, double Noise)> Series = new(StringComparer.OrdinalIgnoreCase)
    {
        ["visits"] = ("Visits to the shop", "visits/h", 420, 0.55, 0.2, 0.12),
        ["signups"] = ("New accounts", "signups/h", 18, 0.5, 0.25, 0.3),
        ["orders"] = ("Orders placed", "orders/h", 31, 0.6, 0.3, 0.2),
        ["checkout_errors"] = ("Failed checkouts", "errors/h", 1.2, 0.4, 0.1, 0.8),
        ["latency_p95"] = ("95th percentile page time", "ms", 380, 0.25, 0.05, 0.1),
        ["latency_p50"] = ("Median page time", "ms", 140, 0.2, 0.05, 0.08),
    };

    public string Kind => DataSourceKinds.Sample;

    public string DisplayName => "Sample data";

    public IReadOnlyList<SettingField> Fields { get; } = [];

    public bool RawQueryNeedsAdmin => false;

    public TimeSpan CacheFor => TimeSpan.FromMinutes(5);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings) => new Dictionary<string, string>();

    public string? ValidateQuery(JsonElement query) =>
        Names(query) is { Count: > 0 } names && names.All(Series.ContainsKey)
            ? null
            : $"Choose from {string.Join(", ", Series.Keys)}.";

    public Task TestAsync(SourceContext context, CancellationToken ct) => Task.CompletedTask;

    public Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct) =>
        Task.FromResult(new SourceCatalog([.. Series
            .Where(s => string.IsNullOrWhiteSpace(search) || s.Key.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(s => new CatalogEntry(s.Key, s.Value.Description, s.Value.Unit))]));

    public Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var names = Names(query);
        var rows = new List<IReadOnlyList<object?>>();
        for (var t = range.From; t <= range.To; t += range.Step)
        {
            var row = new object?[names.Count + 1];
            row[0] = new DateTimeOffset(t, TimeSpan.Zero).ToUnixTimeMilliseconds();
            for (var i = 0; i < names.Count; i++)
            {
                row[i + 1] = Math.Round(Value(names[i], t), 2);
            }

            rows.Add(row);
        }

        var markers = query.TryGetProperty("releases", out var r) && r.ValueKind == JsonValueKind.True ? Releases(range) : [];
        return Task.FromResult(new QueryResult(
            [new ResultColumn("time", ColumnType.Time), .. names.Select(n => new ResultColumn(n, ColumnType.Number, Series[n].Unit))], rows)
        { Markers = markers });
    }

    /// <summary>The shop's releases in the range: Tuesdays and Thursdays at 14:00 UTC, numbered by week.</summary>
    internal static List<ResultMarker> Releases(TimeRange range)
    {
        var marks = new List<ResultMarker>();
        for (var day = range.From.Date; day <= range.To; day = day.AddDays(1))
        {
            var at = day.AddHours(14);
            if (day.DayOfWeek is not (DayOfWeek.Tuesday or DayOfWeek.Thursday) || at < range.From || at > range.To)
            {
                continue;
            }

            var week = (int)((day - DateTime.UnixEpoch).TotalDays / 7) % 100;
            marks.Add(new ResultMarker(new DateTimeOffset(at, TimeSpan.Zero).ToUnixTimeMilliseconds(), $"Release 3.{week}.{(day.DayOfWeek == DayOfWeek.Tuesday ? 0 : 1)}"));
        }

        return marks;
    }

    internal static double Value(string name, DateTime t)
    {
        var (_, _, level, daily, weekly, noise) = Series[name];
        var hours = (t - DateTime.UnixEpoch).TotalHours;
        // Busiest mid-afternoon UTC, quietest overnight; weekends a little quieter.
        var day = Math.Sin((hours % 24 - 9) / 24 * 2 * Math.PI);
        var week = t.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? -1 : 0.4;
        var jitter = Hash(name, (long)Math.Floor(hours * 4)) * 2 - 1;
        return Math.Max(0, level * (1 + daily * day + weekly * week + noise * jitter));
    }

    private static List<string> Names(JsonElement query) =>
        query.ValueKind == JsonValueKind.Object && query.TryGetProperty("series", out var s) && s.ValueKind == JsonValueKind.String
            ? [.. s.GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).Take(10)]
            : [];

    /// <summary>A number in [0, 1) that's always the same for the same name and moment.</summary>
    private static double Hash(string name, long bucket)
    {
        var h = 2166136261u;
        foreach (var c in name.ToLowerInvariant() + ":" + bucket)
        {
            h = (h ^ c) * 16777619u;
        }

        h ^= h >> 15;
        h *= 2246822519u;
        h ^= h >> 13;
        return h / 4294967296.0;
    }
}

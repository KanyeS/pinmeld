using System.Globalization;
using System.Text.Json;

namespace Pinmeld.Api.Features.DataSources;

/// <summary>
/// The shapes builders' queries come back in, whatever the source: totals (a row per breakdown value, biggest first) or a
/// series over time (a line per metric, or per breakdown value); and any table of cells, with its columns' types worked out.
/// </summary>
internal static class ResultShapes
{
    /// <summary>A table of totals: the breakdown value (if there's a breakdown), then each metric; at most <paramref name="limit"/> rows.</summary>
    public static QueryResult Totals(
        IReadOnlyList<string> metrics, string? breakdown, int limit, IReadOnlyList<(string? Key, IReadOnlyList<double?> Metrics)> rows, Func<int, string?> unit)
    {
        var columns = new List<ResultColumn>();
        if (breakdown is not null)
        {
            columns.Add(new ResultColumn(breakdown, ColumnType.Text));
        }

        columns.AddRange(metrics.Select((m, i) => new ResultColumn(m, ColumnType.Number, unit(i))));
        var kept = rows.Take(breakdown is null ? 1 : limit)
            .Select(row => (IReadOnlyList<object?>)[.. breakdown is null ? [] : new object?[] { row.Key }, .. row.Metrics.Cast<object?>()])
            .ToList();
        return new QueryResult(columns, kept) { Truncated = rows.Count > kept.Count };
    }

    /// <summary>
    /// A time series: without a breakdown, a line per metric; with one, a line per breakdown value of the first metric,
    /// the <paramref name="limit"/> biggest by their total (the rest are left out, and the result says so).
    /// </summary>
    public static QueryResult OverTime(
        IReadOnlyList<string> metrics, string? breakdown, int limit, IReadOnlyList<(long? Time, string? Key, IReadOnlyList<double?> Metrics)> rows, Func<int, string?> unit)
    {
        var timed = rows.Where(r => r.Time is not null).ToList();
        if (breakdown is null)
        {
            var table = timed.OrderBy(r => r.Time)
                .Select(r => (IReadOnlyList<object?>)[r.Time, .. r.Metrics.Cast<object?>()]).ToList();
            return new QueryResult([new ResultColumn("time", ColumnType.Time), .. metrics.Select((m, i) => new ResultColumn(m, ColumnType.Number, unit(i)))], table);
        }

        var keys = timed.GroupBy(r => r.Key ?? "(not set)")
            .Select(g => (Key: g.Key, Total: g.Sum(r => r.Metrics.Count > 0 ? r.Metrics[0] ?? 0 : 0)))
            .OrderByDescending(g => g.Total).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        var shown = keys.Take(limit).Select(k => k.Key).ToList();
        var index = shown.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i, StringComparer.Ordinal);
        var byTime = new SortedDictionary<long, object?[]>();
        foreach (var row in timed)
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

            cells[i + 1] = row.Metrics.Count > 0 ? row.Metrics[0] : null;
        }

        return new QueryResult([new ResultColumn("time", ColumnType.Time), .. shown.Select(k => new ResultColumn(k, ColumnType.Number, unit(0)))], [.. byTime.Values])
        {
            Truncated = keys.Count > shown.Count,
        };
    }

    /// <summary>Named series of points as one time table: a column per series (at most <paramref name="max"/>), a row per moment.</summary>
    public static QueryResult Series(IReadOnlyList<(string Name, IReadOnlyList<(long? Time, double? Value)> Points)> series, int max, string? unit = null)
    {
        var shown = series.Take(max).ToList();
        var byTime = new SortedDictionary<long, object?[]>();
        for (var i = 0; i < shown.Count; i++)
        {
            foreach (var (time, value) in shown[i].Points)
            {
                if (time is not { } t)
                {
                    continue;
                }

                if (!byTime.TryGetValue(t, out var cells))
                {
                    byTime[t] = cells = new object?[shown.Count + 1];
                    cells[0] = t;
                }

                cells[i + 1] = value;
            }
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var columns = shown.Select(s => new ResultColumn(names.Add(s.Name) ? s.Name : $"{s.Name} ({names.Count})", ColumnType.Number, unit));
        return new QueryResult([new ResultColumn("time", ColumnType.Time), .. columns], [.. byTime.Values]) { Truncated = series.Count > shown.Count };
    }

    /// <summary>
    /// Any table (a hand-written query's answer): each column is a number if every value in it is one, a time if every
    /// value is a date or a date and time, and text otherwise. The first time column moves to the front, so it charts as a series.
    /// Cells may be numbers, strings, booleans, dates and times, or null.
    /// </summary>
    /// <param name="timeColumn">A column that holds times whatever they look like (Unix seconds or ms included), if one is known.</param>
    /// <param name="readNumbers">Whether strings that are numbers ("12.5") count as numbers: APIs often write them so.</param>
    public static QueryResult FromCells(IReadOnlyList<string> names, IReadOnlyList<IReadOnlyList<object?>> rows, string? timeColumn = null, bool readNumbers = false)
    {
        var kept = rows.Take(MetricQueryService.MaxRows).ToList();
        if (readNumbers)
        {
            kept = [.. kept.Select(r => (IReadOnlyList<object?>)[.. r.Select(c =>
                c is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : c)])];
        }
        var forced = timeColumn is null ? -1 : names.ToList().IndexOf(timeColumn);
        if (forced >= 0)
        {
            kept = [.. kept.Select(r => (IReadOnlyList<object?>)[.. r.Select((c, i) => i == forced ? AnyTime(c) : c)])];
        }

        var types = names.Select((_, i) => i == forced ? ColumnType.Time : TypeOf(kept.Select(r => i < r.Count ? r[i] : null))).ToList();
        var cells = kept.Select(r => (IReadOnlyList<object?>)[.. names.Select((_, i) => Convert(i < r.Count ? r[i] : null, types[i]))]).ToList();
        var columns = names.Select((n, i) => new ResultColumn(n, types[i])).ToList();
        var time = types.IndexOf(ColumnType.Time);
        if (time > 0)
        {
            columns.Insert(0, columns[time]);
            columns.RemoveAt(time + 1);
            cells = [.. cells.Select(r => (IReadOnlyList<object?>)[r[time], .. r.Where((_, i) => i != time)])];
        }

        return new QueryResult(columns, cells) { Truncated = rows.Count > kept.Count };
    }

    /// <summary><see cref="FromCells"/> for JSON objects (an API's rows): the columns are their properties, in the order first seen.</summary>
    public static QueryResult FromObjects(
        IReadOnlyList<JsonElement> rows, Func<string, string>? rename = null, string? timeColumn = null, IReadOnlyList<string>? only = null, bool readNumbers = false)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.Take(MetricQueryService.MaxRows).Where(r => r.ValueKind == JsonValueKind.Object))
        {
            foreach (var p in row.EnumerateObject().Where(p => seen.Add(p.Name)))
            {
                names.Add(p.Name);
            }
        }

        if (only is { Count: > 0 })
        {
            names = [.. only];
        }

        var cells = rows.Select(r => (IReadOnlyList<object?>)[.. names.Select(n => r.ValueKind == JsonValueKind.Object && r.TryGetProperty(n, out var v) ? Cell(v) : null)]).ToList();
        return FromCells([.. names.Select(n => rename?.Invoke(n) ?? n)], cells, timeColumn, readNumbers);
    }

    /// <summary>A JSON value as a cell: numbers, strings and booleans as they are; objects and arrays as their JSON.</summary>
    public static object? Cell(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Number => v.TryGetInt64(out var l) ? l : v.GetDouble(),
        JsonValueKind.String => v.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => v.GetRawText(),
    };

    /// <summary>A date or a date and time as Unix ms, read as UTC unless it says otherwise; null if it isn't one.</summary>
    public static long? Time(object? value) => value switch
    {
        DateTime d => new DateTimeOffset(DateTime.SpecifyKind(d, d.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : d.Kind)).ToUnixTimeMilliseconds(),
        DateTimeOffset o => o.ToUnixTimeMilliseconds(),
        DateOnly d => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds(),
        string s when s.Length is >= 10 and <= 40 && s[4] == '-' && s[7] == '-'
            && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) => t.ToUnixTimeMilliseconds(),
        _ => null,
    };

    /// <summary>A time however it's written: a date string, or a Unix time in seconds or milliseconds.</summary>
    public static long? AnyTime(object? value) =>
        Number(value) is { } n ? (long)(Math.Abs(n) < 100_000_000_000 ? n * 1000 : n)
        : value is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (long)(Math.Abs(d) < 100_000_000_000 ? d * 1000 : d)
        : Time(value);

    public static double? Number(object? value) => value switch
    {
        double d when double.IsFinite(d) => d,
        float f when float.IsFinite(f) => f,
        long or int or short or byte or sbyte or ulong or uint or ushort => System.Convert.ToDouble(value, CultureInfo.InvariantCulture),
        decimal m => (double)m,
        _ => null,
    };

    private static ColumnType TypeOf(IEnumerable<object?> values)
    {
        var present = values.Where(v => v is not null).ToList();
        if (present.Count == 0)
        {
            return ColumnType.Text;
        }

        if (present.All(v => Number(v) is not null))
        {
            return ColumnType.Number;
        }

        return present.All(v => Time(v) is not null) ? ColumnType.Time : ColumnType.Text;
    }

    private static object? Convert(object? value, ColumnType type) => value is null ? null : type switch
    {
        ColumnType.Number => Number(value),
        ColumnType.Time => value is long l ? l : Time(value),
        ColumnType.Text => value switch
        {
            string s => s.Length > 1000 ? s[..1000] : s,
            bool b => b ? "true" : "false",
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString(),
        },
    };
}

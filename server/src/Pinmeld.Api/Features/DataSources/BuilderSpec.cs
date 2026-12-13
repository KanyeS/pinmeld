using System.Text.Json;

namespace Pinmeld.Api.Features.DataSources;

/// <param name="Match"><c>exact</c>, <c>contains</c> or <c>beginsWith</c>.</param>
internal sealed record BuilderFilter(string Dimension, string Match, string Value);

/// <summary>
/// A chart built from fields rather than written, as several kinds take it:
/// <code>{"metrics":["visitors"],"over":"time","breakdown":"source","filter":{"dimension":"page","match":"contains","value":"/blog"},"limit":5}</code>
/// Over time it's a line per metric, or per breakdown value (the biggest <c>limit</c>); as totals, a table, biggest first.
/// </summary>
internal sealed record BuilderSpec(IReadOnlyList<string> Metrics, string? Breakdown, bool OverTime, BuilderFilter? Filter, int Limit)
{
    public const int MaxSeries = 10;
    public const int MaxRows = 50;

    public static BuilderSpec From(JsonElement query)
    {
        var filter = query.TryGetProperty("filter", out var f) && f.ValueKind == JsonValueKind.Object && Text(f, "dimension") is { } d && Text(f, "value") is { } v
            ? new BuilderFilter(d, Text(f, "match") ?? "exact", v.Trim())
            : null;
        var overTime = (Text(query, "over") ?? "time") == "time";
        var limit = query.TryGetProperty("limit", out var l) && l.TryGetInt32(out var n) ? n : overTime ? 5 : 10;
        return new BuilderSpec(Names(query, "metrics"), Text(query, "breakdown") is { Length: > 0 } b ? b : null, overTime, filter,
            Math.Clamp(limit, 1, overTime ? MaxSeries : MaxRows));
    }

    /// <summary>What's wrong with a builder query for a kind with these metrics and dimensions, if anything.</summary>
    /// <param name="matches">The filter matches the kind can do; none means it can't filter.</param>
    /// <param name="breakdownOverTime">Whether it can break a series down over time.</param>
    public static string? Validate(
        JsonElement query, IReadOnlySet<string> metrics, IReadOnlySet<string> dimensions, int maxMetrics = 5,
        IReadOnlyCollection<string>? matches = null, bool breakdownOverTime = true)
    {
        if (query.ValueKind != JsonValueKind.Object)
        {
            return "Choose what to chart.";
        }

        var over = Text(query, "over") ?? "time";
        if (over is not ("time" or "total"))
        {
            return "Show it over time or as totals.";
        }

        var spec = From(query);
        if (spec.Metrics.Count == 0 || spec.Metrics.Count > maxMetrics || spec.Metrics.Any(m => !metrics.Contains(m)))
        {
            return $"Choose between 1 and {maxMetrics} of: {string.Join(", ", metrics)}.";
        }

        if (spec.Breakdown is { } b && !dimensions.Contains(b))
        {
            return $"Break it down by one of: {string.Join(", ", dimensions)}.";
        }

        if (spec.OverTime && spec.Breakdown is not null && !breakdownOverTime)
        {
            return "This source can't break a chart down over time. Show totals instead.";
        }

        if (spec.OverTime && spec.Breakdown is not null && spec.Metrics.Count > 1)
        {
            return "Broken down over time, a chart shows one metric.";
        }

        if (query.TryGetProperty("filter", out var f) && f.ValueKind == JsonValueKind.Object)
        {
            if (matches is null || matches.Count == 0)
            {
                return "This source can't filter.";
            }

            if (spec.Filter is not { } filter || !dimensions.Contains(filter.Dimension) || !matches.Contains(filter.Match) || filter.Value.Length is 0 or > 500)
            {
                return "Choose what to filter by, and give a value of up to 500 characters.";
            }
        }

        return null;
    }

    /// <summary>The fixed metrics and dimensions of a kind, for its field picker.</summary>
    public static SourceCatalog Catalog(IEnumerable<CatalogEntry> metrics, IEnumerable<CatalogEntry> dimensions, string? search)
    {
        var q = search?.Trim();
        return new SourceCatalog([.. metrics.Select(m => m with { Kind = "metric" }).Concat(dimensions.Select(d => d with { Kind = "dimension" }))
            .Where(e => string.IsNullOrEmpty(q) || e.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) == true)]);
    }

    public static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static List<string> Names(JsonElement query, string name) =>
        query.ValueKind == JsonValueKind.Object && query.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String && x.GetString()!.Length is > 0 and <= 200).Select(x => x.GetString()!).Distinct(StringComparer.Ordinal)]
            : [];
}

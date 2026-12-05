namespace Pinmeld.Api.Hosting.Performance;

/// <summary>One feature or one of its endpoints (or hub messages) over the window.</summary>
/// <param name="Calls">Requests, hub messages, or (for background work) queries.</param>
/// <param name="Failed">Server errors (5xx) and exceptions.</param>
/// <param name="TotalMs">Time the server spent on them, end to end, added up.</param>
/// <param name="P95Ms">95% of calls finished within this (rounded up to a histogram step).</param>
/// <param name="DbMs">Of the total, time spent in database queries.</param>
public sealed record PerformanceStatsResponse(
    string Name, long Calls, long Failed, double TotalMs, double AverageMs, double P95Ms, double MaxMs, double DbMs, long DbQueries);

/// <param name="Share">This feature's part of all the time the server spent, 0–1.</param>
/// <param name="Operations">Its endpoints and hub messages, the costliest first.</param>
public sealed record PerformanceFeatureResponse(PerformanceStatsResponse Stats, double Share, IReadOnlyList<PerformanceStatsResponse> Operations);

/// <param name="From">The window's start, or when the server started if that's later: nothing older is known.</param>
/// <param name="Features">The costliest (by total time) first.</param>
public sealed record PerformanceResponse(
    DateTime From, DateTime To, DateTime ServerStartedAt, int Minutes, long Calls, double TotalMs, double DbMs,
    IReadOnlyList<PerformanceFeatureResponse> Features);

internal static class PerformanceEndpoints
{
    /// <summary>Mapped under the admin-only group.</summary>
    public static RouteGroupBuilder MapAdminPerformanceEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapGet("/performance", (int? minutes, PerformanceRecorder recorder, TimeProvider clock) =>
        {
            var window = Math.Clamp(minutes ?? 60, 1, PerformanceRecorder.MaxMinutes);
            var now = clock.GetUtcNow().UtcDateTime;
            return TypedResults.Ok(Summarize(recorder.Snapshot(window), window, now, recorder.StartedAt));
        }).WithSummary("Where the server's time goes, per feature and endpoint, over the last few minutes (up to a day)");
        return admin;
    }

    internal static PerformanceResponse Summarize(
        Dictionary<(string Feature, string Operation), PerformanceRecorder.Stats> snapshot, int minutes, DateTime now, DateTime startedAt)
    {
        var grandTotal = snapshot.Values.Sum(s => s.TotalMs);
        var features = snapshot
            .GroupBy(kv => kv.Key.Feature, StringComparer.Ordinal)
            .Select(group =>
            {
                var total = new PerformanceRecorder.Stats();
                foreach (var (_, stats) in group)
                {
                    total.Merge(stats);
                }

                return new PerformanceFeatureResponse(
                    Describe(group.Key, total),
                    grandTotal > 0 ? total.TotalMs / grandTotal : 0,
                    [.. group.Select(kv => Describe(kv.Key.Operation, kv.Value)).OrderByDescending(o => o.TotalMs)]);
            })
            .OrderByDescending(f => f.Stats.TotalMs)
            .ToList();

        var from = now.AddMinutes(-minutes);
        return new PerformanceResponse(
            from > startedAt ? from : startedAt, now, startedAt, minutes,
            snapshot.Values.Sum(s => s.Calls), Math.Round(grandTotal, 1), Math.Round(snapshot.Values.Sum(s => s.DbMs), 1), features);
    }

    private static PerformanceStatsResponse Describe(string name, PerformanceRecorder.Stats s) => new(
        name, s.Calls, s.Failed, Math.Round(s.TotalMs, 1), s.Calls > 0 ? Math.Round(s.TotalMs / s.Calls, 2) : 0,
        Math.Round(s.Percentile(0.95), 1), Math.Round(s.MaxMs, 1), Math.Round(s.DbMs, 1), s.DbQueries);
}

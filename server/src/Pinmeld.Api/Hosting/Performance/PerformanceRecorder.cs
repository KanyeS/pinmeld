namespace Pinmeld.Api.Hosting.Performance;

/// <summary>
/// How long the server spends on each feature: every request, live (hub) message and background query, timed and kept
/// in memory a minute at a time for the last day. Only for this process: it starts empty when the server restarts, and
/// each server behind a load balancer keeps its own. Cheap enough to always run: one lock and a few additions per call.
/// </summary>
internal sealed class PerformanceRecorder(TimeProvider clock)
{
    /// <summary>How far back it remembers, in minutes.</summary>
    public const int MaxMinutes = 24 * 60;

    private readonly Minute?[] _ring = new Minute?[MaxMinutes];
    private readonly Lock _lock = new();

    public DateTime StartedAt { get; } = clock.GetUtcNow().UtcDateTime;

    public void Record(string feature, string operation, double elapsedMs, double dbMs, int dbQueries, bool failed)
    {
        var index = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
        lock (_lock)
        {
            var slot = (int)(index % MaxMinutes);
            var minute = _ring[slot];
            if (minute is null || minute.Index != index)
            {
                minute = _ring[slot] = new Minute(index);
            }

            if (!minute.Stats.TryGetValue((feature, operation), out var stats))
            {
                minute.Stats[(feature, operation)] = stats = new Stats();
            }

            stats.Add(elapsedMs, dbMs, dbQueries, failed);
        }
    }

    /// <summary>Everything recorded in the last <paramref name="minutes"/> minutes, the current one included, per feature and operation.</summary>
    public Dictionary<(string Feature, string Operation), Stats> Snapshot(int minutes)
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
        var oldest = now - Math.Clamp(minutes, 1, MaxMinutes) + 1;
        var totals = new Dictionary<(string, string), Stats>();
        lock (_lock)
        {
            foreach (var minute in _ring)
            {
                if (minute is null || minute.Index < oldest || minute.Index > now)
                {
                    continue;
                }

                foreach (var (key, stats) in minute.Stats)
                {
                    if (!totals.TryGetValue(key, out var total))
                    {
                        totals[key] = total = new Stats();
                    }

                    total.Merge(stats);
                }
            }
        }

        return totals;
    }

    private sealed class Minute(long index)
    {
        public long Index { get; } = index;
        public Dictionary<(string, string), Stats> Stats { get; } = [];
    }

    /// <summary>Calls, failures, time and database work, with a histogram of durations for percentiles.</summary>
    internal sealed class Stats
    {
        /// <summary>The histogram's bucket upper bounds in milliseconds; the last bucket holds everything slower.</summary>
        private static readonly double[] Bounds =
            [1, 2, 3, 5, 7.5, 10, 15, 20, 30, 50, 75, 100, 150, 200, 300, 500, 750, 1000, 1500, 2000, 3000, 5000, 10000, 30000];

        private readonly long[] _histogram = new long[Bounds.Length + 1];

        public long Calls { get; private set; }
        public long Failed { get; private set; }
        public double TotalMs { get; private set; }
        public double MaxMs { get; private set; }
        public double DbMs { get; private set; }
        public long DbQueries { get; private set; }

        public void Add(double elapsedMs, double dbMs, int dbQueries, bool failed)
        {
            Calls++;
            Failed += failed ? 1 : 0;
            TotalMs += elapsedMs;
            MaxMs = Math.Max(MaxMs, elapsedMs);
            DbMs += dbMs;
            DbQueries += dbQueries;
            var bucket = Array.BinarySearch(Bounds, elapsedMs);
            _histogram[bucket >= 0 ? bucket : ~bucket]++;
        }

        public void Merge(Stats other)
        {
            Calls += other.Calls;
            Failed += other.Failed;
            TotalMs += other.TotalMs;
            MaxMs = Math.Max(MaxMs, other.MaxMs);
            DbMs += other.DbMs;
            DbQueries += other.DbQueries;
            for (var i = 0; i < _histogram.Length; i++)
            {
                _histogram[i] += other._histogram[i];
            }
        }

        /// <summary>The duration <paramref name="fraction"/> of calls finished within: its bucket's upper bound, never above the slowest call.</summary>
        public double Percentile(double fraction)
        {
            if (Calls == 0)
            {
                return 0;
            }

            var rank = (long)Math.Ceiling(Calls * fraction);
            long seen = 0;
            for (var i = 0; i < _histogram.Length; i++)
            {
                seen += _histogram[i];
                if (seen >= rank)
                {
                    return i < Bounds.Length ? Math.Min(Bounds[i], MaxMs) : MaxMs;
                }
            }

            return MaxMs;
        }
    }
}

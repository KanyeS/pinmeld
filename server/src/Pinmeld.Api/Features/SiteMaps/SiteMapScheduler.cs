using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.SiteMaps;

/// <summary>
/// Queues site maps' scheduled server runs when they're due (the crawler service takes them from there), and gives up on
/// queued runs the crawler never took. Checks every minute.
/// </summary>
internal sealed partial class SiteMapScheduler(
    IServiceScopeFactory scopes, FeatureSwitches features, IOptions<SiteMapOptions> options, TimeProvider clock, ILogger<SiteMapScheduler> logger)
    : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        do
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Queues the runs due now. Returns how many were queued.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        if (!options.Value.CrawlerEnabled || !await features.IsEnabledAsync(Feature.Docs, ct) || !await features.IsEnabledAsync(Feature.SiteMaps, ct))
        {
            return 0;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;

        var stale = now - SiteMapServerEndpoints.QueueTimeout;
        await db.SiteMapRuns.Where(r => r.OnServer && r.Status == SiteMapRunStatuses.Queued && r.StartedAt < stale)
            .ExecuteUpdateAsync(u => u
                .SetProperty(r => r.Status, SiteMapRunStatuses.Failed)
                .SetProperty(r => r.Note, "The server's crawler didn't start it. Is the crawler running?")
                .SetProperty(r => r.FinishedAt, now), ct);

        var due = await db.SiteMaps
            .Where(m => m.NextRunAt != null && m.NextRunAt <= now && m.Schedule != SiteMapSchedules.None
                && db.Docs.Any(d => d.Id == m.DocId && d.DeletedAt == null && d.Kind == DocKinds.SiteMap))
            .ToListAsync(ct);
        var queued = 0;
        foreach (var map in due)
        {
            map.NextRunAt = SiteMapServerEndpoints.NextRun(map, now);
            await db.SaveChangesAsync(ct);
            if (map.ScheduledByUserId is not { } userId || map.StartUrl.Length == 0)
            {
                continue;
            }

            // A run still going (or waiting) when the next is due: this one is skipped.
            var (run, _) = await SiteMapServerEndpoints.EnqueueAsync(map, map.ScheduleMaxPages, userId, db, clock, ct);
            if (run is not null)
            {
                queued++;
            }
        }

        return queued;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Queuing scheduled site map runs failed")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}

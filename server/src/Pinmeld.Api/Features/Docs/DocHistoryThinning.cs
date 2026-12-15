using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Docs;

/// <summary>
/// Keeps doc history from growing without bound. While someone edits, an "edited" entry with the whole text is kept every
/// few minutes (see <see cref="DocsHub.AddEditRevisionsAsync"/>): fine for today, but a day of editing a long doc is a hundred
/// copies of it. Every few hours, older entries are thinned: after a day, each person's last edit of each hour is kept; after
/// a week, their last of each day. Other entries (created, renamed, moved, deleted, restored) and each doc's newest entry
/// always stay. Every entry holds the whole text, so the ones kept still show exactly what the doc was then.
/// </summary>
internal sealed partial class DocHistoryThinning(IServiceProvider services, TimeProvider clock, ILogger<DocHistoryThinning> logger) : BackgroundService
{
    public static readonly TimeSpan HourlyAfter = TimeSpan.FromDays(1);
    public static readonly TimeSpan DailyAfter = TimeSpan.FromDays(7);
    private const int DeleteBatch = 500;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Not straight away at start: the server has more pressing things to do then.
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = services.CreateAsyncScope();
                var removed = await ThinAsync(scope.ServiceProvider.GetRequiredService<PinmeldDbContext>(), clock.GetUtcNow().UtcDateTime, stoppingToken);
                if (removed > 0)
                {
                    scope.ServiceProvider.GetRequiredService<Storage.StorageMeter>().Invalidate();
                    LogThinned(logger, removed);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
    }

    /// <summary>Removes the entries the rules above don't keep; returns how many.</summary>
    internal static async Task<int> ThinAsync(PinmeldDbContext db, DateTime now, CancellationToken ct)
    {
        var hourly = now - HourlyAfter;
        var daily = now - DailyAfter;

        // Only ids and times (never the text): what's kept is worked out here, then the rest deleted by id.
        var edits = await db.DocRevisions.AsNoTracking()
            .Where(r => r.Action == DocActions.Edited && r.OccurredAt < hourly)
            .Select(r => new { r.Id, r.DocId, r.ActorUserId, r.OccurredAt })
            .ToListAsync(ct);
        if (edits.Count == 0)
        {
            return 0;
        }

        var docIds = edits.Select(e => e.DocId).Distinct().ToList();
        var newest = await db.DocRevisions.AsNoTracking().Where(r => docIds.Contains(r.DocId))
            .GroupBy(r => r.DocId).Select(g => new { DocId = g.Key, At = g.Max(r => r.OccurredAt) })
            .ToDictionaryAsync(g => g.DocId, g => g.At, ct);

        var remove = edits
            .GroupBy(e => (e.DocId, e.ActorUserId, Bucket: e.OccurredAt < daily
                ? new DateTime(e.OccurredAt.Year, e.OccurredAt.Month, e.OccurredAt.Day, 0, 0, 0, DateTimeKind.Utc)
                : new DateTime(e.OccurredAt.Year, e.OccurredAt.Month, e.OccurredAt.Day, e.OccurredAt.Hour, 0, 0, DateTimeKind.Utc)))
            .SelectMany(g => g.OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Id).Skip(1))
            .Where(e => !newest.TryGetValue(e.DocId, out var at) || e.OccurredAt < at)
            .Select(e => e.Id)
            .ToList();

        foreach (var batch in remove.Chunk(DeleteBatch))
        {
            await db.DocRevisions.Where(r => batch.Contains(r.Id)).ExecuteDeleteAsync(ct);
        }

        return remove.Count;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Thinned doc history: removed {Count} older edit entries")]
    private static partial void LogThinned(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Thinning doc history failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

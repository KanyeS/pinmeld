using System.Threading.Channels;
using Pinmeld.Api.Hosting;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Figma;

/// <summary>
/// Runs <see cref="FigmaCommentSync"/> for every site that keeps its comments in step with Figma: once a minute (Figma's
/// comment requests are its cheaper kind, and even View seats get several a minute), and straight away when Figma's
/// webhook says a file has a new comment.
/// </summary>
internal sealed partial class FigmaCommentSyncService(
    IServiceScopeFactory scopes, FeatureSwitches features, IConfiguration configuration, TimeProvider clock, ILogger<FigmaCommentSyncService> logger)
    : BackgroundService
{
    private readonly Channel<Guid> kicks = Channel.CreateBounded<Guid>(new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>One sync at a time, so a webhook and the minute's round never sync a site at once.</summary>
    private readonly SemaphoreSlim running = new(1, 1);

    private TimeSpan Every => TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("Figma:CommentSyncSeconds", 60), 15, 3600));

    /// <summary>Syncs a site's comments soon (a webhook said its file has a new comment, or sync was just turned on).</summary>
    public void Kick(Guid docId) => kicks.Writer.TryWrite(docId);

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(RoundsAsync(stoppingToken), KicksAsync(stoppingToken));

    private async Task RoundsAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await GuardedAsync(() => RunAllAsync(stoppingToken));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task KicksAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var docId in kicks.Reader.ReadAllAsync(stoppingToken))
            {
                await GuardedAsync(() => RunOneAsync(docId, stoppingToken));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task GuardedAsync(Func<Task<int>> run)
    {
        try
        {
            await run();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(logger, ex);
        }
    }

    /// <summary>Syncs every site that keeps its comments in step. Returns how many things changed.</summary>
    public Task<int> RunAllAsync(CancellationToken ct) => RunAsync(null, ct);

    /// <summary>Syncs one site, if it keeps its comments in step.</summary>
    public Task<int> RunOneAsync(Guid docId, CancellationToken ct) => RunAsync(docId, ct);

    private async Task<int> RunAsync(Guid? docId, CancellationToken ct)
    {
        if (!await features.IsEnabledAsync(Feature.Figma, ct))
        {
            return 0;
        }

        await running.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            var sync = scope.ServiceProvider.GetRequiredService<FigmaCommentSync>();
            var sources = await db.FigmaSiteSources.Where(s => s.SyncComments && (docId == null || s.DocId == docId)).ToListAsync(ct);
            var changed = 0;
            foreach (var source in sources)
            {
                try
                {
                    changed += await sync.SyncAsync(source, ct);
                }
                catch (Exception ex) when (ex is FigmaException or FigmaAccountNeededException)
                {
                    // Said on the site's page; tried again next round.
                    db.ChangeTracker.Clear();
                    var failed = await db.FigmaSiteSources.SingleAsync(s => s.DocId == source.DocId, ct);
                    failed.SyncError = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
                    await db.SaveChangesAsync(ct);
                }
            }

            return changed;
        }
        finally
        {
            running.Release();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Syncing Figma comments failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

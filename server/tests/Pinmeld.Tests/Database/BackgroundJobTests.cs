using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Demo;
using Pinmeld.Api.Features.DataSources.Schema;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Figma;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Kanban;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Features.Presence;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Api.Features.Updates;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Database;

/// <summary>
/// Runs each background job once, so <see cref="TableScanTests"/> always sees its queries. Left to their timers, they'd only
/// run when the tests take long enough, and that check would pass or fail by how busy the computer is.
/// </summary>
[Collection(Group)]
public sealed class BackgroundJobTests
{
    public const string Group = "background jobs";

    private static readonly Dictionary<Type, Func<IServiceProvider, CancellationToken, Task>> Rounds = new()
    {
        [typeof(DocEditBuffer)] = (s, ct) => s.GetRequiredService<DocEditBuffer>().FlushAsync(ct),
        [typeof(DocHistoryThinning)] = (s, ct) => DocHistoryThinning.ThinAsync(s.GetRequiredService<PinmeldDbContext>(), DateTime.UtcNow, ct),
        [typeof(FigmaCommentSyncService)] = (s, ct) => s.GetRequiredService<FigmaCommentSyncService>().RunAllAsync(ct),
        [typeof(IssueSyncService)] = async (s, ct) =>
        {
            await s.GetRequiredService<IssueSyncService>().RunOnceAsync(ct);
            await s.GetRequiredService<IssueSyncService>().RunWantedAsync(ct);
        },
        [typeof(KanbanSyncService)] = (s, ct) => s.GetRequiredService<KanbanSyncService>().RunAsync(ct),
        [typeof(NotificationDispatcher)] = (s, ct) => s.GetRequiredService<NotificationDispatcher>().RunOnceAsync(ct),
        [typeof(PresenceRevalidator)] = (s, ct) => s.GetRequiredService<PresenceRevalidator>().RevalidateAsync(ct),
        [typeof(SchemaRefresher)] = (s, ct) => s.GetRequiredService<SchemaRefresher>().RunAsync(ct),
        [typeof(SiteMapScheduler)] = (s, ct) => s.GetRequiredService<SiteMapScheduler>().RunAsync(ct),
        [typeof(TaskDueService)] = (s, ct) => s.GetRequiredService<TaskDueService>().RunAsync(ct),
    };

    /// <summary>They do their work as the server starts, or (the demo reset and the update check) have tests that run it.</summary>
    private static readonly HashSet<Type> NoRoundNeeded = [typeof(DemoResetService), typeof(StorageBackfill), typeof(TokenPruningService), typeof(UpdateChecker)];

    [Fact]
    public async Task Every_background_job_runs_a_round()
    {
        await using var factory = new PinmeldApiFactory(); // of its own: a round would get in the way of other tests
        await using var scope = factory.Services.CreateAsyncScope();
        var jobs = factory.Services.GetServices<IHostedService>().OfType<BackgroundService>().Select(j => j.GetType())
            .Where(t => t.Assembly == typeof(Program).Assembly).ToHashSet();

        Assert.True(jobs.SetEquals(Rounds.Keys.Concat(NoRoundNeeded)),
            "Add a new background job to Rounds (and take a removed one off): "
            + string.Join(", ", jobs.Except(Rounds.Keys).Except(NoRoundNeeded).Concat(Rounds.Keys.Concat(NoRoundNeeded).Except(jobs)).Select(t => t.Name)));
        foreach (var round in Rounds.Values)
        {
            await round(scope.ServiceProvider, CancellationToken.None);
        }
    }
}

/// <summary>Not in parallel: it starts a server of its own, and two starting at once trip over the shared bootstrap logger.</summary>
[CollectionDefinition(BackgroundJobTests.Group, DisableParallelization = true)]
public sealed class BackgroundJobGroup;

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Issues;
using Pinmeld.Infrastructure.Persistence;
using static Pinmeld.Api.Features.Kanban.KanbanMerge;

namespace Pinmeld.Api.Features.Kanban;

/// <summary>What a sync did.</summary>
public sealed record KanbanSyncResult(int Pulled, int Pushed, int Created, string? Error);

/// <summary>
/// Keeps a kanban in step with a tracker's project (Jira). Each field of each task is compared three ways: as the tracker has
/// it now, as the kanban has it now, and as both had it after the last sync (<see cref="KanbanTask.SyncedFields"/>). A field
/// that changed on one side only is copied to the other; one that changed on both goes to whichever side was edited last.
/// The kanban's side is changed as one live Yjs edit, so people with it open see it arrive.
/// <list type="bullet">
/// <item>Tasks new on the kanban become issues (unless it syncs only from the tracker, or they were there before it was
/// connected and <see cref="KanbanBoard.PushExisting"/> is off); issues new in the tracker become tasks.</item>
/// <item>Deleting is never synced: a task deleted here leaves its issue alone, and the other way round.</item>
/// <item>People match by email: the tracker's account for each person who can be assigned. An assignee in the tracker with
/// no match leaves the task unassigned here; one here with no account there leaves the issue's assignee as it is.</item>
/// </list>
/// </summary>
internal sealed partial class KanbanSync(
    PinmeldDbContext db, KanbanEditor editor, Trackers trackers, TrackerAccounts accounts, TimeProvider clock, ILogger<KanbanSync> logger)
{
    /// <summary>One sync per kanban at a time: the timer's and someone's "Sync now" don't both push the same change.</summary>
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Running = new();

    /// <summary>People's tracker accounts by email, per connection, looked up at most once an hour.</summary>
    private static readonly ConcurrentDictionary<(Guid Connection, string Email), (string? AccountId, DateTime At)> Accounts = new();

    private static readonly TimeSpan AccountsFor = TimeSpan.FromHours(1);

    /// <summary>Syncs the kanban with its tracker now. Null if it isn't connected to one (or is already syncing).</summary>
    public async Task<KanbanSyncResult?> SyncAsync(Guid kanbanId, CancellationToken ct)
    {
        var gate = Running.GetOrAdd(kanbanId, _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(0, ct))
        {
            return null;
        }

        try
        {
            return await SyncCoreAsync(kanbanId, ct);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<KanbanSyncResult?> SyncCoreAsync(Guid kanbanId, CancellationToken ct)
    {
        var board = await db.KanbanBoards.SingleOrDefaultAsync(k => k.DocId == kanbanId, ct);
        var doc = await db.Docs.AsNoTracking().Where(d => d.Id == kanbanId && d.DeletedAt == null).Select(d => new { d.CreatedByUserId }).SingleOrDefaultAsync(ct);
        if (board?.TrackerConnectionId is not { } connectionId || doc is null)
        {
            return null;
        }

        var connection = await db.IssueTrackerConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == connectionId, ct);
        var syncUser = board.ConnectedByUserId ?? doc.CreatedByUserId;
        var started = clock.GetUtcNow().UtcDateTime;
        if (connection is null || trackers.For(connection.Kind) is not IBoardSync tracker)
        {
            return await FailAsync(board, "The tracker this kanban was connected to is gone, or can't sync boards.", ct);
        }

        if (await accounts.ForBackgroundAsync(connection, [syncUser], ct) is not { } token)
        {
            return await FailAsync(board, $"No {TrackerKinds.Name(connection.Kind)} account to sync with: whoever connected the kanban needs theirs connected, or the project a shared one.", ct);
        }

        var settings = IssueService.SettingsOf(connection);
        var plan = new Plan();
        try
        {
            var state = await editor.ReadAsync(kanbanId, ct) ?? throw new InvalidOperationException("That isn't a kanban.");
            var rows = await db.KanbanTasks.Where(t => t.DocId == kanbanId).ToDictionaryAsync(t => t.TaskId, StringComparer.Ordinal, ct);
            var statuses = await accounts.WithAsync(token, t => tracker.StatusesAsync(settings, t, ct), ct);
            var map = ParseStatusMap(board.StatusMap);
            foreach (var (status, column) in DefaultStatusMap(statuses, state.Columns).Where(d => !map.ContainsKey(d.Key)))
            {
                map[status] = column;
            }

            var minutes = board.SyncedAt is { } last ? (int)Math.Ceiling((started - last).TotalMinutes) + 2 : (int?)null;
            var issues = await accounts.WithAsync(token, t => tracker.ChangedAsync(settings, t, minutes, ct), ct);
            var people = await PeopleAsync(connection.Id, kanbanId, tracker, settings, token, ct);
            var context = new SyncContext(state, rows, statuses, map, people);
            plan.PeopleByAccount = people.PersonOf;

            Pull(plan, context, issues, board.SyncDirection);
            if (board.SyncDirection == KanbanSyncDirections.Both)
            {
                await PushAsync(plan, context, tracker, settings, token, board, issues, ct);
            }

            await ApplyAsync(kanbanId, syncUser, plan, ct);

            board.SyncedAt = plan.Error is null ? started : board.SyncedAt ?? started;
            board.SyncError = plan.Error;
            board.StatusMap = WriteStatusMap(map);
            await db.SaveChangesAsync(ct);
            return new KanbanSyncResult(plan.Local.Count + plan.NewTasks.Count, plan.Pushed, plan.Created, plan.Error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(logger, ex, kanbanId);
            return await FailAsync(board, ex.Message, ct);
        }
    }

    private async Task<KanbanSyncResult> FailAsync(KanbanBoard board, string message, CancellationToken ct)
    {
        board.SyncError = message.Length > 1000 ? message[..1000] : message;
        await db.SaveChangesAsync(ct);
        return new KanbanSyncResult(0, 0, 0, board.SyncError);
    }

    /* ------------------------------------------------------------------ to the tracker */

    private async Task PushAsync(
        Plan plan, SyncContext context, IBoardSync tracker, TrackerSettings settings, TrackerToken token, KanbanBoard board, IReadOnlyList<BoardIssue> issues,
        CancellationToken ct)
    {
        var byKey = issues.ToDictionary(i => i.Key, StringComparer.Ordinal);
        foreach (var task in context.State.Ordered())
        {
            try
            {
                if (task.ExtKey is null)
                {
                    await CreateAsync(plan, context, tracker, settings, token, board, task, ct);
                    continue;
                }

                var synced = plan.Synced.GetValueOrDefault(task.Id) ?? Fields.Parse(context.Rows.GetValueOrDefault(task.Id)?.SyncedFields);
                if (synced is null)
                {
                    continue; // paired, but its issue hasn't come by since: it will
                }

                var local = context.Local(task, synced);
                var taken = plan.Local.GetValueOrDefault(task.Id).Fields ?? [];
                var changed = FieldNames.Where(n => !taken.Contains(n) && !Same(synced, local, n)).ToHashSet(StringComparer.Ordinal);
                if (changed.Count == 0)
                {
                    continue;
                }

                await PushFieldsAsync(tracker, settings, token, task.ExtKey, local, synced, changed, byKey.GetValueOrDefault(task.ExtKey), ct);
                plan.Synced[task.Id] = Merge(synced, local, changed);
                plan.Pushed++;
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                plan.Error ??= $"{task.Key}: {ex.Message}";
            }
        }
    }

    private async Task PushFieldsAsync(
        IBoardSync tracker, TrackerSettings settings, TrackerToken token, string key, Fields local, Fields? before, HashSet<string> changed, BoardIssue? issue,
        CancellationToken ct)
    {
        var change = new BoardChange(
            Title: changed.Contains("title") ? local.Title : null,
            Description: changed.Contains("description") ? local.Description : null,
            SetDue: changed.Contains("due"), Due: local.Due,
            Labels: changed.Contains("labels") ? local.Labels : null,
            Priority: changed.Contains("priority") ? local.Priority : null,
            SetAssignee: changed.Contains("assignee"), Assignee: local.Assignee);
        await accounts.WithAsync(token, async t =>
        {
            await tracker.UpdateAsync(settings, t, key, change, ct);
            return true;
        }, ct);
        if (changed.Contains("status") && local.Status.Length > 0 && local.Status != issue?.StatusId)
        {
            await accounts.WithAsync(token, async t =>
            {
                await tracker.TransitionAsync(settings, t, key, local.Status, ct);
                return true;
            }, ct);
        }

        if (changed.Contains("links"))
        {
            foreach (var link in local.Links.Except(before?.Links ?? [], StringComparer.Ordinal))
            {
                var (type, other) = (link[..link.IndexOf(':')], link[(link.IndexOf(':') + 1)..]);
                await accounts.WithAsync(token, async t =>
                {
                    await tracker.LinkAsync(settings, t, type, key, other, ct);
                    return true;
                }, ct);
            }
        }
    }

    /// <summary>A task new on the kanban: its issue, with its fields. Tasks from before the kanban was connected only if asked.</summary>
    private async Task CreateAsync(
        Plan plan, SyncContext context, IBoardSync tracker, TrackerSettings settings, TrackerToken token, KanbanBoard board, KanbanDoc.Task task,
        CancellationToken ct)
    {
        var created = DateTime.TryParse(task.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)
            ? at : DateTime.MinValue;
        if (!board.PushExisting && (board.ConnectedAt is null || created < board.ConnectedAt))
        {
            return;
        }

        var parentKey = task.Parent is { } p && context.State.Tasks.TryGetValue(p, out var parent) ? parent.ExtKey : null;
        if (task.Parent is not null && parentKey is null)
        {
            return; // its parent goes first; this one next time
        }

        var issue = await accounts.WithAsync(token, t => tracker.CreateTaskAsync(settings, t, task.Title, task.Description, task.Type, parentKey, ct), ct);
        task.ExtId = issue.ExternalId;
        task.ExtKey = issue.Key;
        task.ExtUrl = issue.Url;
        plan.Local[task.Id] = (task, ["ext"]);
        plan.Created++;

        // The rest of its fields, as for any change.
        var local = context.Local(task, null);
        var empty = new Fields(local.Title, local.Description, "", null, null, [], "medium", local.Type, parentKey, []);
        var changed = FieldNames.Where(n => !Same(empty, local, n) && n is not ("title" or "description" or "type" or "parent")).ToHashSet(StringComparer.Ordinal);
        await PushFieldsAsync(tracker, settings, token, issue.Key, local, empty, changed, null, ct);
        plan.Synced[task.Id] = local;
    }

    /* ------------------------------------------------------------------ onto the kanban */

    private async Task ApplyAsync(Guid kanbanId, Guid userId, Plan plan, CancellationToken ct)
    {
        if (plan.Local.Count == 0 && plan.NewTasks.Count == 0 && plan.Synced.Count == 0)
        {
            return;
        }

        var keys = plan.NewTasks.Count == 0 ? null : await KanbanSettings.ReserveAsync(db, kanbanId, plan.NewTasks.Count, ct);
        var now = clock.GetUtcNow().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        if (plan.Local.Count > 0 || plan.NewTasks.Count > 0)
        {
            await editor.ApplyAsync(kanbanId, userId, (ydoc, state) =>
            {
                var people = plan.PeopleByAccount;
                ApplyNewTasks(ydoc, state, plan, keys, now);
                foreach (var (id, (planned, fields)) in plan.Local)
                {
                    if (!state.Tasks.TryGetValue(id, out var task) || !plan.Synced.TryGetValue(id, out var remote))
                    {
                        continue;
                    }

                    var written = Write(task, planned, plan.Columns.GetValueOrDefault(id), remote, fields, state, people);
                    if (written.Count > 0)
                    {
                        task.UpdatedAt = now;
                        written.Add("updatedAt");
                        KanbanDoc.Update(ydoc, task, written);
                    }

                    if (fields.Contains("links"))
                    {
                        AddRelations(ydoc, state, task, remote, plan);
                    }
                }

                foreach (var relation in plan.NewRelations)
                {
                    KanbanDoc.AddRelation(ydoc, relation);
                }

                return Task.FromResult(true);
            }, ct);
        }

        // What both sides now agree on, for next time. Rows for new tasks were made when the change above was saved.
        var ids = plan.Synced.Keys.ToList();
        var rows = await db.KanbanTasks.Where(t => t.DocId == kanbanId && ids.Contains(t.TaskId)).ToListAsync(ct);
        foreach (var row in rows)
        {
            row.SyncedFields = plan.Synced[row.TaskId].ToJson();
        }

        await db.SaveChangesAsync(ct);
    }

    /* ------------------------------------------------------------------ people */

    /// <summary>The tracker accounts of everyone a task on the kanban can be assigned to (looked up by email, kept an hour).</summary>
    private async Task<People> PeopleAsync(Guid connectionId, Guid kanbanId, IBoardSync tracker, TrackerSettings settings, TrackerToken token, CancellationToken ct)
    {
        var orgIds = await db.DocOrgShares.AsNoTracking().Where(s => s.DocId == kanbanId).Select(s => s.OrganizationId).ToListAsync(ct);
        orgIds.Add(await db.Docs.AsNoTracking().Where(d => d.Id == kanbanId).Select(d => d.OrganizationId).SingleAsync(ct));
        var people = await db.OrganizationMembers.AsNoTracking().Where(m => orgIds.Contains(m.OrganizationId) && !m.User!.IsDisabled)
            .Select(m => new { m.User!.Id, m.User.Email }).Distinct().Take(200).ToListAsync(ct);
        var accountOf = new Dictionary<Guid, string>();
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var person in people.Where(p => !string.IsNullOrEmpty(p.Email)))
        {
            var key = (connectionId, person.Email.ToLowerInvariant());
            if (!Accounts.TryGetValue(key, out var known) || now - known.At > AccountsFor)
            {
                string? found = null;
                try
                {
                    found = await accounts.WithAsync(token, t => tracker.FindAccountAsync(settings, t, person.Email, ct), ct);
                }
                catch (HttpRequestException)
                {
                    // Not allowed to look people up: no one matches.
                }

                known = (found, now);
                Accounts[key] = known;
            }

            if (known.AccountId is { } account)
            {
                accountOf[person.Id] = account;
            }
        }

        return new People(accountOf, accountOf.GroupBy(a => a.Value).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.Ordinal));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Syncing kanban {KanbanId} with its tracker failed")]
    private static partial void LogFailed(ILogger logger, Exception ex, Guid kanbanId);
}

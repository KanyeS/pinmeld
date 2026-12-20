using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Kanban;

/// <summary>
/// Finding tasks, across kanbans or on one.
/// </summary>
internal static class KanbanTaskQueries
{
    public const int MaxTasks = 2000;

    internal static async Task<IResult> BoardTasksAsync(Guid kanbanId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (await KanbanSettings.CheckAsync(kanbanId, Permission.View, access, db, ct) is { } denied)
        {
            return denied;
        }

        return TypedResults.Ok(await DescribeAsync(db, db.KanbanTasks.Where(t => t.DocId == kanbanId), MaxTasks, ct));
    }

    internal static async Task<IResult> MentionsAsync(Guid kanbanId, string key, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (await KanbanSettings.CheckAsync(kanbanId, Permission.View, access, db, ct) is { } denied)
        {
            return denied;
        }

        var linkKey = DocIndexer.TaskLinkKey(key.Trim());
        var docs = await db.DocLinks.AsNoTracking().Where(l => l.TargetDocId == kanbanId && l.TargetKey == linkKey && l.SourceDocId != null)
            .Join(db.Docs.Where(d => d.DeletedAt == null), l => l.SourceDocId, d => d.Id, (l, d) => new TaskMentionResponse(d.Id, d.OrganizationId, d.Folder, d.Title))
            .Distinct().Take(100).ToListAsync(ct);
        var visible = await DocAccess.VisibleAsync(db, currentUser.Id!.Value, [.. docs.Select(d => d.DocId)], ct);
        return TypedResults.Ok(docs.Where(d => visible.Contains(d.DocId)).OrderBy(d => d.Title, StringComparer.OrdinalIgnoreCase).ToList());
    }

    internal static async Task<IResult> TasksAsync(
        Guid orgId, string? assignee, string? status, string? tag, string? due, string? q, int? limit, bool? reach,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var userId = currentUser.Id!.Value;
        var take = Math.Clamp(limit ?? 100, 1, 500);
        var tasks = await DescribeAsync(db, Filter(VisibleTasks(db, await access.GetDocScopeAsync(orgId.AsOrganization(), ct))), take, ct);
        if (reach == true)
        {
            foreach (var org in await VaultReach.OrganizationsAsync(db, orgId, ct))
            {
                if (tasks.Count >= take)
                {
                    break;
                }

                var theirs = Filter(VisibleTasks(db, org.Scope).Where(t => t.OrganizationId == org.Id));
                tasks.AddRange(await DescribeAsync(db, theirs, take - tasks.Count, ct));
            }
        }

        var visible = await DocAccess.VisibleAsync(db, userId, [.. tasks.Select(t => t.KanbanId).Distinct()], ct);
        return TypedResults.Ok(tasks.Where(t => visible.Contains(t.KanbanId)).DistinctBy(t => (t.KanbanId, t.TaskId)).ToList());

        IQueryable<KanbanTask> Filter(IQueryable<KanbanTask> query)
        {
            if (assignee == "none")
            {
                query = query.Where(t => !t.Assignees.Any());
            }
            else if (assignee is { Length: > 0 })
            {
                var person = assignee == "me" ? userId : Guid.TryParse(assignee, out var id) ? id : Guid.Empty;
                query = query.Where(t => t.Assignees.Any(a => a.UserId == person));
            }

            query = status switch
            {
                "done" => query.Where(t => t.Category == KanbanCategories.Done),
                "all" => query,
                _ => query.Where(t => t.Category != KanbanCategories.Done),
            };
            if (tag is { Length: > 0 })
            {
                var normal = DocAppearance.NormalizeTag(tag, out _) ?? "";
                query = query.Where(t => t.Tags.Any(x => x.Tag == normal));
            }

            var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
            if (due == "overdue")
            {
                query = query.Where(t => t.Due != null && t.Due < today);
            }
            else if (due == "week")
            {
                var week = today.AddDays(7);
                query = query.Where(t => t.Due != null && t.Due <= week);
            }

            if (q is { Length: > 0 })
            {
                // SQLite's LIKE ignores case (for ASCII letters).
                var pattern = "%" + q.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
                query = query.Where(t => EF.Functions.Like(t.Title, pattern, "\\") || EF.Functions.Like(t.Key, pattern, "\\"));
            }

            return query;
        }
    }

    internal static async Task<IResult> TaskByKeyAsync(Guid orgId, string key, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var wanted = key.Trim().ToUpperInvariant();
        var found = await DescribeAsync(db, VisibleTasks(db, await access.GetDocScopeAsync(orgId.AsOrganization(), ct)).Where(t => t.Key == wanted), 10, ct);
        var visible = await DocAccess.VisibleAsync(db, currentUser.Id!.Value, [.. found.Select(t => t.KanbanId).Distinct()], ct);
        // The organisation's own kanban first: keys are unique within an organisation.
        var task = found.Where(t => visible.Contains(t.KanbanId)).OrderBy(t => t.OrganizationId == orgId ? 0 : 1).FirstOrDefault();

        // A vault's task links also reach its owner's organisations, by name, when the vault has no task with the key.
        if (task is null)
        {
            foreach (var org in await VaultReach.OrganizationsAsync(db, orgId, ct))
            {
                task = (await DescribeAsync(db, VisibleTasks(db, org.Scope).Where(t => t.Key == wanted && t.OrganizationId == org.Id), 1, ct)).FirstOrDefault();
                if (task is not null)
                {
                    break;
                }
            }
        }

        return task is null ? TypedResults.NotFound() : TypedResults.Ok(task);
    }

    /// <summary>
    /// Tasks on kanbans that aren't deleted, in the organisation's spaces the caller can see or shared with it. Callers still
    /// check <see cref="DocAccess.VisibleAsync"/> on the result, which also covers the caller's own role through a share.
    /// </summary>
    private static IQueryable<KanbanTask> VisibleTasks(PinmeldDbContext db, DocScope scope)
    {
        var orgId = scope.OrganizationId;
        var shared = db.DocOrgShares.Where(s => s.OrganizationId == orgId).Select(s => s.DocId);

        // One list of kanbans, so their tasks are looked up by kanban. "In its spaces, or shared" on each task reads every task there is.
        var kanbans = scope.Filter(db.Docs).Where(d => d.DeletedAt == null && d.Kind == DocKinds.Kanban).Select(d => d.Id)
            .Union(db.Docs.Where(d => shared.Contains(d.Id) && d.DeletedAt == null && d.Kind == DocKinds.Kanban).Select(d => d.Id));
        return db.KanbanTasks.Where(t => kanbans.Contains(t.DocId));
    }

    internal static async Task<List<TaskSummaryResponse>> DescribeAsync(PinmeldDbContext db, IQueryable<KanbanTask> query, int limit, CancellationToken ct)
    {
        var rows = await query.AsNoTracking().Include(t => t.Assignees).Include(t => t.Tags)
            .OrderBy(t => t.Due == null).ThenBy(t => t.Due).ThenByDescending(t => t.UpdatedAt)
            .Take(limit).AsSplitQuery().ToListAsync(ct);
        var docIds = rows.Select(r => r.DocId).Distinct().ToList();
        var titles = await db.Docs.AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Title, ct);
        var userIds = rows.SelectMany(r => r.Assignees.Select(a => a.UserId)).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new PersonResponse(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        return [.. rows.Select(t => new TaskSummaryResponse(
            t.DocId, titles.GetValueOrDefault(t.DocId, ""), t.OrganizationId, t.TaskId, t.Key, t.Title, t.ColumnName, t.Category, t.Type, t.Priority, t.Due,
            [.. t.Assignees.Select(a => people.GetValueOrDefault(a.UserId)).OfType<PersonResponse>()], [.. t.Tags.Select(x => x.Tag).Order(StringComparer.Ordinal)],
            t.ParentTaskId, t.LinkedDocId, t.ExternalKey, t.ExternalUrl, t.UpdatedAt))];
    }
}

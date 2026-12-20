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
/// A kanban's settings (its key prefix and custom fields), the numbers of its tasks, and who can be assigned them.
/// </summary>
internal static class KanbanSettings
{
    /// <summary>Null when <paramref name="kanbanId"/> is a kanban the caller has <paramref name="permission"/> on; otherwise the answer to give.</summary>
    internal static async Task<IResult?> CheckAsync(Guid kanbanId, Permission permission, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (!await db.Docs.AsNoTracking().AnyAsync(d => d.Id == kanbanId && d.DeletedAt == null && d.Kind == DocKinds.Kanban, ct))
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckDocAsync(kanbanId.AsDoc(), permission, ct);
        return check.IsAllowed ? null : check.Denied!;
    }

    /// <summary>The kanban's own row; made if it's missing (a kanban restored from before it had one).</summary>
    internal static async Task<KanbanBoard> BoardRowAsync(PinmeldDbContext db, Guid kanbanId, CancellationToken ct)
    {
        if (await db.KanbanBoards.SingleOrDefaultAsync(k => k.DocId == kanbanId, ct) is { } row)
        {
            return row;
        }

        var doc = await db.Docs.AsNoTracking().Where(d => d.Id == kanbanId).Select(d => new { d.OrganizationId, d.Title }).SingleAsync(ct);
        row = new KanbanBoard { DocId = kanbanId, OrganizationId = doc.OrganizationId, KeyPrefix = await KanbanKind.FreePrefixAsync(db, doc.OrganizationId, KanbanBoard.PrefixFrom(doc.Title), ct) };
        db.KanbanBoards.Add(row);
        await db.SaveChangesAsync(ct);
        return row;
    }

    /// <summary>Hands out <paramref name="count"/> numbers in one statement, so no two callers get the same.</summary>
    internal static async Task<ReservedKeysResponse> ReserveAsync(PinmeldDbContext db, Guid kanbanId, int count, CancellationToken ct)
    {
        var row = await BoardRowAsync(db, kanbanId, ct);
        var next = await db.Database.SqlQuery<long>(
                $"UPDATE KanbanBoards SET NextNumber = NextNumber + {count} WHERE DocId = {kanbanId} RETURNING NextNumber AS Value")
            .ToListAsync(ct);
        return new ReservedKeysResponse(row.KeyPrefix, next.Single() - count, count);
    }

    internal static async Task<IResult> ReserveKeysAsync(Guid kanbanId, ReserveKeysRequest request, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (await CheckAsync(kanbanId, Permission.Comment, access, db, ct) is { } denied)
        {
            return denied;
        }

        if (request.Count is < 1 or > 100)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["count"] = ["Reserve between 1 and 100 keys."] });
        }

        // The prefix can change meanwhile; what's returned is read with the numbers.
        var reserved = await ReserveAsync(db, kanbanId, request.Count, ct);
        var prefix = await db.KanbanBoards.AsNoTracking().Where(k => k.DocId == kanbanId).Select(k => k.KeyPrefix).SingleAsync(ct);
        return TypedResults.Ok(reserved with { Prefix = prefix });
    }

    internal static async Task<IResult> SettingsAsync(Guid kanbanId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (await CheckAsync(kanbanId, Permission.View, access, db, ct) is { } denied)
        {
            return denied;
        }

        return TypedResults.Ok(await DescribeSettingsAsync(db, kanbanId, currentUser.Id!.Value, ct));
    }

    internal static async Task<KanbanSettingsResponse> DescribeSettingsAsync(PinmeldDbContext db, Guid kanbanId, Guid userId, CancellationToken ct)
    {
        var row = await BoardRowAsync(db, kanbanId, ct);
        var role = await DocAccess.RoleAsync(db, userId, kanbanId, includeDeleted: false, ct);
        var canManage = role?.HomeRole is { } home && home.Grants(Permission.Comment);
        KanbanTrackerResponse? tracker = null;
        if (row.TrackerConnectionId is { } connectionId)
        {
            tracker = await db.IssueTrackerConnections.AsNoTracking().Where(c => c.Id == connectionId)
                .Join(db.Projects, c => c.ProjectId, p => p.Id, (c, p) => new { c.Id, c.ProjectId, ProjectName = p.Name, c.Kind, c.Name })
                .Select(c => new KanbanTrackerResponse(c.Id, c.ProjectId, c.ProjectName, c.Kind, c.Name, new Dictionary<string, string>(), row.SyncDirection, row.SyncedAt, row.SyncError))
                .SingleOrDefaultAsync(ct);
            tracker = tracker is null ? null : tracker with { StatusMap = KanbanMerge.ParseStatusMap(row.StatusMap) };
        }

        return new KanbanSettingsResponse(kanbanId, row.KeyPrefix, canManage, tracker);
    }

    internal static async Task<IResult> UpdateSettingsAsync(
        Guid kanbanId, UpdateKanbanSettingsRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (await CheckAsync(kanbanId, Permission.View, access, db, ct) is { } denied)
        {
            return denied;
        }

        var row = await BoardRowAsync(db, kanbanId, ct);
        var role = await DocAccess.RoleAsync(db, currentUser.Id!.Value, kanbanId, includeDeleted: false, ct);
        if (role?.HomeRole is not { } home || !home.Grants(Permission.Comment))
        {
            return TypedResults.Forbid();
        }

        if (request.KeyPrefix is { } wanted)
        {
            var prefix = wanted.Trim().ToUpperInvariant();
            if (!KanbanBoard.IsValidPrefix(prefix))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["keyPrefix"] = ["A key prefix is 2 to 10 capital letters or digits, starting with a letter."],
                });
            }

            if (prefix != row.KeyPrefix && await db.KanbanBoards.AnyAsync(k => k.OrganizationId == row.OrganizationId && k.KeyPrefix == prefix, ct))
            {
                return TypedResults.Conflict(new { title = $"Another kanban in this organisation already uses {prefix}." });
            }

            row.KeyPrefix = prefix;
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Ok(await DescribeSettingsAsync(db, kanbanId, currentUser.Id!.Value, ct));
    }

    internal static async Task<IResult> PeopleAsync(Guid kanbanId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (await CheckAsync(kanbanId, Permission.View, access, db, ct) is { } denied)
        {
            return denied;
        }

        var kanban = await db.Docs.AsNoTracking().Where(d => d.Id == kanbanId).Select(d => new { d.OrganizationId, d.ProjectId }).SingleAsync(ct);
        var orgIds = await db.DocOrgShares.AsNoTracking().Where(s => s.DocId == kanbanId).Select(s => s.OrganizationId).ToListAsync(ct);
        var members = db.OrganizationMembers.AsNoTracking().Where(m => !m.User!.IsDisabled
            && (orgIds.Contains(m.OrganizationId) || (m.OrganizationId == kanban.OrganizationId && kanban.ProjectId == null)));
        if (kanban.ProjectId is { } projectId)
        {
            // In a product's space: only the people who can see that product (its grants, directly or through a team, and Admins).
            var grants = db.AccessGrants.Where(g => g.ResourceType == AccessResourceType.Project && g.ResourceId == projectId);
            var users = grants.Where(g => g.PrincipalType == AccessPrincipalType.User).Select(g => g.PrincipalId);
            var teams = grants.Where(g => g.PrincipalType == AccessPrincipalType.Team).Select(g => g.PrincipalId);
            members = members.Concat(db.OrganizationMembers.AsNoTracking().Where(m => m.OrganizationId == kanban.OrganizationId && !m.User!.IsDisabled
                && (m.Role >= Role.Admin || users.Contains(m.UserId) || db.TeamMembers.Any(t => t.UserId == m.UserId && teams.Contains(t.TeamId)))));
        }

        var people = await members.Select(m => new { m.User!.Id, m.User.DisplayName, m.User.PreferredName })
            .Distinct().Take(1000).ToListAsync(ct);
        return TypedResults.Ok(people.OrderBy(p => p.PreferredName ?? p.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(p => new PersonResponse(p.Id, p.PreferredName ?? p.DisplayName, p.DisplayName)).ToList());
    }
}

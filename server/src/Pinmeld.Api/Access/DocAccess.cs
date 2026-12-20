using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Access;

/// <summary>
/// Someone's access to one doc.
/// </summary>
/// <param name="HomeRole">Their role in the doc's own space (its organisation's General space, or its product), or null if they can't see that space.</param>
/// <param name="SharedRole">Their role through organisations the doc is shared with (see <see cref="Domain.Docs.DocOrgShare"/>), or null.</param>
/// <param name="OrganizationId">The doc's own organisation.</param>
/// <param name="IsLocked">Whether the doc is locked (<see cref="Doc.IsLocked"/>). Both roles above already allow for it.</param>
/// <param name="CanLock">Whether they can lock and unlock it, and still edit it while it's locked: Managers and above in its own space.</param>
public sealed record DocRole(Role? HomeRole, Role? SharedRole, Guid OrganizationId, bool IsLocked = false, bool CanLock = false)
{
    /// <summary>
    /// Their access to a doc from their roles before any lock: on a locked doc, anyone who can't lock it is a Viewer
    /// in both its own space and through shares, so every check made with these roles treats it as read-only.
    /// </summary>
    public static DocRole Of(Role? homeRole, Role? sharedRole, Guid organizationId, bool isLocked)
    {
        var canLock = homeRole is { } home && home.Grants(Permission.ManageAccess);
        return isLocked && !canLock
            ? new DocRole(homeRole is null ? null : Role.Viewer, sharedRole is null ? null : Role.Viewer, organizationId, true, false)
            : new DocRole(homeRole, sharedRole, organizationId, isLocked, canLock);
    }

    /// <summary>What they can do with the doc's text: the higher of the two.</summary>
    public Role Role => (HomeRole, SharedRole) switch
    {
        ({ } home, { } shared) => home > shared ? home : shared,
        ({ } home, null) => home,
        (null, { } shared) => shared,
        _ => throw new InvalidOperationException("No access."),
    };

    /// <summary>Whether they reach it through its own space, which is what renaming, moving, deleting and sharing it needs.</summary>
    public bool IsHome => HomeRole is not null;
}

/// <summary>
/// The spaces one person can see in one organisation, and their role in each: General (every member, with their
/// organisation role) and each product they have access to (with their role on it). Admins and Owners see every space.
/// Docs in a feature they can't see (<see cref="FeatureAccess"/>) are left out too.
/// </summary>
public sealed class DocScope(Guid organizationId, Role? generalRole, IReadOnlyDictionary<Guid, Role> projectRoles, IReadOnlySet<Guid>? hiddenFeatures = null)
{
    public static DocScope None(Guid organizationId) => new(organizationId, null, new Dictionary<Guid, Role>());

    /// <summary>Features in their products whose docs they can't see.</summary>
    public IReadOnlySet<Guid> HiddenFeatures { get; } = hiddenFeatures ?? new HashSet<Guid>();

    public Guid OrganizationId { get; } = organizationId;

    /// <summary>Their role in General: their organisation role; null if they aren't a member.</summary>
    public Role? GeneralRole { get; } = generalRole;

    /// <summary>The products whose docs they can see, with their role on each.</summary>
    public IReadOnlyDictionary<Guid, Role> ProjectRoles { get; } = projectRoles;

    /// <summary>Their role in a space (null for General), or null if they can't see it.</summary>
    public Role? RoleIn(Guid? projectId) =>
        projectId is { } id ? ProjectRoles.TryGetValue(id, out var role) ? role : null : GeneralRole;

    public bool CanSee(Guid? projectId) => RoleIn(projectId) is not null;

    /// <summary>Whether they can see a doc in this space and feature.</summary>
    public bool CanSee(Guid? projectId, Guid? featureId) => CanSee(projectId) && (featureId is not { } f || !HiddenFeatures.Contains(f));

    /// <summary>The organisation's docs among <paramref name="docs"/> that they can see in its own spaces (not counting shares).</summary>
    public IQueryable<Doc> Filter(IQueryable<Doc> docs)
    {
        var orgId = OrganizationId;
        var general = GeneralRole is not null;
        var projects = ProjectRoles.Keys.ToList();
        var hidden = HiddenFeatures.ToList();
        return docs.Where(d => d.OrganizationId == orgId && (d.ProjectId == null ? general : projects.Contains(d.ProjectId.Value))
            && (d.FeatureId == null || !hidden.Contains(d.FeatureId.Value)));
    }
}

/// <summary>
/// The rule for who can open a doc: people who can see its space (see <see cref="DocScope"/>), with their role there;
/// and members of each organisation it's shared with, as Viewer, or as Commenter (edits the text) when the share allows
/// editing and they're Commenter or above in that organisation. Instance administrators are Owners of every organisation.
/// </summary>
internal static class DocAccess
{
    /// <summary>The spaces <paramref name="userId"/> can see in an organisation. See <see cref="DocScope"/>.</summary>
    public static async Task<DocScope> ScopeAsync(PinmeldDbContext db, Guid userId, Guid orgId, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.IsDisabled, u.IsSystemAdmin }).SingleOrDefaultAsync(ct);
        if (user is null || user.IsDisabled)
        {
            return DocScope.None(orgId);
        }

        // Administrators are Owners of every organisation but other people's vaults.
        var orgRole = user.IsSystemAdmin && await db.Organizations.AdminCanOpen(userId).AnyAsync(o => o.Id == orgId, ct)
            ? Role.Owner
            : await db.OrganizationMembers.Where(m => m.OrganizationId == orgId && m.UserId == userId).Select(m => (Role?)m.Role).SingleOrDefaultAsync(ct);
        if (orgRole is null)
        {
            return DocScope.None(orgId);
        }

        var teamIds = await AccessService.TeamIdsAsync(db, userId, [orgId], ct);
        var grants = (await AccessService.GrantsAsync(db, userId, teamIds, [orgId], ct))
            .Where(g => g.ResourceType == AccessResourceType.Project)
            .ToLookup(g => g.ResourceId, g => g.Role);
        return FromGrants(orgId, orgRole.Value, await db.Projects.AsNoTracking().Where(p => p.OrganizationId == orgId).Select(p => p.Id).ToListAsync(ct), grants,
            user.IsSystemAdmin ? null : await FeatureAccess.HiddenAsync(db, userId, [orgId], ct));
    }

    /// <summary>A <see cref="DocScope"/> from what's already loaded: the organisation role, its products and the product grants.</summary>
    public static DocScope FromGrants(Guid orgId, Role orgRole, IEnumerable<Guid> projectIds, ILookup<Guid, Role> projectGrants, IReadOnlySet<Guid>? hiddenFeatures = null)
    {
        var roles = new Dictionary<Guid, Role>();
        foreach (var id in projectIds)
        {
            if (AccessPolicy.Resolve(orgRole, [new AccessLevel(projectGrants[id].ToList())]) is { } role && role.Grants(Permission.View))
            {
                roles[id] = role;
            }
        }

        return new DocScope(orgId, orgRole, roles, hiddenFeatures);
    }

    /// <summary>The user's access to a doc, or null if they can't open it (or it doesn't exist).</summary>
    /// <param name="includeDeleted">Also for a deleted doc (history, and docs open when they were deleted).</param>
    public static async Task<DocRole?> RoleAsync(PinmeldDbContext db, Guid userId, Guid docId, bool includeDeleted, CancellationToken ct) =>
        (await RolesAsync(db, userId, [docId], includeDeleted, ct)).GetValueOrDefault(docId);

    /// <summary>The user's access to each of <paramref name="docIds"/>. Those they can't open, or that don't exist, are left out.</summary>
    /// <param name="includeDeleted">Also for deleted docs (history, and docs open when they were deleted).</param>
    public static async Task<Dictionary<Guid, DocRole>> RolesAsync(
        PinmeldDbContext db, Guid userId, IReadOnlyCollection<Guid> docIds, bool includeDeleted, CancellationToken ct)
    {
        var roles = new Dictionary<Guid, DocRole>();
        var docs = docIds.Count == 0 ? [] : await db.Docs.AsNoTracking().Where(d => docIds.Contains(d.Id) && (includeDeleted || d.DeletedAt == null))
            .Select(d => new { d.Id, d.OrganizationId, d.ProjectId, d.FeatureId, d.IsLocked }).ToListAsync(ct);
        if (docs.Count == 0)
        {
            return roles;
        }

        var shared = await SharedRolesAsync(db, userId, [.. docs.Select(d => d.Id)], ct);
        foreach (var org in docs.GroupBy(d => d.OrganizationId))
        {
            var scope = await ScopeAsync(db, userId, org.Key, ct);
            foreach (var doc in org)
            {
                var home = scope.CanSee(doc.ProjectId, doc.FeatureId) ? scope.RoleIn(doc.ProjectId) : null;
                Role? sharedRole = shared.TryGetValue(doc.Id, out var role) ? role : null;
                if (home is not null || sharedRole is not null)
                {
                    roles[doc.Id] = DocRole.Of(home, sharedRole, doc.OrganizationId, doc.IsLocked);
                }
            }
        }

        return roles;
    }

    /// <summary>The user's role on each doc that's shared with organisations they're in.</summary>
    private static async Task<Dictionary<Guid, Role>> SharedRolesAsync(PinmeldDbContext db, Guid userId, IReadOnlyCollection<Guid> docIds, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(u => u.Id == userId && u.IsDisabled, ct))
        {
            return [];
        }

        var shared = await (
                from s in db.DocOrgShares
                where docIds.Contains(s.DocId)
                join m in db.OrganizationMembers on s.OrganizationId equals m.OrganizationId
                where m.UserId == userId
                select new { s.DocId, s.CanEdit, m.Role })
            .ToListAsync(ct);
        return shared.GroupBy(s => s.DocId).ToDictionary(g => g.Key, g => g.Max(s => SharedRole(s.CanEdit, s.Role)));
    }

    /// <summary>A member's role on a doc shared with their organisation.</summary>
    public static Role SharedRole(bool canEdit, Role organizationRole) =>
        canEdit && organizationRole.Grants(Permission.Comment) ? Role.Commenter : Role.Viewer;

    /// <summary>The docs, among <paramref name="docIds"/>, that the user can open: in spaces they can see, or shared with them.</summary>
    public static async Task<HashSet<Guid>> VisibleAsync(PinmeldDbContext db, Guid userId, IReadOnlyCollection<Guid> docIds, CancellationToken ct)
    {
        if (docIds.Count == 0 || await db.Users.AnyAsync(u => u.Id == userId && u.IsDisabled, ct))
        {
            return [];
        }

        var docs = await db.Docs.AsNoTracking().Where(d => docIds.Contains(d.Id)).Select(d => new { d.Id, d.OrganizationId, d.ProjectId, d.FeatureId }).ToListAsync(ct);
        var visible = new HashSet<Guid>();
        foreach (var org in docs.GroupBy(d => d.OrganizationId))
        {
            var scope = await ScopeAsync(db, userId, org.Key, ct);
            visible.UnionWith(org.Where(d => scope.CanSee(d.ProjectId, d.FeatureId)).Select(d => d.Id));
        }

        var rest = docs.Select(d => d.Id).Where(id => !visible.Contains(id)).ToList();
        if (rest.Count > 0)
        {
            var orgIds = db.OrganizationMembers.Where(m => m.UserId == userId).Select(m => m.OrganizationId);
            visible.UnionWith(await db.DocOrgShares.Where(s => rest.Contains(s.DocId) && orgIds.Contains(s.OrganizationId)).Select(s => s.DocId).ToListAsync(ct));
        }

        return visible;
    }
}

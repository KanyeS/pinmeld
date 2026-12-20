using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Projects;
using Pinmeld.Domain.Users;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Access;

/// <summary>The outcome of an access check. When <see cref="Denied"/> is set, return it from the endpoint as-is.</summary>
public sealed record AccessResult(Role Role, Guid OrganizationId, IResult? Denied)
{
    public bool IsAllowed => Denied is null;

    public static AccessResult NotFound() => new(default, default, TypedResults.NotFound());

    public static AccessResult Forbidden(Role role, Guid organizationId) =>
        new(role, organizationId, TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Your role doesn't allow this."));
}

/// <summary>The outcome of a doc access check. When <see cref="Denied"/> is set, return it from the endpoint as-is.</summary>
/// <param name="Access">The caller's access to the doc; set whenever they can see it, even if <see cref="Denied"/> is too.</param>
public sealed record DocAccessResult(DocRole? Access, IResult? Denied)
{
    public bool IsAllowed => Denied is null;

    /// <summary>The caller's role on the doc's text. Only when <see cref="IsAllowed"/>.</summary>
    public Role Role => Access!.Role;
}

/// <summary>What one person can reach in one organisation: their organisation role, their teams and every grant to them or their teams.</summary>
public sealed class CallerAccess(Role? organizationRole, IReadOnlySet<Guid> teamIds, IReadOnlyList<AccessGrant> grants)
{
    public Role? OrganizationRole { get; } = organizationRole;

    public IReadOnlySet<Guid> TeamIds { get; } = teamIds;

    public IReadOnlyList<AccessGrant> Grants { get; } = grants;

    /// <summary>The roles granted to the caller (directly or through a team) on one item.</summary>
    public IReadOnlyCollection<Role> RolesOn(AccessResourceType type, Guid id) =>
        Grants.Where(g => g.ResourceType == type && g.ResourceId == id).Select(g => g.Role).ToList();

    public Role? ProjectRole(Guid projectId) =>
        AccessPolicy.Resolve(OrganizationRole, [new AccessLevel(RolesOn(AccessResourceType.Project, projectId))]);
}

/// <summary>
/// Resolves the caller's role in an organisation or an item in it, and checks it against a <see cref="Permission"/>.
/// <list type="bullet">
/// <item>Non-members, and members with no access to an item, get 404, so resources they can't use can't be discovered.</item>
/// <item>Members whose role is too low get 403.</item>
/// <item>Instance administrators act as Owner everywhere.</item>
/// </list>
/// The rule itself is <see cref="AccessPolicy"/>.
/// </summary>
public sealed class AccessService(PinmeldDbContext db, CurrentUser currentUser)
{
    private readonly Dictionary<Guid, CallerAccess> _callers = [];
    private readonly Dictionary<Guid, DocScope> _scopes = [];
    private readonly Dictionary<Guid, HashSet<Guid>> _hiddenFeatures = [];

    public async Task<Role?> GetOrganizationRoleAsync(OrganizationId organization, CancellationToken cancellationToken)
    {
        var organizationId = organization.Value;
        var user = await currentUser.GetAsync(cancellationToken);
        if (user is null || user.IsDisabled)
        {
            return null;
        }

        if (user.IsSystemAdmin)
        {
            return await db.Organizations.AdminCanOpen(user.Id).AnyAsync(o => o.Id == organizationId, cancellationToken) ? Role.Owner : null;
        }

        return await db.OrganizationMembers
            .Where(m => m.OrganizationId == organizationId && m.UserId == user.Id)
            .Select(m => (Role?)m.Role)
            .SingleOrDefaultAsync(cancellationToken);
    }

    /// <summary>The caller's organisation role, teams and grants in <paramref name="organization"/>, loaded once per request.</summary>
    public async Task<CallerAccess> GetCallerAsync(OrganizationId organization, CancellationToken cancellationToken)
    {
        var organizationId = organization.Value;
        if (_callers.TryGetValue(organizationId, out var cached))
        {
            return cached;
        }

        var orgRole = await GetOrganizationRoleAsync(organization, cancellationToken);
        CallerAccess caller;
        if (orgRole is null || currentUser.Id is not { } userId)
        {
            caller = new CallerAccess(null, new HashSet<Guid>(), []);
        }
        else
        {
            var teamIds = await TeamIdsAsync(db, userId, [organizationId], cancellationToken);
            caller = new CallerAccess(orgRole, teamIds, await GrantsAsync(db, userId, teamIds, [organizationId], cancellationToken));
        }

        _callers[organizationId] = caller;
        return caller;
    }

    public async Task<AccessResult> CheckOrganizationAsync(OrganizationId organization, Permission permission, CancellationToken cancellationToken)
    {
        var organizationId = organization.Value;
        var role = await GetOrganizationRoleAsync(organization, cancellationToken);
        if (role is null)
        {
            return AccessResult.NotFound();
        }

        return role.Value.Grants(permission)
            ? new AccessResult(role.Value, organizationId, null)
            : AccessResult.Forbidden(role.Value, organizationId);
    }

    public async Task<AccessResult> CheckProjectAsync(ProductId product, Permission permission, CancellationToken cancellationToken)
    {
        var projectId = product.Value;
        var organizationId = await db.Projects.Where(p => p.Id == projectId).Select(p => (Guid?)p.OrganizationId).SingleOrDefaultAsync(cancellationToken);
        if (organizationId is null)
        {
            return AccessResult.NotFound();
        }

        var caller = await GetCallerAsync(organizationId.Value.AsOrganization(), cancellationToken);
        if (caller.ProjectRole(projectId) is not { } role)
        {
            return AccessResult.NotFound();
        }

        return role.Grants(permission)
            ? new AccessResult(role, organizationId.Value, null)
            : AccessResult.Forbidden(role, organizationId.Value);
    }

    /// <summary>
    /// The caller's access to a doc, through its organisation or an organisation it's shared with (see <see cref="DocAccess"/>),
    /// checked against <paramref name="permission"/>. Use <see cref="CheckDocHomeAsync"/> for what only its own organisation does.
    /// </summary>
    public async Task<DocAccessResult> CheckDocAsync(DocId id, Permission permission, CancellationToken cancellationToken, bool includeDeleted = false)
    {
        var doc = currentUser.Id is { } userId ? await DocAccess.RoleAsync(db, userId, id.Value, includeDeleted, cancellationToken) : null;
        if (doc is null)
        {
            return new DocAccessResult(null, TypedResults.NotFound());
        }

        return doc.Role.Grants(permission) ? new DocAccessResult(doc, null) : new DocAccessResult(doc, AccessResult.Forbidden(doc.Role, doc.OrganizationId).Denied);
    }

    /// <summary>
    /// For renaming, moving, deleting, restoring and sharing a doc: needs <paramref name="permission"/> in the doc's own
    /// organisation. People who only have it through a share get 403, and say why.
    /// </summary>
    public async Task<DocAccessResult> CheckDocHomeAsync(DocId id, Permission permission, CancellationToken cancellationToken, bool includeDeleted = false)
    {
        var check = await CheckDocAsync(id, Permission.View, cancellationToken, includeDeleted);
        if (!check.IsAllowed)
        {
            return check;
        }

        if (check.Access!.HomeRole is not { } home)
        {
            return new DocAccessResult(check.Access, TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden,
                title: "This doc is shared with your organisation. Only people in its own organisation can rename, move, delete or share it."));
        }

        return home.Grants(permission) ? check : new DocAccessResult(check.Access, AccessResult.Forbidden(home, check.Access.OrganizationId).Denied);
    }

    /// <summary>The doc spaces the caller can see in an organisation (General and products), loaded once per request.</summary>
    public async Task<DocScope> GetDocScopeAsync(OrganizationId organization, CancellationToken cancellationToken)
    {
        var organizationId = organization.Value;
        if (_scopes.TryGetValue(organizationId, out var cached))
        {
            return cached;
        }

        var caller = await GetCallerAsync(organization, cancellationToken);
        var scope = caller.OrganizationRole is not { } orgRole
            ? DocScope.None(organizationId)
            : DocAccess.FromGrants(
                organizationId, orgRole,
                await db.Projects.Where(p => p.OrganizationId == organizationId).Select(p => p.Id).ToListAsync(cancellationToken),
                caller.Grants.Where(g => g.ResourceType == AccessResourceType.Project).ToLookup(g => g.ResourceId, g => g.Role),
                await GetHiddenFeaturesAsync(organization, cancellationToken));
        _scopes[organizationId] = scope;
        return scope;
    }

    /// <summary>The features in an organisation whose comments and docs the caller can't see (<see cref="FeatureAccess"/>), loaded once per request.</summary>
    public async Task<HashSet<Guid>> GetHiddenFeaturesAsync(OrganizationId organization, CancellationToken cancellationToken)
    {
        var organizationId = organization.Value;
        if (_hiddenFeatures.TryGetValue(organizationId, out var cached))
        {
            return cached;
        }

        var hidden = currentUser.Id is { } userId ? await FeatureAccess.HiddenAsync(db, userId, [organizationId], cancellationToken) : [];
        _hiddenFeatures[organizationId] = hidden;
        return hidden;
    }

    /// <summary>
    /// The caller's access to a feature: their role in its product, checked against <paramref name="permission"/>. A
    /// feature they can't see is 404; its product's Managers manage it (restricted or not) with Manage access there.
    /// </summary>
    public async Task<AccessResult> CheckFeatureAsync(FeatureId feature, Permission permission, CancellationToken cancellationToken)
    {
        var featureId = feature.Value;
        var projectId = await db.ProductFeatures.Where(f => f.Id == featureId).Select(f => (Guid?)f.ProjectId).SingleOrDefaultAsync(cancellationToken);
        if (projectId is null)
        {
            return AccessResult.NotFound();
        }

        var check = await CheckProjectAsync(projectId.Value.AsProduct(), permission, cancellationToken);
        var manages = check.IsAllowed && check.Role.Grants(Permission.ManageAccess);
        return !manages && check.OrganizationId != default && (await GetHiddenFeaturesAsync(check.OrganizationId.AsOrganization(), cancellationToken)).Contains(featureId)
            ? AccessResult.NotFound()
            : check;
    }

    /// <summary>
    /// The caller's access to a comment: their role in its product, checked against <paramref name="permission"/>; and a
    /// comment in a feature they can't see is 404, like one in a product they can't.
    /// </summary>
    public async Task<AccessResult> CheckCommentAsync(ProductId product, FeatureId? feature, Permission permission, CancellationToken cancellationToken)
    {
        var check = await CheckProjectAsync(product, permission, cancellationToken);
        if (feature is { Value: var f } && check.OrganizationId != default
            && (await GetHiddenFeaturesAsync(check.OrganizationId.AsOrganization(), cancellationToken)).Contains(f))
        {
            return AccessResult.NotFound();
        }

        return check;
    }

    /// <summary>
    /// The caller's role in one doc space of an organisation: General (<paramref name="product"/> null) or a product,
    /// checked against <paramref name="permission"/>. A product that isn't in the organisation, or that they can't see, is 404.
    /// </summary>
    public async Task<AccessResult> CheckSpaceAsync(OrganizationId organization, ProductId? product, Permission permission, CancellationToken cancellationToken)
    {
        var scope = await GetDocScopeAsync(organization, cancellationToken);
        if (scope.RoleIn(product?.Value) is not { } role)
        {
            return AccessResult.NotFound();
        }

        return role.Grants(permission) ? new AccessResult(role, organization.Value, null) : AccessResult.Forbidden(role, organization.Value);
    }

    /// <summary>The caller's role in every product of an organisation they can see. Products they can't see are left out.</summary>
    public async Task<Dictionary<Guid, Role>> GetProjectRolesAsync(OrganizationId organization, CancellationToken cancellationToken)
    {
        var organizationId = organization.Value;
        var caller = await GetCallerAsync(organization, cancellationToken);
        if (caller.OrganizationRole is null)
        {
            return [];
        }

        var projectIds = await db.Projects.Where(p => p.OrganizationId == organizationId).Select(p => p.Id).ToListAsync(cancellationToken);
        return projectIds
            .Select(id => (Id: id, Role: caller.ProjectRole(id)))
            .Where(x => x.Role is not null)
            .ToDictionary(x => x.Id, x => x.Role!.Value);
    }

    /// <summary>The items in an organisation the caller has asked for access to and is still waiting on.</summary>
    public async Task<HashSet<Guid>> GetPendingRequestsAsync(OrganizationId organization, CancellationToken cancellationToken)
    {
        var organizationId = organization.Value;
        var userId = currentUser.Id;
        return userId is null ? [] : (await db.AccessRequests
            .Where(r => r.OrganizationId == organizationId && r.UserId == userId && r.Status == AccessRequestStatus.Pending)
            .Select(r => r.ResourceId)
            .ToListAsync(cancellationToken)).ToHashSet();
    }

    /// <summary>Every non-archived project the caller can view, with their effective role. Null if the caller is signed out or disabled.</summary>
    internal static async Task<List<(Project Project, Role Role, string OrganizationName)>?> VisibleProjectsAsync(CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var user = await currentUser.GetAsync(ct);
        return user is null || user.IsDisabled ? null : await VisibleProjectsAsync(user, db, ct);
    }

    /// <summary>The features, in the organisations of <paramref name="visible"/>, whose comments the caller can't see.</summary>
    internal static Task<HashSet<Guid>> HiddenFeaturesAsync(
        CurrentUser currentUser, PinmeldDbContext db, IEnumerable<(Project Project, Role Role, string OrganizationName)> visible, CancellationToken ct) =>
        FeatureAccess.HiddenAsync(db, currentUser.Id!.Value, [.. visible.Select(v => v.Project.OrganizationId).Distinct()], ct);

    /// <summary>Every non-archived product <paramref name="user"/> can view, in every organisation, with their role.</summary>
    internal static async Task<List<(Project Project, Role Role, string OrganizationName)>> VisibleProjectsAsync(User user, PinmeldDbContext db, CancellationToken ct)
    {
        var orgRoles = user.IsSystemAdmin
            ? await db.Organizations.AdminCanOpen(user.Id).ToDictionaryAsync(o => o.Id, _ => Role.Owner, ct)
            : await db.OrganizationMembers.Where(m => m.UserId == user.Id).ToDictionaryAsync(m => m.OrganizationId, m => m.Role, ct);
        var orgIds = orgRoles.Keys.ToList();
        var orgNames = await db.Organizations.Where(o => orgIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        var teamIds = await TeamIdsAsync(db, user.Id, orgIds, ct);
        var grants = (await GrantsAsync(db, user.Id, teamIds, orgIds, ct))
            .Where(g => g.ResourceType == AccessResourceType.Project)
            .ToLookup(g => g.ResourceId, g => g.Role);
        var projects = await db.Projects.AsNoTracking()
            .Where(p => !p.IsArchived && orgIds.Contains(p.OrganizationId))
            .ToListAsync(ct);

        return projects
            .Select(p => (Project: p, Role: AccessPolicy.Resolve(orgRoles[p.OrganizationId], [new AccessLevel(grants[p.Id].ToList())]), OrganizationName: orgNames.GetValueOrDefault(p.OrganizationId, "")))
            .Where(x => x.Role is { } r && r.Grants(Permission.View))
            .Select(x => (x.Project, x.Role!.Value, x.OrganizationName))
            .OrderBy(x => x.OrganizationName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Project.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    internal static async Task<HashSet<Guid>> TeamIdsAsync(PinmeldDbContext db, Guid userId, IReadOnlyCollection<Guid> organizationIds, CancellationToken ct) =>
        (await db.TeamMembers
            .Where(m => m.UserId == userId && db.Teams.Any(t => t.Id == m.TeamId && organizationIds.Contains(t.OrganizationId)))
            .Select(m => m.TeamId)
            .ToListAsync(ct)).ToHashSet();

    internal static async Task<List<AccessGrant>> GrantsAsync(PinmeldDbContext db, Guid userId, IReadOnlySet<Guid> teamIds, IReadOnlyCollection<Guid> organizationIds, CancellationToken ct)
    {
        var teams = teamIds.ToList();
        return await db.AccessGrants.AsNoTracking()
            .Where(g => organizationIds.Contains(g.OrganizationId)
                && ((g.PrincipalType == AccessPrincipalType.User && g.PrincipalId == userId)
                    || (g.PrincipalType == AccessPrincipalType.Team && teams.Contains(g.PrincipalId))))
            .ToListAsync(ct);
    }
}

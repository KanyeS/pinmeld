using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Access;

/// <summary>
/// Which features someone can't see, in products they can. Features only ever narrow access: to see a feature's comments
/// and docs you need to see its product, and then
/// <list type="bullet">
/// <item>a restricted feature needs a grant on the feature itself (to you or one of your teams): the product's grants don't reach it;</item>
/// <item>a feature with an audience (teams) shows only to those teams, for Viewers and Commenters; Editors and above always see it.</item>
/// </list>
/// Organisation Admins and Owners, and instance administrators, see every feature. The rule is <see cref="AccessPolicy"/>.
/// </summary>
internal static class FeatureAccess
{
    /// <summary>The features, in <paramref name="orgIds"/>, whose comments and docs <paramref name="userId"/> can't see.</summary>
    public static async Task<HashSet<Guid>> HiddenAsync(PinmeldDbContext db, Guid userId, IReadOnlyCollection<Guid> orgIds, CancellationToken ct)
    {
        if (orgIds.Count == 0 || await db.Users.AnyAsync(u => u.Id == userId && u.IsSystemAdmin && !u.IsDisabled, ct))
        {
            return [];
        }

        // Only restricted features and ones with an audience can hide anything.
        var audienced = db.Audiences.Where(a => a.ResourceType == AccessResourceType.Feature).Select(a => a.ResourceId);
        var features = await db.ProductFeatures.AsNoTracking()
            .Where(f => orgIds.Contains(f.OrganizationId) && (f.IsRestricted || audienced.Contains(f.Id)))
            .Select(f => new { f.Id, f.ProjectId, f.OrganizationId, f.IsRestricted })
            .ToListAsync(ct);
        if (features.Count == 0)
        {
            return [];
        }

        var orgRoles = await db.OrganizationMembers.AsNoTracking().Where(m => m.UserId == userId && orgIds.Contains(m.OrganizationId))
            .ToDictionaryAsync(m => m.OrganizationId, m => m.Role, ct);
        var teamIds = await AccessService.TeamIdsAsync(db, userId, orgIds, ct);
        var grants = await AccessService.GrantsAsync(db, userId, teamIds, orgIds, ct);
        var ids = features.Select(f => f.Id).ToList();
        var audiences = (await db.Audiences.AsNoTracking().Where(a => a.ResourceType == AccessResourceType.Feature && ids.Contains(a.ResourceId))
            .Select(a => new { a.ResourceId, a.TeamId }).ToListAsync(ct)).ToLookup(a => a.ResourceId, a => a.TeamId);

        var hidden = new HashSet<Guid>();
        foreach (var f in features)
        {
            var orgRole = orgRoles.TryGetValue(f.OrganizationId, out var r) ? r : (Role?)null;
            var role = AccessPolicy.Resolve(orgRole, [
                new AccessLevel(RolesOn(grants, AccessResourceType.Project, f.ProjectId)),
                new AccessLevel(RolesOn(grants, AccessResourceType.Feature, f.Id), f.IsRestricted),
            ]);
            if (!AccessPolicy.CanSee(role, [.. audiences[f.Id]], teamIds))
            {
                hidden.Add(f.Id);
            }
        }

        return hidden;
    }

    private static List<Role> RolesOn(List<AccessGrant> grants, AccessResourceType type, Guid id) =>
        [.. grants.Where(g => g.ResourceType == type && g.ResourceId == id).Select(g => g.Role)];
}

internal static class FeatureAccessQueries
{
    /// <summary>
    /// An organisation's comments, found through its products: comments have an index by product. One by organisation made
    /// SQLite choose worse for other queries (it read a whole organisation to get a few comments by id).
    /// </summary>
    public static IQueryable<Domain.Annotations.Annotation> InOrganization(this IQueryable<Domain.Annotations.Annotation> comments, PinmeldDbContext db, Guid organizationId)
    {
        var products = db.Projects.Where(p => p.OrganizationId == organizationId).Select(p => p.Id);
        return comments.Where(a => products.Contains(a.ProjectId) && a.OrganizationId == organizationId);
    }

    /// <summary>The comments not in any of <paramref name="hidden"/> (features the caller can't see; see <see cref="FeatureAccess"/>).</summary>
    public static IQueryable<Domain.Annotations.Annotation> WithoutHidden(this IQueryable<Domain.Annotations.Annotation> comments, IReadOnlySet<Guid> hidden)
    {
        if (hidden.Count == 0)
        {
            return comments;
        }

        var ids = hidden.ToList();
        return comments.Where(a => a.FeatureId == null || !ids.Contains(a.FeatureId.Value));
    }
}

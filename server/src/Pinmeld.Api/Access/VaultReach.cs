using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Access;

/// <summary>An organisation a vault reaches into: one its owner is a member of, with the spaces they can see there.</summary>
internal sealed record ReachedOrganization(Guid Id, string Name, DocScope Scope);

/// <summary>
/// What a vault's docs can link to, search and show beyond the vault: everything its owner can see in the other organisations
/// they're a member of, through each one's own rule (<see cref="DocAccess.ScopeAsync"/>), so a vault never reveals more than
/// opening the organisation would. Only the owner ever reads a vault, so their access is the reader's access.
/// </summary>
internal static class VaultReach
{
    /// <summary>
    /// The organisations a vault reaches, by name; empty when <paramref name="organizationId"/> isn't a vault. Instance
    /// administrators reach only those they're a member of, not every organisation they could open.
    /// </summary>
    public static async Task<List<ReachedOrganization>> OrganizationsAsync(PinmeldDbContext db, Guid organizationId, CancellationToken ct)
    {
        var ownerId = await db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.PersonalUserId).SingleOrDefaultAsync(ct);
        if (ownerId is not { } userId)
        {
            return [];
        }

        var orgs = await db.OrganizationMembers.AsNoTracking()
            .Where(m => m.UserId == userId && m.OrganizationId != organizationId)
            .Join(db.Organizations.Where(o => o.PersonalUserId == null), m => m.OrganizationId, o => o.Id, (m, o) => new { o.Id, o.Name })
            .ToListAsync(ct);
        var reached = new List<ReachedOrganization>();
        foreach (var org in orgs.OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Id))
        {
            var scope = await DocAccess.ScopeAsync(db, userId, org.Id, ct);
            if (scope.GeneralRole is not null)
            {
                reached.Add(new ReachedOrganization(org.Id, org.Name, scope));
            }
        }

        return reached;
    }

    /// <summary>The docs (not deleted) the owner can see in the organisations a vault reaches, as <paramref name="select"/> shapes them.</summary>
    public static async Task<List<(ReachedOrganization Organization, T Doc)>> DocsAsync<T>(
        PinmeldDbContext db, IReadOnlyList<ReachedOrganization> orgs, Func<IQueryable<Doc>, IQueryable<T>> select, CancellationToken ct)
    {
        var found = new List<(ReachedOrganization, T)>();
        foreach (var org in orgs)
        {
            var docs = await select(org.Scope.Filter(db.Docs.AsNoTracking()).Where(d => d.DeletedAt == null)).ToListAsync(ct);
            found.AddRange(docs.Select(d => (org, d)));
        }

        return found;
    }

    /// <summary>The vaults that reach <paramref name="organizationId"/>: those of its members.</summary>
    public static Task<List<Guid>> VaultsReachingAsync(PinmeldDbContext db, Guid organizationId, CancellationToken ct) =>
        db.Organizations.AsNoTracking()
            .Where(o => o.PersonalUserId != null && db.OrganizationMembers.Any(m => m.OrganizationId == organizationId && m.UserId == o.PersonalUserId))
            .Select(o => o.Id)
            .ToListAsync(ct);
}

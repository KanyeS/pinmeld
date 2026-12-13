using Pinmeld.Domain.Organizations;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Access;

/// <summary>
/// Personal vaults (<see cref="Organization.PersonalUserId"/>): organisations with one member, their owner. The rules that
/// keep them private live here, so every place that would otherwise reach into any organisation checks one thing.
/// </summary>
internal static class Vaults
{
    public const string DefaultName = "My vault";

    /// <summary>
    /// The organisations an instance administrator acts as Owner of: every ordinary one, and their own vault only.
    /// Other people's vaults are never theirs to open.
    /// </summary>
    public static IQueryable<Organization> AdminCanOpen(this IQueryable<Organization> organizations, Guid adminId) =>
        organizations.Where(o => o.PersonalUserId == null || o.PersonalUserId == adminId);

    /// <summary>Whether <paramref name="organizationId"/> is someone's vault.</summary>
    public static Task<bool> IsVaultAsync(PinmeldDbContext db, Guid organizationId, CancellationToken ct) =>
        db.Organizations.AnyAsync(o => o.Id == organizationId && o.PersonalUserId != null, ct);

    /// <summary>The id of <paramref name="userId"/>'s vault, or null if they haven't opened one.</summary>
    public static Task<Guid?> IdOfAsync(PinmeldDbContext db, Guid userId, CancellationToken ct) =>
        db.Organizations.Where(o => o.PersonalUserId == userId).Select(o => (Guid?)o.Id).SingleOrDefaultAsync(ct);

    /// <summary>The answer for anything a vault doesn't do: invitations, members, teams, access, domains, sharing.</summary>
    public static IResult OnlyForYou(string what) =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: $"Your vault is only for you, so {what}.");

    /// <summary>
    /// The answer when <paramref name="organizationId"/> is a vault, so the caller stops; null when it's an ordinary organisation.
    /// </summary>
    public static async Task<IResult?> RefuseIfVaultAsync(PinmeldDbContext db, Guid organizationId, string what, CancellationToken ct) =>
        await IsVaultAsync(db, organizationId, ct) ? OnlyForYou(what) : null;
}

using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Users;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Me;

/// <summary>
/// A person's own account: who they are, their settings and vault, and signing them out everywhere.
/// </summary>
internal static class MyAccount
{
    internal static async Task<IResult> MeAsync(CurrentUser currentUser, PinmeldDbContext db, FeatureSwitches features, Demo.DemoPolicy demo, CancellationToken ct)
    {
        var user = await currentUser.GetAsync(ct);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        var organizations = user.IsSystemAdmin
            ? await db.Organizations.AdminCanOpen(user.Id).OrderBy(o => o.Name).Select(o => new MyOrganization(o.Id, o.Name, Role.Owner, o.PersonalUserId != null)).ToListAsync(ct)
            : await db.OrganizationMembers.Where(m => m.UserId == user.Id)
                .Join(db.Organizations, m => m.OrganizationId, o => o.Id, (m, o) => new { o.Id, o.Name, m.Role, IsVault = o.PersonalUserId != null })
                .OrderBy(x => x.Name)
                .Select(x => new MyOrganization(x.Id, x.Name, x.Role, x.IsVault))
                .ToListAsync(ct);

        return TypedResults.Ok(new MeResponse(user.Id, user.Email, user.Name, user.AvatarUrl, user.IsSystemAdmin, organizations,
            FeaturesResponse.From(await features.StatesAsync(ct)) with { Demo = demo.Info(limited: !user.IsSystemAdmin) },
            user.DisplayName, user.PreferredName, user.EmailNotifications, user.WelcomedAt is not null, user.ToursSeen));
    }

    /// <summary>
    /// Opens the caller's vault, making it the first time: an organisation with them as its only member (Owner), no domains
    /// and Viewer as its default role (which nobody ever gets, as nobody else can join).
    /// </summary>
    internal static async Task<IResult> OpenVaultAsync(CurrentUser currentUser, PinmeldDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var user = await currentUser.GetAsync(ct);
        if (user is null || user.IsDisabled)
        {
            return Results.Unauthorized();
        }

        var existing = await db.Organizations.AsNoTracking().Where(o => o.PersonalUserId == user.Id).Select(o => new MyOrganization(o.Id, o.Name, Role.Owner, true)).SingleOrDefaultAsync(ct);
        if (existing is not null)
        {
            return TypedResults.Ok(existing);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var vault = new Domain.Organizations.Organization { Name = Vaults.DefaultName, PersonalUserId = user.Id, CreatedAt = now };
        vault.Members.Add(new Domain.Organizations.OrganizationMember { OrganizationId = vault.Id, UserId = user.Id, Role = Role.Owner, JoinedAt = now });
        db.Organizations.Add(vault);
        audit.Record(AuditActions.OrganizationCreated, vault.Id, "organization", vault.Id, new { vault.Name, Vault = true });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Opened twice at once: the other request made it.
            db.ChangeTracker.Clear();
            var made = await db.Organizations.AsNoTracking().Where(o => o.PersonalUserId == user.Id).Select(o => new MyOrganization(o.Id, o.Name, Role.Owner, true)).SingleOrDefaultAsync(ct);
            return made is null ? throw new InvalidOperationException("The vault couldn't be made.") : TypedResults.Ok(made);
        }

        return TypedResults.Created("/api/me/vault", new MyOrganization(vault.Id, vault.Name, Role.Owner, true));
    }

    internal static async Task<IResult> UpdateAsync(UpdateMeRequest request, CurrentUser currentUser, PinmeldDbContext db, FeatureSwitches features, Demo.DemoPolicy demo, TimeProvider clock, CancellationToken ct)
    {
        var id = currentUser.Id;
        var user = id is null ? null : await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null || user.IsDisabled)
        {
            return Results.Unauthorized();
        }

        // Only what's given changes. An empty name means "use my real name".
        if (request.PreferredName is not null)
        {
            var name = request.PreferredName.Trim();
            if (name.Length > User.MaxPreferredNameLength || name.Any(char.IsControl))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["preferredName"] = [$"Use at most {User.MaxPreferredNameLength} characters, without line breaks."],
                });
            }

            user.PreferredName = name.Length == 0 ? null : name;
        }

        user.EmailNotifications = request.EmailNotifications ?? user.EmailNotifications;
        if (request.Welcomed is { } welcomed)
        {
            user.WelcomedAt = welcomed ? user.WelcomedAt ?? clock.GetUtcNow().UtcDateTime : null;
        }

        if (request.TourSeen is { } tour)
        {
            if (!User.IsTourId(tour))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["tourSeen"] = [$"A tour's id: at most {User.MaxTourIdLength} lower-case letters, digits and dashes."],
                });
            }

            // The newest last; the oldest go first if there are ever more tours than room.
            if (!user.ToursSeen.Contains(tour))
            {
                user.ToursSeen = [.. user.ToursSeen.TakeLast(User.MaxToursSeen - 1), tour];
            }
        }

        if (request.ToursAgain == true)
        {
            user.ToursSeen = [];
        }
        await db.SaveChangesAsync(ct);
        return await MeAsync(currentUser, db, features, demo, ct);
    }

    internal static async Task RevokeUserAccessAsync(Guid userId, PinmeldDbContext db, IServiceProvider services, CancellationToken ct)
    {
        var user = await db.Users.SingleAsync(u => u.Id == userId, ct);
        user.RotateSecurityStamp();
        await db.SaveChangesAsync(ct);

        var tokens = services.GetRequiredService<OpenIddict.Abstractions.IOpenIddictTokenManager>();
        await foreach (var token in tokens.FindBySubjectAsync(userId.ToString(), ct))
        {
            await tokens.TryRevokeAsync(token, ct);
        }

        var authorizations = services.GetRequiredService<OpenIddict.Abstractions.IOpenIddictAuthorizationManager>();
        await foreach (var authorization in authorizations.FindBySubjectAsync(userId.ToString(), ct))
        {
            await authorizations.TryRevokeAsync(authorization, ct);
        }

        services.GetRequiredService<SessionGuard>().Invalidate(userId);
    }

    internal static async Task<IResult> RevokeAllSessionsAsync(HttpContext context, CurrentUser currentUser, PinmeldDbContext db, AuditLog audit, CancellationToken ct)
    {
        var userId = currentUser.Id!.Value;
        audit.Record(AuditActions.SessionsRevoked, null, "user", userId);
        await RevokeUserAccessAsync(userId, db, context.RequestServices, ct);
        await context.SignOutAsync(AuthSchemes.Cookie);
        return Results.NoContent();
    }
}

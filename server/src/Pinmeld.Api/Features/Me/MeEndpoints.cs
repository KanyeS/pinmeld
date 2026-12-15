using Pinmeld.Api.Access;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Users;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Auth;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Me;

internal static class MeEndpoints
{
    public static IEndpointRouteBuilder MapMeEndpoints(this IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/api/me").WithTags("Me").RequireAuthorization();

        me.MapGet("/", MeAsync).Produces<MeResponse>().WithName("GetMe").WithSummary("The signed-in user and their organisations");
        me.MapPatch("/", UpdateAsync).Produces<MeResponse>().WithSummary("Change the name you're shown as (empty: your real name, from your sign-in provider)");

        me.MapPost("/vault", OpenVaultAsync).Produces<MyOrganization>().Produces<MyOrganization>(StatusCodes.Status201Created)
            .WithSummary("Your personal vault: a space like an organisation that's only ever yours. Made the first time you ask.");

        me.MapPost("/sessions/revoke", RevokeAllSessionsAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Sign out everywhere: ends every browser session and extension token for this user");

        return app;
    }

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

    private static async Task<IResult> UpdateAsync(UpdateMeRequest request, CurrentUser currentUser, PinmeldDbContext db, FeatureSwitches features, Demo.DemoPolicy demo, TimeProvider clock, CancellationToken ct)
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

    private static async Task<IResult> RevokeAllSessionsAsync(HttpContext context, CurrentUser currentUser, PinmeldDbContext db, AuditLog audit, CancellationToken ct)
    {
        var userId = currentUser.Id!.Value;
        audit.Record(AuditActions.SessionsRevoked, null, "user", userId);
        await RevokeUserAccessAsync(userId, db, context.RequestServices, ct);
        await context.SignOutAsync(AuthSchemes.Cookie);
        return Results.NoContent();
    }
}

/// <param name="IsVault">Whether it's their personal vault (only ever theirs; see <c>POST /api/me/vault</c>).</param>
internal sealed record MyOrganization(Guid Id, string Name, Role Role, bool IsVault = false);

/// <param name="DisplayName">The name they're shown as: their chosen name, or their real name.</param>
/// <param name="Features">Which major features are on (docs, live cursors, AI assistants).</param>
/// <param name="FullName">Their real name, from their sign-in provider.</param>
/// <param name="PreferredName">The name they chose, if any.</param>
/// <param name="Welcomed">They've seen the welcome guide (or closed it), so the apps don't open it by themselves.</param>
/// <param name="ToursSeen">The page tours they've seen (or closed), such as <c>docs</c>: the apps don't open those by themselves.</param>
internal sealed record MeResponse(
    Guid Id, string Email, string DisplayName, string? AvatarUrl, bool IsSystemAdmin, IReadOnlyList<MyOrganization> Organizations, FeaturesResponse Features,
    string FullName, string? PreferredName, bool EmailNotifications, bool Welcomed, IReadOnlyList<string> ToursSeen);

/// <param name="PreferredName">The name to be shown as; empty for your real name; null (or left out) to keep it.</param>
/// <param name="EmailNotifications">Email me my notifications (when my organisation sends emails).</param>
/// <param name="Welcomed">True once I've seen the welcome guide; false to have it open again next time.</param>
/// <param name="TourSeen">A page tour I've seen, such as <c>docs</c>, to add to those the apps don't open by themselves.</param>
/// <param name="ToursAgain">True to have every page tour open by itself again, the next time I'm on its page.</param>
internal sealed record UpdateMeRequest(
    string? PreferredName = null, bool? EmailNotifications = null, bool? Welcomed = null, string? TourSeen = null, bool? ToursAgain = null);

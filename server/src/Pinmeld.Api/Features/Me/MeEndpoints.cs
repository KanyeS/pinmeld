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

internal static class MeEndpoints
{
    public static IEndpointRouteBuilder MapMeEndpoints(this IEndpointRouteBuilder app)
    {
        var me = app.MapGroup("/api/me").WithTags("Me").RequireAuthorization();

        me.MapGet("/", MyAccount.MeAsync).Produces<MeResponse>().WithName("GetMe").WithSummary("The signed-in user and their organisations");
        me.MapPatch("/", MyAccount.UpdateAsync).Produces<MeResponse>().WithSummary("Change the name you're shown as (empty: your real name, from your sign-in provider)");

        me.MapPost("/vault", MyAccount.OpenVaultAsync).Produces<MyOrganization>().Produces<MyOrganization>(StatusCodes.Status201Created)
            .WithSummary("Your personal vault: a space like an organisation that's only ever yours. Made the first time you ask.");

        me.MapPost("/sessions/revoke", MyAccount.RevokeAllSessionsAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Sign out everywhere: ends every browser session and extension token for this user");

        return app;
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

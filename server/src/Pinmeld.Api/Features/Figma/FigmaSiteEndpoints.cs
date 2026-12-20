using System.IO.Compression;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Figma;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Figma;

/// <param name="Url">A Figma file's address, or a frame's (Copy link to selection) to start the site at that frame. Leave it out to build the site again from the file it came from.</param>
public sealed record ImportFigmaSiteRequest([property: System.ComponentModel.DataAnnotations.MaxLength(2000)] string? Url);

public sealed record SetFigmaSiteSyncRequest(bool SyncComments);

/// <summary>
/// Hosted sites built from a Figma prototype (see <see cref="FigmaSiteBuilder"/>). A build is stored as the site's next
/// version through the same checks as an upload, so a site from Figma is served exactly as any other site is.
/// </summary>
internal static class FigmaSiteEndpoints
{
    public static IEndpointRouteBuilder MapFigmaSiteEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/figma/sites/{docId:guid}", FigmaSites.ImportAsync).WithTags("Figma").RequireAuthorization()
            .Produces<SiteUploadResponse>(StatusCodes.Status201Created).Produces<SiteUploadResponse>(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Build a hosted site from a Figma prototype, as the site's next version: a page per frame, with the prototype's links (Commenter and above)");
        app.MapPut("/api/figma/sites/{docId:guid}/sync", FigmaSites.SetSyncAsync).WithTags("Figma").RequireAuthorization()
            .Produces<FigmaSiteSourceResponse>()
            .WithSummary("Keep the site's comments in step with its Figma file's, both ways, or stop (Commenter and above; sites in a product's space)");

        // Figma calls this, with the webhook's passcode: no session, so no cookie and nothing a page could forge.
        app.MapPost(FigmaSites.WebhookPath, FigmaSites.WebhookAsync).WithTags("Figma").AllowAnonymous().RequireRateLimiting(Sharing.PublicShareEndpoints.RateLimitPolicy)
            .ExcludeFromDescription();
        return app;
    }
}

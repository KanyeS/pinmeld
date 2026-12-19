using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.Sites;

/// <summary>A one-off way to upload a version from a terminal (an AI assistant's, through MCP): see <see cref="UploadTokens"/>.</summary>
/// <param name="UploadUrl">POST the zip here, with the token in the <c>X-Pinmeld-Upload-Token</c> header.</param>
/// <param name="Command">A curl command that does it, given <c>site.zip</c> in the current folder.</param>
public sealed record SiteUploadTicket(string UploadUrl, string Token, DateTime ExpiresAt, string Command);

/// <summary>The tokens for uploading one site's next version.</summary>
internal sealed class SiteUploadTokens(IDataProtectionProvider protection, TimeProvider clock)
    : UploadTokens(protection, clock, "Pinmeld.Sites.Upload.v1");

internal static partial class SiteEndpoints
{
    private static void MapTokenUpload(IEndpointRouteBuilder app) =>
        app.MapPost("/api/sites/uploads", TokenUploadAsync).WithTags("Sites").AllowAnonymous()
            .Produces<SiteUploadResponse>(StatusCodes.Status201Created).Produces<SiteUploadResponse>(StatusCodes.Status422UnprocessableEntity)
            .WithMetadata(new RequestSizeLimitAttribute(MaxZipBytes + (64 * 1024)))
            .WithSummary("Upload a version with a one-off token from get_site_upload_url (MCP), in the X-Pinmeld-Upload-Token header: the built site as a zip, sent as the body");

    /// <summary>A ticket for uploading the site's next version from a terminal as the caller (Commenter and above).</summary>
    internal static async Task<SiteUploadTicket> TicketAsync(Guid docId, HttpRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, SiteUploadTokens tokens, CancellationToken ct)
    {
        if (await SiteAsync(docId, Permission.Comment, access, db, ct) is { Denied: { } denied })
        {
            throw new ModelContextProtocol.McpException((denied as IStatusCodeHttpResult)?.StatusCode == StatusCodes.Status404NotFound
                ? "That isn't a hosted site, or you can't see it."
                : "You can't upload to this site: it needs Commenter or above.");
        }

        var (token, expires) = tokens.Issue(docId, currentUser.Id!.Value);
        var url = $"{Auth.McpResource.Origin(request)}/api/sites/uploads";
        var command = $"curl --fail-with-body -sS -X POST -H 'Content-Type: application/zip' -H '{SiteUploadTokens.Header}: {token}' --data-binary @site.zip '{url}'";
        return new SiteUploadTicket(url, token, expires, command);
    }

    private static async Task<IResult> TokenUploadAsync(
        HttpRequest request, SiteUploadTokens tokens, PinmeldDbContext db, IMediaStore store, StorageMeter meter, SiteScanner scanner, DocIndexer indexer,
        IOptions<SiteOptions> options, IConfiguration configuration, TimeProvider clock, ILogger<SiteUpload> logger, CancellationToken ct)
    {
        if (tokens.Read(request.Headers[SiteUploadTokens.Header]) is not var (docId, userId))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized,
                title: "That upload token isn't valid or has expired. Ask for a new one (get_site_upload_url).");
        }

        // Checked again now: the person may have lost access since the token was made.
        var role = await DocAccess.RoleAsync(db, userId, docId, includeDeleted: false, ct);
        var site = await db.HostedSites.AsNoTracking().SingleOrDefaultAsync(s => s.DocId == docId, ct);
        if (role is null || site is null || !await db.Docs.AnyAsync(d => d.Id == docId && d.Kind == DocKinds.Site && d.DeletedAt == null, ct))
        {
            return TypedResults.NotFound();
        }

        if (!role.Role.Grants(Permission.Comment))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "You can no longer upload to this site.");
        }

        return await ReceiveAsync(docId, site, userId, request, db, store, meter, scanner, indexer, options, configuration, clock, logger, ct);
    }
}

using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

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
        app.MapPost("/api/sites/uploads", SiteUploads.TokenUploadAsync).WithTags("Sites").AllowAnonymous()
            .Produces<SiteUploadResponse>(StatusCodes.Status201Created).Produces<SiteUploadResponse>(StatusCodes.Status422UnprocessableEntity)
            .WithMetadata(new RequestSizeLimitAttribute(SiteUploads.MaxZipBytes + (64 * 1024)))
            .WithSummary("Upload a version with a one-off token from get_site_upload_url (MCP), in the X-Pinmeld-Upload-Token header: the built site as a zip, sent as the body");
}

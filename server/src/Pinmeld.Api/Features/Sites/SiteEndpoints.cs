using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Sites;

/// <param name="Severity">refused (nothing was stored), blocked (stored, never served), warning or info.</param>
public sealed record SiteFindingResponse(
    [property: AllowedValues("refused", "blocked", "warning", "info")] string Severity, string Title, string? Detail, string? Link);

/// <param name="Live">Whether this is the version being served.</param>
/// <param name="ExternalHosts">Hosts outside Pinmeld the site may load from (besides common font and library hosts).</param>
public sealed record SiteVersionResponse(
    int Number, int FileCount, long Bytes, [property: AllowedValues("clean", "warnings", "blocked")] string ScanStatus, IReadOnlyList<SiteFindingResponse> Findings,
    IReadOnlyList<string> ExternalHosts, DocActor UploadedBy, DateTime CreatedAt, bool Live);

/// <param name="Url">Where the site is served, from the server's root: <c>/sites/{slug}/</c>.</param>
/// <param name="CanUpload">Whether the caller can upload new versions, choose the live one and change the description.</param>
/// <param name="Description">What the site is, in the uploader's words (plain text).</param>
public sealed record SiteResponse(string Url, int? LiveVersion, IReadOnlyList<SiteVersionResponse> Versions, bool CanUpload, string Description = "")
{
    /// <summary>The Figma file the site is built from, when it was imported from Figma; null otherwise.</summary>
    public FigmaSiteSourceResponse? Figma { get; init; }
}

/// <param name="Description">Plain text, at most 2000 characters; empty to clear it.</param>
public sealed record SiteDescriptionRequest(string? Description);

/// <param name="Version">The stored version; null when the upload was refused.</param>
/// <param name="Findings">What the checks found, refusals first.</param>
public sealed record SiteUploadResponse(SiteVersionResponse? Version, IReadOnlyList<SiteFindingResponse> Findings);

/// <summary>
/// Hosted prototype sites: built static sites uploaded as a zip, served at <c>/sites/{slug}/</c> so people comment on them with
/// the extension, and shown in the graph with those comments. A site is a doc of kind "site" (see <see cref="HostedSite"/>).
/// <para>Hosted sites run code Pinmeld didn't write on Pinmeld's own host, so each page is kept away from Pinmeld
/// (see <see cref="SitePolicy"/> and <see cref="SiteIsolation"/>): a CSP that only lets it reach its own folder, a sandbox
/// with an opaque origin (no Pinmeld cookies or storage), and a server that refuses API requests from it.</para>
/// </summary>
internal static partial class SiteEndpoints
{
    public static IEndpointRouteBuilder MapSiteEndpoints(this IEndpointRouteBuilder app)
    {
        var sites = app.MapGroup("/api/docs/{docId:guid}/site").WithTags("Sites").RequireAuthorization();
        sites.MapGet("/", SiteQueries.GetAsync).Produces<SiteResponse>().WithSummary("A hosted site's address and versions, with what the checks at upload found");
        sites.MapPost("/", SiteUploads.UploadAsync).Produces<SiteUploadResponse>(StatusCodes.Status201Created).Produces<SiteUploadResponse>(StatusCodes.Status422UnprocessableEntity)
            .WithMetadata(new RequestSizeLimitAttribute(SiteUploads.MaxZipBytes + (64 * 1024)))
            .WithSummary("Upload a new version (Commenter and above): the built site as a zip, sent as the body. It goes live unless a check blocks it.");
        sites.MapPost("/versions/{number:int}/live", SiteChanges.MakeLiveAsync).Produces<SiteResponse>().WithSummary("Serve an earlier (or blocked-free) version again");
        sites.MapPut("/description", SiteChanges.SetDescriptionAsync).Produces<SiteResponse>().WithSummary("Say what the site is (Commenter and above), for the list of sites");
        MapSiteList(app);
        SiteWarning.Map(app);
        MapTokenUpload(app);

        // The site itself: outside /api, and served to the browser as pages, not as API answers.
        app.MapMethods("/sites/{slug}/{**path}", ["GET", "HEAD"], SiteServing.ServeAsync).AllowAnonymous().ExcludeFromDescription();
        return app;
    }
}

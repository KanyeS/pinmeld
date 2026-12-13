using System.IO.Compression;
using System.Text.Json;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Figma;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.Figma;

/// <param name="Url">A Figma file's address, or a frame's (Copy link to selection) to start the site at that frame. Leave it out to build the site again from the file it came from.</param>
public sealed record ImportFigmaSiteRequest([property: System.ComponentModel.DataAnnotations.MaxLength(2000)] string? Url);

/// <param name="Screens">The site's pages and the Figma frames they show; the first is index.html.</param>
public sealed record FigmaSiteSourceResponse(
    string FileKey, string FileName, string FigmaUrl, string? StartNodeId, string? Version, DateTime ImportedAt, IReadOnlyList<FigmaScreen> Screens);

/// <summary>
/// Hosted sites built from a Figma prototype (see <see cref="FigmaSiteBuilder"/>). A build is stored as the site's next
/// version through the same checks as an upload, so a site from Figma is served exactly as any other site is.
/// </summary>
internal static class FigmaSiteEndpoints
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public static IEndpointRouteBuilder MapFigmaSiteEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/figma/sites/{docId:guid}", ImportAsync).WithTags("Figma").RequireAuthorization()
            .Produces<SiteUploadResponse>(StatusCodes.Status201Created).Produces<SiteUploadResponse>(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Build a hosted site from a Figma prototype, as the site's next version: a page per frame, with the prototype's links (Commenter and above)");
        return app;
    }

    internal static async Task<FigmaSiteSourceResponse?> SourceAsync(PinmeldDbContext db, Guid docId, CancellationToken ct) =>
        await db.FigmaSiteSources.AsNoTracking().SingleOrDefaultAsync(s => s.DocId == docId, ct) is { } source ? ToResponse(source) : null;

    /// <summary>The frame a page of a site built from Figma shows, by the page's path in the site; null if it isn't one.</summary>
    internal static FigmaScreen? ScreenAt(FigmaSiteSource source, string path) =>
        Screens(source).FirstOrDefault(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase));

    internal static List<FigmaScreen> Screens(FigmaSiteSource source) => JsonSerializer.Deserialize<List<FigmaScreen>>(source.Screens, Json) ?? [];

    private static FigmaSiteSourceResponse ToResponse(FigmaSiteSource s) => new(
        s.FileKey, s.FileName, FigmaEndpoints.FileUrl(s.FileKey), s.StartNodeId, s.Version, s.ImportedAt, Screens(s));

    private static async Task<IResult> ImportAsync(
        Guid docId, ImportFigmaSiteRequest request, HttpRequest http, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        FigmaService figma, FigmaSiteBuilder builder, IMediaStore store, StorageMeter meter, SiteScanner scanner, DocIndexer indexer,
        IOptions<SiteOptions> options, IConfiguration configuration, AuditLog audit, TimeProvider clock, ILogger<FigmaSiteBuilder> logger, CancellationToken ct)
    {
        var (site, denied) = await SiteEndpoints.SiteAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var source = await db.FigmaSiteSources.SingleOrDefaultAsync(s => s.DocId == docId, ct);
        string fileKey;
        string? startNodeId;
        if (request.Url is { Length: > 0 } url)
        {
            if (FigmaClient.FileKey(url) is not { } key)
            {
                return Invalid("Paste a Figma file's address, such as https://www.figma.com/design/…");
            }

            (fileKey, startNodeId) = (key, FigmaClient.NodeId(url));
        }
        else if (source is not null)
        {
            (fileKey, startNodeId) = (source.FileKey, source.StartNodeId);
        }
        else
        {
            return Invalid("Paste the address of the Figma file to build the site from.");
        }

        // A site in a product's space uses Figma only if the organisation's Figma settings allow that product.
        var productId = await db.Docs.Where(d => d.Id == docId).Select(d => d.ProjectId).SingleAsync(ct);
        if (productId is { } id && !await figma.CoversAsync(site!.OrganizationId, id, ct))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, type: "figma-not-for-product",
                title: "Figma isn't turned on for this product. An organisation Admin can choose the products that use Figma in the organisation's Figma settings.");
        }

        var userId = currentUser.Id!.Value;
        var scratch = Directory.CreateTempSubdirectory("pinmeld-figma-site-");
        try
        {
            FigmaSite built;
            var folder = Directory.CreateDirectory(Path.Combine(scratch.FullName, "build")).FullName;
            try
            {
                var auth = await figma.RenderAuthAsync(site!.OrganizationId, userId, ct);
                built = await figma.WithAsync(auth, a => builder.BuildAsync(a, fileKey, startNodeId, folder, ct), ct);
            }
            catch (Exception ex) when (ex is FigmaException or FigmaAccountNeededException)
            {
                return FigmaEndpoints.Failed(ex);
            }

            var zipPath = Path.Combine(scratch.FullName, "figma.zip");
            ZipFile.CreateFromDirectory(folder, zipPath, CompressionLevel.Fastest, includeBaseDirectory: false);
            var result = await SiteEndpoints.StoreAsync(
                docId, site!, userId, zipPath, scratch.FullName, SiteEndpoints.OwnHosts(http, configuration), db, store, meter, scanner, indexer, options, clock, logger, ct);
            if (result is not Microsoft.AspNetCore.Http.HttpResults.Created<SiteUploadResponse> created)
            {
                return result;
            }

            var now = clock.GetUtcNow().UtcDateTime;
            if (source is null)
            {
                source = new FigmaSiteSource
                {
                    DocId = docId, OrganizationId = site!.OrganizationId, FileKey = fileKey, FileName = built.FileName, ImportedByUserId = userId,
                };
                db.FigmaSiteSources.Add(source);
            }

            source.FileKey = fileKey;
            source.FileName = built.FileName.Length > FigmaFileLink.MaxNameLength ? built.FileName[..FigmaFileLink.MaxNameLength] : built.FileName;
            source.StartNodeId = startNodeId;
            source.Version = built.Version;
            source.Screens = JsonSerializer.Serialize(built.Screens, Json);
            source.ImportedByUserId = userId;
            source.ImportedAt = now;
            await db.SaveChangesAsync(ct);
            audit.Record(AuditActions.FigmaSiteImported, site!.OrganizationId, "doc", docId, new { fileKey, version = built.Version, pages = built.Screens.Count });

            // What the build couldn't do, alongside what the checks found.
            var upload = created.Value!;
            var notes = built.Notes.Select(n => new SiteFindingResponse("info", n, null, null));
            return TypedResults.Created($"/api/docs/{docId}/site", upload with { Findings = [.. upload.Findings, .. notes] });
        }
        finally
        {
            try
            {
                scratch.Delete(recursive: true);
            }
            catch (IOException)
            {
                // The system's temp folder is cleared in time.
            }
        }
    }

    private static IResult Invalid(string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { ["url"] = [message] });
}

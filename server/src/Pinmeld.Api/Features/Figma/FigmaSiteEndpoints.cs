using System.IO.Compression;
using System.Text.Json;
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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.Figma;

/// <param name="Url">A Figma file's address, or a frame's (Copy link to selection) to start the site at that frame. Leave it out to build the site again from the file it came from.</param>
public sealed record ImportFigmaSiteRequest([property: System.ComponentModel.DataAnnotations.MaxLength(2000)] string? Url);

/// <param name="Screens">The site's pages and the Figma frames they show; the first is index.html.</param>
/// <param name="SyncComments">The site's comments are kept in step with the Figma file's, both ways.</param>
/// <param name="Webhook">Figma tells Pinmeld about new comments straight away; without it, they're checked every minute.</param>
/// <param name="SyncError">Why the last sync didn't work; null when it did.</param>
/// <param name="CanSync">The site is in a product's space, which comments brought from Figma need.</param>
public sealed record FigmaSiteSourceResponse(
    string FileKey, string FileName, string FigmaUrl, string? StartNodeId, string? Version, DateTime ImportedAt, IReadOnlyList<FigmaScreen> Screens,
    bool SyncComments, bool Webhook, DateTime? CommentsSyncedAt, string? SyncError, bool CanSync);

public sealed record SetFigmaSiteSyncRequest(bool SyncComments);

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
        app.MapPut("/api/figma/sites/{docId:guid}/sync", SetSyncAsync).WithTags("Figma").RequireAuthorization()
            .Produces<FigmaSiteSourceResponse>()
            .WithSummary("Keep the site's comments in step with its Figma file's, both ways, or stop (Commenter and above; sites in a product's space)");

        // Figma calls this, with the webhook's passcode: no session, so no cookie and nothing a page could forge.
        app.MapPost(WebhookPath, WebhookAsync).WithTags("Figma").AllowAnonymous().RequireRateLimiting(Sharing.PublicShareEndpoints.RateLimitPolicy)
            .ExcludeFromDescription();
        return app;
    }

    public const string WebhookPath = "/api/figma/webhook";

    internal static async Task<FigmaSiteSourceResponse?> SourceAsync(PinmeldDbContext db, Guid docId, CancellationToken ct)
    {
        if (await db.FigmaSiteSources.AsNoTracking().SingleOrDefaultAsync(s => s.DocId == docId, ct) is not { } source)
        {
            return null;
        }

        var inProduct = await db.Docs.AnyAsync(d => d.Id == docId && d.ProjectId != null, ct);
        return ToResponse(source, inProduct);
    }

    /// <summary>The frame a page of a site built from Figma shows, by the page's path in the site; null if it isn't one.</summary>
    internal static FigmaScreen? ScreenAt(FigmaSiteSource source, string path) =>
        Screens(source).FirstOrDefault(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase));

    internal static List<FigmaScreen> Screens(FigmaSiteSource source) => JsonSerializer.Deserialize<List<FigmaScreen>>(source.Screens, Json) ?? [];

    private static FigmaSiteSourceResponse ToResponse(FigmaSiteSource s, bool inProduct) => new(
        s.FileKey, s.FileName, FigmaEndpoints.FileUrl(s.FileKey), s.StartNodeId, s.Version, s.ImportedAt, Screens(s),
        s.SyncComments, s.WebhookId is not null, s.CommentsSyncedAt, s.SyncError, inProduct);

    private static async Task<IResult> SetSyncAsync(
        Guid docId, SetFigmaSiteSyncRequest request, HttpRequest http, AccessService access, PinmeldDbContext db, FigmaService figma, FigmaClient client,
        IntegrationSecrets secrets, FigmaCommentSyncService syncs, IConfiguration configuration, TimeProvider clock, CancellationToken ct)
    {
        var (site, denied) = await SiteEndpoints.SiteAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var source = await db.FigmaSiteSources.SingleOrDefaultAsync(s => s.DocId == docId, ct);
        if (source is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Build the site from Figma first.");
        }

        var inProduct = await db.Docs.AnyAsync(d => d.Id == docId && d.ProjectId != null, ct);
        if (request.SyncComments && !source.SyncComments)
        {
            if (!inProduct)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, type: "figma-sync-needs-product",
                    title: "Comments from Figma need a product to belong to: move the site into a product's space first.");
            }

            var origin = Pinmeld.Api.Auth.McpResource.Origin(http);
            source.SyncComments = true;
            source.SyncSince = clock.GetUtcNow().UtcDateTime;
            source.SiteOrigin = origin;
            source.SyncError = null;

            // Figma calls back only to the server's configured https address (never one taken from the request, whose Host a
            // caller chooses, so the webhook's passcode can't be sent elsewhere); without one, comments are checked every
            // minute instead.
            if (Uri.TryCreate(configuration["Pinmeld:PublicUrl"], UriKind.Absolute, out var publicUrl) && publicUrl.Scheme == Uri.UriSchemeHttps)
            {
                var endpoint = publicUrl.GetLeftPart(UriPartial.Authority) + publicUrl.AbsolutePath.TrimEnd('/') + WebhookPath;
                try
                {
                    var auth = await figma.RenderAuthAsync(site!.OrganizationId, null, ct);
                    var passcode = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
                    source.WebhookId = await figma.WithAsync(auth, a => client.CreateWebhookAsync(a, source.FileKey, endpoint, passcode, ct), ct);
                    source.ProtectedWebhookPasscode = secrets.Protect(passcode);
                }
                catch (Exception ex) when (ex is FigmaException or FigmaAccountNeededException)
                {
                    source.WebhookId = null; // checked every minute instead
                }
            }
        }
        else if (!request.SyncComments && source.SyncComments)
        {
            source.SyncComments = false;
            if (source.WebhookId is { } webhookId)
            {
                try
                {
                    var auth = await figma.RenderAuthAsync(site!.OrganizationId, null, ct);
                    await figma.WithAsync(auth, async a =>
                    {
                        await client.DeleteWebhookAsync(a, webhookId, ct);
                        return true;
                    }, ct);
                }
                catch (Exception ex) when (ex is FigmaException or FigmaAccountNeededException)
                {
                    // Figma stops a webhook whose events are refused, and events for a site that doesn't sync are.
                }

                source.WebhookId = null;
                source.ProtectedWebhookPasscode = null;
            }
        }

        await db.SaveChangesAsync(ct);
        if (source.SyncComments)
        {
            syncs.Kick(docId);
        }

        return TypedResults.Ok(ToResponse(source, inProduct));
    }

    /// <summary>
    /// Figma's FILE_COMMENT webhook: the file has a new comment (or reply), so its site syncs now. The passcode proves the
    /// event is Figma's; a wrong one is answered 400, which makes Figma stop sending.
    /// </summary>
    private static async Task<IResult> WebhookAsync(HttpRequest http, PinmeldDbContext db, IntegrationSecrets secrets, FigmaCommentSyncService syncs, CancellationToken ct)
    {
        JsonElement body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<JsonElement>(http.Body, cancellationToken: ct);
        }
        catch (JsonException)
        {
            return TypedResults.BadRequest();
        }

        string? Text(string name) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null
            : null;
        var webhookId = Text("webhook_id");
        var passcode = Text("passcode") ?? "";
        var source = webhookId is { Length: > 0 and <= 64 }
            ? await db.FigmaSiteSources.AsNoTracking().SingleOrDefaultAsync(s => s.WebhookId == webhookId && s.SyncComments, ct)
            : null;
        if (source?.ProtectedWebhookPasscode is not { } protectedPasscode
            || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                System.Text.Encoding.UTF8.GetBytes(secrets.Unprotect(protectedPasscode)), System.Text.Encoding.UTF8.GetBytes(passcode)))
        {
            return TypedResults.BadRequest();
        }

        if (Text("event_type") == "FILE_COMMENT")
        {
            syncs.Kick(source.DocId);
        }

        return TypedResults.Ok();
    }

    internal static async Task<IResult> ImportAsync(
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

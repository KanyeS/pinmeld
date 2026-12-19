using System.ComponentModel.DataAnnotations;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Figma;
using Pinmeld.Domain.Issues;
using Pinmeld.Domain.Projects;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Figma;

/// <param name="AppAvailable">An instance Admin has set up the Figma OAuth app, so people can connect their own Figma accounts.</param>
/// <param name="Exists">An organisation Admin has saved Figma settings. Without them, files are read with the account of whoever links them.</param>
/// <param name="RenderUserId">Without a token: whose connected Figma account renders frames.</param>
/// <param name="TokenExpiresSoon">The token stops working within 14 days.</param>
public sealed record FigmaConnectionResponse(
    bool AppAvailable, bool Exists, bool HasToken, string? TokenLogin, DateTime? TokenExpiresAt, bool TokenExpiresSoon,
    Guid? RenderUserId, string? RenderUserName, bool AllProjects, List<Guid> ProjectIds, string? LastError, DateTime? UpdatedAt);

/// <param name="Token">A Figma personal access token, from an account with a Full or Dev seat. Leave out to keep the current one.</param>
/// <param name="ClearToken">Forget the saved token.</param>
/// <param name="TokenExpiresAt">When the token expires, as chosen when it was made in Figma, so Admins are warned before then.</param>
/// <param name="RenderUserId">Without a token: an organisation member whose connected Figma account renders frames.</param>
public sealed record SaveFigmaConnectionRequest(
    [property: MaxLength(500)] string? Token, bool ClearToken, DateTime? TokenExpiresAt, Guid? RenderUserId, bool AllProjects = true, List<Guid>? ProjectIds = null);

/// <param name="ImageUrl">The frame's picture, rendered by Pinmeld (it's rendered when first asked for).</param>
/// <param name="FigmaUrl">The frame in Figma.</param>
/// <param name="PagePatterns">The page addresses it's a design for; empty means those of the file's feature.</param>
public sealed record FigmaFrameResponse(
    Guid Id, string NodeId, string Name, double Width, double Height, List<string> PagePatterns, string ImageUrl, string FigmaUrl, DateTime? RenderedAt);

public sealed record FigmaFileResponse(
    Guid Id, string FileKey, string Name, string Url, Guid? FeatureId, string? Version, DateTime? LastModified, DateTime? CheckedAt, string? LastError,
    List<FigmaFrameResponse> Frames);

/// <param name="Chosen">Already shown in Pinmeld.</param>
public sealed record FigmaAvailableFrameResponse(string NodeId, string Name, string Page, double Width, double Height, bool Chosen);

public sealed record FigmaFileLinkedResponse(FigmaFileResponse File, List<FigmaAvailableFrameResponse> Available);

/// <param name="Url">The file's address in Figma (or its key). A frame's address chooses that frame too.</param>
/// <param name="FeatureId">The product feature the file is the design for, so the feature's pages are compared with it.</param>
public sealed record LinkFigmaFileRequest([property: Required, MaxLength(2000)] string? Url, Guid? FeatureId);

public sealed record ChosenFigmaFrame([property: Required, MaxLength(FigmaFrame.MaxNodeIdLength)] string? NodeId, List<string>? PagePatterns);

/// <param name="Frames">The frames to show, in order; any not listed are dropped.</param>
public sealed record UpdateFigmaFileRequest(Guid? FeatureId, [property: Required] List<ChosenFigmaFrame>? Frames);

/// <summary>A frame that's a design for a page, with the file it's from.</summary>
public sealed record FigmaDesignResponse(Guid FileId, string FileName, FigmaFrameResponse Frame);

/// <summary>The design a comment was made against, and where in it (in the frame's own pixels).</summary>
/// <param name="X">From the frame's left edge, in its own pixels.</param>
/// <param name="Y">From the frame's top edge, in its own pixels.</param>
public sealed record SetCommentDesignRequest([property: Required] Guid? FrameId, [property: Range(-100_000, 100_000)] double X, [property: Range(-100_000, 100_000)] double Y);

/// <param name="FrameId">The linked frame, while it stays linked; its picture is at /api/figma/frames/{frameId}/image.</param>
/// <param name="FigmaUrl">The frame in Figma.</param>
/// <param name="FigmaCommentId">The comment in Figma it was posted as, if it was.</param>
public sealed record CommentDesignResponse(
    Guid? FrameId, string FileKey, string NodeId, string FrameName, string? Version, double X, double Y, string FigmaUrl, string? FigmaCommentId);

/// <summary>
/// Figma, organisation by organisation and project by project. Organisation Admins choose the account Pinmeld renders frames
/// with; project Admins link files and choose the frames to show; anyone who can see the project sees them.
/// </summary>
internal static class FigmaEndpoints
{
    public static IEndpointRouteBuilder MapFigmaEndpoints(this IEndpointRouteBuilder app)
    {
        var org = app.MapGroup("/api/orgs/{orgId:guid}/figma").WithTags("Figma").RequireAuthorization();
        org.MapGet("/", GetConnectionAsync).Produces<FigmaConnectionResponse>().WithSummary("The organisation's Figma settings (organisation Admins)");
        org.MapPut("/", SaveConnectionAsync).Produces<FigmaConnectionResponse>()
            .WithSummary("Choose the Figma account Pinmeld reads files and renders frames with, and the projects that can link Figma files");
        org.MapDelete("/", RemoveConnectionAsync).Produces(StatusCodes.Status204NoContent);

        var files = app.MapGroup("/api/projects/{projectId:guid}/figma").WithTags("Figma").RequireAuthorization();
        files.MapGet("/files", ListFilesAsync).Produces<List<FigmaFileResponse>>().WithSummary("The Figma files linked to the project, with the frames shown");
        files.MapPost("/files", LinkFileAsync).Produces<FigmaFileLinkedResponse>(StatusCodes.Status201Created)
            .WithSummary("Link a Figma file to the project (project Admins), and list its frames to choose from");
        files.MapGet("/files/{fileId:guid}/available", AvailableAsync).Produces<List<FigmaAvailableFrameResponse>>()
            .WithSummary("The frames the file has now, to choose from (project Admins)");
        files.MapPut("/files/{fileId:guid}", UpdateFileAsync).Produces<FigmaFileResponse>()
            .WithSummary("Choose the file's feature and the frames to show, with the pages each is a design for (project Admins)");
        files.MapDelete("/files/{fileId:guid}", UnlinkFileAsync).Produces(StatusCodes.Status204NoContent);
        files.MapPost("/files/{fileId:guid}/check", CheckFileAsync).Produces<FigmaFileResponse>()
            .WithSummary("Ask Figma whether the file changed; changed frames are rendered again when next shown");
        files.MapGet("/designs", DesignsAsync).Produces<List<FigmaDesignResponse>>()
            .WithSummary("The frames that are designs for a page address, for comparing the page with its design");

        app.MapGet("/api/orgs/{orgId:guid}/figma/frame", FrameAsync).WithTags("Figma").RequireAuthorization().Produces<FigmaDesignResponse>()
            .WithSummary("A Figma frame shown in a doc or on a board (![[figma:…]]), from a product the caller can see that has it linked");
        app.MapPut("/api/annotations/{annotationId:guid}/design", SetCommentDesignAsync).WithTags("Figma").RequireAuthorization()
            .Produces<CommentDesignResponse>()
            .WithSummary("Say which Figma frame your comment was made against, and where in it (once, by the comment's author)");
        app.MapGet("/api/figma/frames/{frameId:guid}/image", ImageAsync).WithTags("Figma").RequireAuthorization()
            .WithSummary("A frame's picture, rendered from Figma when first asked for and kept until the file changes");
        return app;
    }

    private static async Task<IResult> GetConnectionAsync(
        Guid orgId, AccessService access, PinmeldDbContext db, FigmaService figma, TrackerOAuth oauth, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        return check.IsAllowed ? TypedResults.Ok(await ConnectionResponseAsync(orgId, db, figma, oauth, clock, ct)) : check.Denied!;
    }

    private static async Task<IResult> SaveConnectionAsync(
        Guid orgId, SaveFigmaConnectionRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, FigmaService figma,
        FigmaClient client, IntegrationSecrets secrets, TrackerOAuth oauth, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var projectIds = (request.ProjectIds ?? []).Distinct().ToList();
        if (projectIds.Count > FigmaConnection.MaxProjects)
        {
            return Invalid("projectIds", $"Choose at most {FigmaConnection.MaxProjects} projects.");
        }

        if (projectIds.Count > 0 && await db.Projects.CountAsync(p => p.OrganizationId == orgId && projectIds.Contains(p.Id), ct) != projectIds.Count)
        {
            return Invalid("projectIds", "Some of those projects aren't in this organisation.");
        }

        if (request.RenderUserId is { } renderUserId
            && (!await db.OrganizationMembers.AnyAsync(m => m.OrganizationId == orgId && m.UserId == renderUserId, ct)
                || !await db.TrackerAccounts.AnyAsync(a => a.UserId == renderUserId && a.Kind == TrackerKinds.Figma, ct)))
        {
            return Invalid("renderUserId", "Choose a member of the organisation who has connected their Figma account.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var connection = await figma.ConnectionAsync(orgId, ct);
        if (connection is null)
        {
            connection = new FigmaConnection { OrganizationId = orgId, CreatedByUserId = currentUser.Id!.Value, CreatedAt = now };
            db.FigmaConnections.Add(connection);
        }

        if (request.Token?.Trim() is { Length: > 0 } token)
        {
            try
            {
                var (_, handle) = await client.MeAsync(new FigmaAuth(token, PersonalAccessToken: true), ct);
                connection.ProtectedToken = secrets.Protect(token);
                connection.TokenLogin = handle.Length > 200 ? handle[..200] : handle;
            }
            catch (FigmaException ex)
            {
                return Invalid("token", ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                    ? "Figma didn't accept that token. Check it was copied whole and hasn't expired."
                    : ex.Message);
            }
        }
        else if (request.ClearToken)
        {
            connection.ProtectedToken = null;
            connection.TokenLogin = null;
        }

        connection.TokenExpiresAt = connection.ProtectedToken is null ? null : request.TokenExpiresAt?.ToUniversalTime();
        connection.RenderUserId = request.RenderUserId;
        connection.AllProjects = request.AllProjects;
        connection.ProjectIds = request.AllProjects ? [] : projectIds;
        connection.UpdatedAt = now;
        connection.LastError = null;
        audit.Record(AuditActions.FigmaConnectionSaved, orgId, "figma_connection", connection.Id, new
        {
            HasToken = connection.ProtectedToken is not null, connection.RenderUserId, connection.AllProjects, Projects = connection.ProjectIds.Count,
        });
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await ConnectionResponseAsync(orgId, db, figma, oauth, clock, ct));
    }

    private static async Task<IResult> RemoveConnectionAsync(
        Guid orgId, AccessService access, PinmeldDbContext db, FigmaService figma, AuditLog audit, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (await figma.ConnectionAsync(orgId, ct) is not { } connection)
        {
            return TypedResults.NotFound();
        }

        db.FigmaConnections.Remove(connection);
        audit.Record(AuditActions.FigmaConnectionRemoved, orgId, "figma_connection", connection.Id);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<FigmaConnectionResponse> ConnectionResponseAsync(
        Guid orgId, PinmeldDbContext db, FigmaService figma, TrackerOAuth oauth, TimeProvider clock, CancellationToken ct)
    {
        var connection = await figma.ConnectionAsync(orgId, ct);
        var renderName = connection?.RenderUserId is { } userId
            ? await db.Users.Where(u => u.Id == userId).Select(u => u.PreferredName ?? u.DisplayName).SingleOrDefaultAsync(ct)
            : null;
        var soon = connection?.TokenExpiresAt is { } expires && expires < clock.GetUtcNow().UtcDateTime.AddDays(14);
        return new FigmaConnectionResponse(
            oauth.Available(TrackerKinds.Figma), connection is not null, connection?.ProtectedToken is not null, connection?.TokenLogin, connection?.TokenExpiresAt, soon,
            connection?.RenderUserId, renderName, connection?.AllProjects ?? true, [.. connection?.ProjectIds ?? []], connection?.LastError, connection?.UpdatedAt);
    }

    internal static async Task<IResult> ListFilesAsync(Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var links = await db.FigmaFileLinks.AsNoTracking().Include(l => l.Frames).Where(l => l.ProjectId == projectId).OrderBy(l => l.CreatedAt).ToListAsync(ct);
        var visible = new List<FigmaFileResponse>();
        foreach (var link in links)
        {
            if (await CanSeeAsync(access, link, ct))
            {
                visible.Add(ToResponse(link));
            }
        }

        return TypedResults.Ok(visible);
    }

    private static async Task<IResult> LinkFileAsync(
        Guid projectId, LinkFigmaFileRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, FigmaService figma,
        AuditLog audit, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (FigmaClient.FileKey(request.Url) is not { } fileKey)
        {
            return Invalid("url", "Paste the address of a Figma file, like https://www.figma.com/design/abc123…/Checkout.");
        }

        if (await FeatureRefusalAsync(db, projectId, request.FeatureId, ct) is { } refusal)
        {
            return refusal;
        }

        if (!await figma.CoversAsync(check.OrganizationId, projectId, ct))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Your organisation's Figma settings don't include this project.");
        }

        var existing = await db.FigmaFileLinks.AnyAsync(l => l.ProjectId == projectId && l.FileKey == fileKey, ct);
        if (!existing && await db.FigmaFileLinks.CountAsync(l => l.ProjectId == projectId, ct) >= 200)
        {
            return Invalid("url", "A project can link at most 200 Figma files.");
        }

        return await FigmaCallAsync(async () =>
        {
            var userId = currentUser.Id!.Value;
            var (link, file) = await figma.LinkAsync(check.OrganizationId, projectId, request.FeatureId, fileKey, userId, ct);

            // A frame's address chooses that frame straight away.
            if (FigmaClient.NodeId(request.Url) is { } nodeId && file.Frames.Any(f => f.NodeId == nodeId) && link.Frames.All(f => f.NodeId != nodeId))
            {
                var chosen = link.Frames.OrderBy(f => f.Position).Select(f => (f.NodeId, f.PagePatterns)).Append((nodeId, (IReadOnlyList<string>)[])).ToList();
                await figma.SetFramesAsync(link, chosen, file.Frames, ct);
            }

            if (!existing)
            {
                audit.Record(AuditActions.FigmaFileLinked, check.OrganizationId, "figma_file", link.Id, new { link.ProjectId, link.FileKey, link.Name });
                await db.SaveChangesAsync(ct);
            }

            return TypedResults.Created($"/api/projects/{projectId}/figma/files/{link.Id}",
                new FigmaFileLinkedResponse(ToResponse(link), Available(file, link)));
        });
    }

    private static async Task<IResult> AvailableAsync(
        Guid projectId, Guid fileId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, FigmaService figma, CancellationToken ct)
    {
        var (denied, link) = await ManagedLinkAsync(projectId, fileId, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        return await FigmaCallAsync(async () => TypedResults.Ok(Available(await figma.AvailableFramesAsync(link!, currentUser.Id!.Value, ct), link!)));
    }

    private static async Task<IResult> UpdateFileAsync(
        Guid projectId, Guid fileId, UpdateFigmaFileRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, FigmaService figma,
        CancellationToken ct)
    {
        var (denied, link) = await ManagedLinkAsync(projectId, fileId, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var frames = request.Frames!;
        if (frames.Count > FigmaFileLink.MaxFrames)
        {
            return Invalid("frames", $"Show at most {FigmaFileLink.MaxFrames} frames of a file.");
        }

        if (frames.Any(f => !FigmaClient.ValidNodeId(f.NodeId)) || frames.Select(f => f.NodeId).Distinct().Count() != frames.Count)
        {
            return Invalid("frames", "Each frame is a node id like 12:34, listed once.");
        }

        var chosen = new List<(string NodeId, IReadOnlyList<string> Patterns)>();
        foreach (var frame in frames)
        {
            var patterns = new List<string>();
            foreach (var raw in frame.PagePatterns ?? [])
            {
                if (FeaturePatterns.Normalize(raw, out var error) is { } pattern)
                {
                    patterns.Add(pattern);
                }
                else if (error is not null)
                {
                    return Invalid("frames", error);
                }
            }

            if (patterns.Count > ProductFeature.MaxPatterns)
            {
                return Invalid("frames", $"A frame has at most {ProductFeature.MaxPatterns} page patterns.");
            }

            chosen.Add((frame.NodeId!, patterns.Distinct().ToList()));
        }

        if (await FeatureRefusalAsync(db, projectId, request.FeatureId, ct) is { } refusal)
        {
            return refusal;
        }

        link!.FeatureId = request.FeatureId;
        return await FigmaCallAsync(async () =>
        {
            // New frames need their names and sizes from Figma; a list of frames already shown doesn't.
            var known = link.Frames.Select(f => f.NodeId).ToHashSet(StringComparer.Ordinal);
            IReadOnlyList<FigmaFrameInfo> available = chosen.All(c => known.Contains(c.NodeId))
                ? [.. link.Frames.Select(f => new FigmaFrameInfo(f.NodeId, f.Name, "", f.Width, f.Height))]
                : (await figma.AvailableFramesAsync(link, currentUser.Id!.Value, ct)).Frames;
            var missing = chosen.FirstOrDefault(c => available.All(a => a.NodeId != c.NodeId));
            if (missing.NodeId is not null)
            {
                return Invalid("frames", $"The file has no frame {missing.NodeId} at its top level any more.");
            }

            await figma.SetFramesAsync(link, chosen, available, ct);
            return TypedResults.Ok(ToResponse(link));
        });
    }

    private static async Task<IResult> UnlinkFileAsync(
        Guid projectId, Guid fileId, AccessService access, PinmeldDbContext db, FigmaService figma, AuditLog audit, CancellationToken ct)
    {
        var (denied, link) = await ManagedLinkAsync(projectId, fileId, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        foreach (var frame in link!.Frames)
        {
            await figma.DropImageAsync(link, frame, ct);
        }

        db.FigmaFileLinks.Remove(link);
        audit.Record(AuditActions.FigmaFileUnlinked, link.OrganizationId, "figma_file", link.Id, new { link.ProjectId, link.FileKey, link.Name });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> CheckFileAsync(
        Guid projectId, Guid fileId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, FigmaService figma, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var link = await db.FigmaFileLinks.Include(l => l.Frames).SingleOrDefaultAsync(l => l.Id == fileId && l.ProjectId == projectId, ct);
        if (link is null || !await CanSeeAsync(access, link, ct))
        {
            return TypedResults.NotFound();
        }

        return await FigmaCallAsync(async () =>
        {
            await figma.CheckAsync(link, currentUser.Id, ct);
            return TypedResults.Ok(ToResponse(link));
        });
    }

    /// <param name="url">The page's address.</param>
    internal static async Task<IResult> DesignsAsync(Guid projectId, string? url, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (url is not { Length: > 0 and <= 4000 })
        {
            return Invalid("url", "Give the page's address.");
        }

        var links = await db.FigmaFileLinks.AsNoTracking().Include(l => l.Frames).Where(l => l.ProjectId == projectId).ToListAsync(ct);
        var featureIds = links.Where(l => l.FeatureId != null).Select(l => l.FeatureId!.Value).Distinct().ToList();
        var featurePatterns = await db.ProductFeatures.AsNoTracking().Where(f => featureIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.UrlPatterns, ct);
        var designs = new List<(int Specificity, FigmaDesignResponse Design)>();
        foreach (var link in links)
        {
            if (!await CanSeeAsync(access, link, ct))
            {
                continue;
            }

            foreach (var frame in link.Frames.OrderBy(f => f.Position))
            {
                var patterns = frame.PagePatterns.Count > 0
                    ? frame.PagePatterns
                    : link.FeatureId is { } featureId ? featurePatterns.GetValueOrDefault(featureId) ?? [] : [];
                var best = patterns.Where(p => FeaturePatterns.Matches(p, url)).Select(FeaturePatterns.Specificity).DefaultIfEmpty(-1).Max();
                if (best >= 0)
                {
                    // A frame's own patterns are more to the point than its feature's.
                    designs.Add((best + (frame.PagePatterns.Count > 0 ? 10_000 : 0), new FigmaDesignResponse(link.Id, link.Name, ToResponse(link, frame))));
                }
            }
        }

        return TypedResults.Ok(designs.OrderByDescending(d => d.Specificity).Select(d => d.Design).ToList());
    }

    /// <param name="file">The Figma file's key.</param>
    /// <param name="node">The frame's node id (12:34).</param>
    /// <param name="projectId">The product the doc or board is in, whose linked files are tried first.</param>
    private static async Task<IResult> FrameAsync(
        Guid orgId, string? file, string? node, Guid? projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (FigmaClient.FileKey(file) is not { } fileKey || !FigmaClient.ValidNodeId(node))
        {
            return Invalid("file", "Give a Figma file key and a node id like 12:34.");
        }

        var candidates = await db.FigmaFileLinks.AsNoTracking()
            .Where(l => l.OrganizationId == orgId && l.FileKey == fileKey && l.Frames.Any(f => f.NodeId == node))
            .Include(l => l.Frames.Where(f => f.NodeId == node))
            .ToListAsync(ct);
        foreach (var link in candidates.OrderByDescending(l => l.ProjectId == projectId).ThenBy(l => l.CreatedAt))
        {
            if (await CanSeeAsync(access, link, ct))
            {
                return TypedResults.Ok(new FigmaDesignResponse(link.Id, link.Name, ToResponse(link, link.Frames[0])));
            }
        }

        // The same answer whether the frame isn't linked or is linked where the caller can't see it.
        return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, type: "figma-frame-unavailable",
            title: "This frame isn't shown in any product you can see. A product Admin can link its file and choose the frame under the product's Settings → Figma.");
    }

    private static async Task<IResult> ImageAsync(
        Guid frameId, HttpContext http, AccessService access, PinmeldDbContext db, FigmaService figma, IMediaStore store, CurrentUser currentUser, CancellationToken ct)
    {
        var frame = await db.FigmaFrames.SingleOrDefaultAsync(f => f.Id == frameId, ct);
        var link = frame is null ? null : await db.FigmaFileLinks.SingleOrDefaultAsync(l => l.Id == frame.FileLinkId, ct);
        if (link is null || !await CanSeeAsync(access, link, ct))
        {
            return TypedResults.NotFound();
        }

        string? key;
        try
        {
            key = await figma.ImageAsync(link, frame!, currentUser.Id, ct);
        }
        catch (Exception ex) when (ex is FigmaException or FigmaAccountNeededException)
        {
            // An older picture is better than none while Figma can't be asked.
            key = frame!.ImageKey;
            if (key is null)
            {
                return Failed(ex);
            }
        }

        if (key is null || await store.GetAsync(key, null, null, ct) is not { } file)
        {
            return TypedResults.NotFound();
        }

        http.Response.RegisterForDisposeAsync(file);
        var headers = http.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        headers.CacheControl = "private, max-age=300";

        // Each render is stored under a new key, so the key's last part names this picture.
        headers.ETag = $"\"{key[(key.LastIndexOf('-') + 1)..^4]}\"";
        return TypedResults.Stream(file.Content, "image/png");
    }

    private static async Task<IResult> SetCommentDesignAsync(
        Guid annotationId, SetCommentDesignRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (await Annotations.ContextEndpoints.AuthorsCommentAsync(annotationId, access, currentUser, db, ct) is { } refused)
        {
            return refused;
        }

        if (await db.FigmaDesignRefs.AnyAsync(d => d.AnnotationId == annotationId, ct))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This comment already says which design it was made against.");
        }

        var annotation = await db.Annotations.AsNoTracking().SingleAsync(a => a.Id == annotationId, ct);
        var frame = await db.FigmaFrames.AsNoTracking().SingleOrDefaultAsync(f => f.Id == request.FrameId, ct);
        var link = frame is null ? null : await db.FigmaFileLinks.AsNoTracking().SingleOrDefaultAsync(l => l.Id == frame.FileLinkId, ct);

        // Only a design for the comment's own product, which the author can see.
        if (link is null || link.ProjectId != annotation.ProjectId || !await CanSeeAsync(access, link, ct))
        {
            return Invalid("frameId", "That frame isn't a design in this comment's product.");
        }

        var design = new FigmaDesignRef
        {
            AnnotationId = annotationId,
            FrameId = frame!.Id,
            FileKey = link.FileKey,
            NodeId = frame.NodeId,
            FrameName = frame.Name,
            Version = frame.RenderedVersion ?? link.Version,
            X = Math.Round(request.X, 1),
            Y = Math.Round(request.Y, 1),
            CreatedAt = clock.GetUtcNow().UtcDateTime,
        };
        db.FigmaDesignRefs.Add(design);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToResponse(design));
    }

    /// <summary>The designs comments were made against, by comment.</summary>
    internal static async Task<Dictionary<Guid, CommentDesignResponse>> DesignsForAsync(PinmeldDbContext db, IReadOnlyCollection<Guid> annotationIds, CancellationToken ct) =>
        annotationIds.Count == 0
            ? []
            : (await db.FigmaDesignRefs.AsNoTracking().Where(d => annotationIds.Contains(d.AnnotationId)).ToListAsync(ct))
                .ToDictionary(d => d.AnnotationId, ToResponse);

    /// <summary>
    /// Who wrote comments and replies brought from Figma by people with no Pinmeld account linked to theirs: their Figma name
    /// and picture, by comment or reply id. (In Pinmeld they belong to whoever built the site, who isn't who wrote them.)
    /// </summary>
    internal static async Task<Dictionary<Guid, Annotations.AuthorSummary>> FigmaAuthorsAsync(PinmeldDbContext db, IReadOnlyCollection<Guid> annotationIds, CancellationToken ct)
    {
        if (annotationIds.Count == 0)
        {
            return [];
        }

        var rows = await db.FigmaComments.AsNoTracking()
            .Where(c => annotationIds.Contains(c.AnnotationId) && c.Origin == FigmaComment.FromFigma && c.AuthorName != null)
            .Select(c => new { c.AnnotationId, c.ReplyId, c.AuthorName, c.AuthorAvatarUrl }).ToListAsync(ct);
        var authors = new Dictionary<Guid, Annotations.AuthorSummary>();
        foreach (var row in rows)
        {
            // An id that's no Pinmeld person's, so it's never taken for the reader's own.
            authors[row.ReplyId ?? row.AnnotationId] = new Annotations.AuthorSummary(Guid.Empty, row.AuthorName!, row.AuthorAvatarUrl, $"{row.AuthorName} in Figma");
        }

        return authors;
    }

    private static CommentDesignResponse ToResponse(FigmaDesignRef d) => new(
        d.FrameId, d.FileKey, d.NodeId, d.FrameName, d.Version, d.X, d.Y,
        $"{FileUrl(d.FileKey)}?node-id={Uri.EscapeDataString(d.NodeId.Replace(':', '-'))}", d.FigmaCommentId);

    /// <summary>Whether the caller can see a linked file: they can see its project, and its feature if it's in a restricted one.</summary>
    internal static async Task<bool> CanSeeAsync(AccessService access, FigmaFileLink link, CancellationToken ct) =>
        (await access.CheckCommentAsync(link.ProjectId.AsProduct(), link.FeatureId.AsFeature(), Permission.View, ct)).IsAllowed;

    /// <summary>A linked file, for a project Admin to change.</summary>
    private static async Task<(IResult? Denied, FigmaFileLink? Link)> ManagedLinkAsync(
        Guid projectId, Guid fileId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return (check.Denied!, null);
        }

        var link = await db.FigmaFileLinks.Include(l => l.Frames).SingleOrDefaultAsync(l => l.Id == fileId && l.ProjectId == projectId, ct);
        return link is null ? (TypedResults.NotFound(), null) : (null, link);
    }

    private static async Task<IResult?> FeatureRefusalAsync(PinmeldDbContext db, Guid projectId, Guid? featureId, CancellationToken ct) =>
        featureId is { } id && !await db.ProductFeatures.AnyAsync(f => f.Id == id && f.ProjectId == projectId, ct)
            ? Invalid("featureId", "That feature isn't in this project.")
            : null;

    /// <summary>Runs something that calls Figma, turning what Figma refuses into an answer that says why.</summary>
    private static async Task<IResult> FigmaCallAsync(Func<Task<IResult>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception ex) when (ex is FigmaException or FigmaAccountNeededException)
        {
            return Failed(ex);
        }
    }

    internal static IResult Failed(Exception ex) => ex switch
    {
        FigmaAccountNeededException => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message, type: "figma-account-needed"),
        FigmaException { LowSeat: true } => TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: ex.Message, type: "figma-low-seat"),
        FigmaException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } f => TypedResults.Problem(
            statusCode: StatusCodes.Status429TooManyRequests, title: ex.Message, type: "figma-rate-limited",
            extensions: f.RetryAfter is { } wait ? new Dictionary<string, object?> { ["retryAfterSeconds"] = (int)wait.TotalSeconds } : null),
        FigmaException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden } =>
            TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ex.Message, type: "figma-file-unreachable"),
        _ => TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: ex.Message, type: "figma-failed"),
    };

    private static List<FigmaAvailableFrameResponse> Available(FigmaFileFrames file, FigmaFileLink link) =>
        [.. file.Frames.Select(f => new FigmaAvailableFrameResponse(f.NodeId, f.Name, f.Page, f.Width, f.Height, link.Frames.Any(x => x.NodeId == f.NodeId)))];

    private static FigmaFileResponse ToResponse(FigmaFileLink link) => new(
        link.Id, link.FileKey, link.Name, FileUrl(link.FileKey), link.FeatureId, link.Version, link.LastModified, link.CheckedAt, link.LastError,
        [.. link.Frames.OrderBy(f => f.Position).Select(f => ToResponse(link, f))]);

    internal static FigmaFrameResponse ToResponse(FigmaFileLink link, FigmaFrame frame) => new(
        frame.Id, frame.NodeId, frame.Name, frame.Width, frame.Height, [.. frame.PagePatterns], $"/api/figma/frames/{frame.Id}/image",
        $"{FileUrl(link.FileKey)}?node-id={Uri.EscapeDataString(frame.NodeId.Replace(':', '-'))}", frame.RenderedAt);

    internal static string FileUrl(string fileKey) => $"https://www.figma.com/design/{fileKey}";

    private static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

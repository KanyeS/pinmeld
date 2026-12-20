using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Figma;
using Pinmeld.Domain.Issues;
using Pinmeld.Domain.Projects;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Figma;

/// <summary>
/// The frames that are designs for a page, and comparing comments with them.
/// </summary>
internal static class FigmaDesigns
{
    /// <param name="url">The page's address.</param>
    internal static async Task<IResult> ForPageAsync(Guid projectId, string? url, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (url is not { Length: > 0 and <= 4000 })
        {
            return FigmaFiles.Invalid("url", "Give the page's address.");
        }

        var links = await db.FigmaFileLinks.AsNoTracking().Include(l => l.Frames).Where(l => l.ProjectId == projectId).ToListAsync(ct);
        var featureIds = links.Where(l => l.FeatureId != null).Select(l => l.FeatureId!.Value).Distinct().ToList();
        var featurePatterns = await db.ProductFeatures.AsNoTracking().Where(f => featureIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.UrlPatterns, ct);
        var designs = new List<(int Specificity, FigmaDesignResponse Design)>();
        foreach (var link in links)
        {
            if (!await FigmaFiles.CanSeeAsync(access, link, ct))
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
                    designs.Add((best + (frame.PagePatterns.Count > 0 ? 10_000 : 0), new FigmaDesignResponse(link.Id, link.Name, FigmaFiles.ToResponse(link, frame))));
                }
            }
        }

        return TypedResults.Ok(designs.OrderByDescending(d => d.Specificity).Select(d => d.Design).ToList());
    }

    /// <param name="file">The Figma file's key.</param>
    /// <param name="node">The frame's node id (12:34).</param>
    /// <param name="projectId">The product the doc or board is in, whose linked files are tried first.</param>
    internal static async Task<IResult> FrameAsync(
        Guid orgId, string? file, string? node, Guid? projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (FigmaClient.FileKey(file) is not { } fileKey || !FigmaClient.ValidNodeId(node))
        {
            return FigmaFiles.Invalid("file", "Give a Figma file key and a node id like 12:34.");
        }

        var candidates = await db.FigmaFileLinks.AsNoTracking()
            .Where(l => l.OrganizationId == orgId && l.FileKey == fileKey && l.Frames.Any(f => f.NodeId == node))
            .Include(l => l.Frames.Where(f => f.NodeId == node))
            .ToListAsync(ct);
        foreach (var link in candidates.OrderByDescending(l => l.ProjectId == projectId).ThenBy(l => l.CreatedAt))
        {
            if (await FigmaFiles.CanSeeAsync(access, link, ct))
            {
                return TypedResults.Ok(new FigmaDesignResponse(link.Id, link.Name, FigmaFiles.ToResponse(link, link.Frames[0])));
            }
        }

        // The same answer whether the frame isn't linked or is linked where the caller can't see it.
        return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, type: "figma-frame-unavailable",
            title: "This frame isn't shown in any product you can see. A product Admin can link its file and choose the frame under the product's Settings → Figma.");
    }

    internal static async Task<IResult> ImageAsync(
        Guid frameId, HttpContext http, AccessService access, PinmeldDbContext db, FigmaService figma, IMediaStore store, CurrentUser currentUser, CancellationToken ct)
    {
        var frame = await db.FigmaFrames.SingleOrDefaultAsync(f => f.Id == frameId, ct);
        var link = frame is null ? null : await db.FigmaFileLinks.SingleOrDefaultAsync(l => l.Id == frame.FileLinkId, ct);
        if (link is null || !await FigmaFiles.CanSeeAsync(access, link, ct))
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
                return FigmaFiles.Failed(ex);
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

    internal static async Task<IResult> SetCommentDesignAsync(
        Guid annotationId, SetCommentDesignRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (await CommentContext.AuthorsCommentAsync(annotationId, access, currentUser, db, ct) is { } refused)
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
        if (link is null || link.ProjectId != annotation.ProjectId || !await FigmaFiles.CanSeeAsync(access, link, ct))
        {
            return FigmaFiles.Invalid("frameId", "That frame isn't a design in this comment's product.");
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
        return TypedResults.Ok(CommentDesigns.ToResponse(design));
    }
}

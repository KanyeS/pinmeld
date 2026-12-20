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
/// The Figma files linked to a project.
/// </summary>
internal static class FigmaFiles
{
    internal static async Task<IResult> ListAsync(Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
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

    internal static async Task<IResult> LinkAsync(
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

    internal static async Task<IResult> AvailableAsync(
        Guid projectId, Guid fileId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, FigmaService figma, CancellationToken ct)
    {
        var (denied, link) = await ManagedLinkAsync(projectId, fileId, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        return await FigmaCallAsync(async () => TypedResults.Ok(Available(await figma.AvailableFramesAsync(link!, currentUser.Id!.Value, ct), link!)));
    }

    internal static async Task<IResult> UpdateAsync(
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

    internal static async Task<IResult> UnlinkAsync(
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

    internal static async Task<IResult> CheckAsync(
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

    internal static FigmaFileResponse ToResponse(FigmaFileLink link) => new(
        link.Id, link.FileKey, link.Name, FigmaLinks.File(link.FileKey), link.FeatureId, link.Version, link.LastModified, link.CheckedAt, link.LastError,
        [.. link.Frames.OrderBy(f => f.Position).Select(f => ToResponse(link, f))]);

    internal static FigmaFrameResponse ToResponse(FigmaFileLink link, FigmaFrame frame) => new(
        frame.Id, frame.NodeId, frame.Name, frame.Width, frame.Height, [.. frame.PagePatterns], $"/api/figma/frames/{frame.Id}/image",
        FigmaLinks.Frame(link.FileKey, frame.NodeId), frame.RenderedAt);

    internal static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

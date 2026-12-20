using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Annotations;

/// <summary>
/// The page details and screenshot kept with a comment: reading them, and checking who may add them.
/// </summary>
internal static class CommentContext
{
    /// <summary>
    /// The screenshot's ETag, from when it was taken: a browser whose cached copy has expired gets a 304 (handled by
    /// <c>TypedResults.File</c>) instead of the image again. A new screenshot has a new time.
    /// </summary>
    internal static EntityTagHeaderValue ScreenshotTag(AnnotationScreenshot screenshot) =>
        new($"\"s{screenshot.CreatedAt.Ticks:x}-{screenshot.Bytes.Length:x}\"");

    /// <summary>The page details of each comment, and which have a screenshot.</summary>
    internal static async Task<(Dictionary<Guid, AnnotationContextResponse> Contexts, HashSet<Guid> Screenshots)> ForAsync(
        PinmeldDbContext db, List<Guid> ids, CancellationToken ct)
    {
        var contexts = await db.AnnotationContexts.AsNoTracking().Where(c => ids.Contains(c.AnnotationId)).ToListAsync(ct);
        var screenshots = await db.AnnotationScreenshots.Where(s => ids.Contains(s.AnnotationId)).Select(s => s.AnnotationId).ToListAsync(ct);
        return (contexts.ToDictionary(c => c.AnnotationId, ToResponse), [.. screenshots]);
    }

    internal static AnnotationContextResponse ToResponse(AnnotationContext c) => new(
        c.Browser, c.Os, c.UserAgent, c.ViewportWidth, c.ViewportHeight, c.DevicePixelRatio, c.Selector, c.ElementHtml,
        c.ConsoleEntries(), c.NetworkEntries(), c.CapturedAt, c.Zoom, c.TimeZone, c.UtcOffsetMinutes, c.ScriptNames(), c.IpNetwork, c.IpCountry, c.IpNetworkKind);

    /// <summary>Null if the caller wrote this comment (and may still comment in its project); otherwise the error to return.</summary>
    internal static async Task<IResult?> AuthorsCommentAsync(Guid annotationId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var annotation = await db.Annotations.AsNoTracking().Where(a => a.Id == annotationId && a.DeletedAt == null)
            .Select(a => new { a.ProjectId, a.FeatureId, a.AuthorUserId }).SingleOrDefaultAsync(ct);
        if (annotation is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckCommentAsync(annotation.ProjectId.AsProduct(), annotation.FeatureId.AsFeature(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied;
        }

        return annotation.AuthorUserId == currentUser.Id
            ? null
            : TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only the comment's author can add its screenshot and page details.");
    }

    /// <summary>Each comment's media.</summary>
    internal static async Task<Dictionary<Guid, List<MediaResponse>>> MediaAsync(PinmeldDbContext db, List<Guid> annotationIds, CancellationToken ct) =>
        (await db.AnnotationMedia.AsNoTracking().Where(m => annotationIds.Contains(m.AnnotationId)).OrderBy(m => m.Kind).ToListAsync(ct))
            .GroupBy(m => m.AnnotationId)
            .ToDictionary(g => g.Key, g => g.Select(m => new MediaResponse(m.Kind, m.ContentType, m.Size, m.Width, m.Height)).ToList());
}

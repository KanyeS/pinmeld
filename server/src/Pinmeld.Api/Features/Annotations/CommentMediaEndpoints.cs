using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Annotations;

/// <summary>
/// Large files captured with a comment, kept in the media store: a full-page screenshot (WebP, JPEG or PNG, at most 15 MB)
/// and a recording of the tab (WebM or MP4, at most 40 MB, about a minute).
/// The comment's author adds them; anyone who can see the comment can read them, through the server (never from S3 directly).
/// </summary>
internal static class CommentMediaEndpoints
{
    private static readonly string[] ImageTypes = ["image/webp", "image/jpeg", "image/png"];
    private static readonly string[] VideoTypes = ["video/webm", "video/mp4"];

    public static IEndpointRouteBuilder MapMediaEndpoints(this IEndpointRouteBuilder app)
    {
        var annotations = app.MapGroup("/api/annotations").WithTags("Annotations").RequireAuthorization();
        annotations.MapPut("/{annotationId:guid}/media/{kind}", PutAsync).Produces(StatusCodes.Status204NoContent)
            .WithMetadata(new RequestSizeLimitAttribute(AnnotationMedia.MaxVideoBytes + (1024 * 1024)))
            .NotLoadLimited() // streamed to a temporary file for as long as the upload takes; holding a turn that long would lock others out
            .WithSummary("Add a file to your comment: kind fullpage (a WebP, JPEG or PNG, at most 15 MB), video (WebM or MP4, at most 40 MB), or thumbnail (the video's still, at most 2 MB)");
        annotations.MapGet("/{annotationId:guid}/media/{kind}", GetAsync).WithSummary("A comment's full-page screenshot (fullpage) or recording (video)");
        return app;
    }

    private static string? Allowed(string kind, string type) => kind switch
    {
        MediaKinds.FullPage when ImageTypes.Contains(type) => null,
        MediaKinds.FullPage => "Send a WebP, JPEG or PNG image.",
        MediaKinds.Thumbnail when ImageTypes.Contains(type) => null,
        MediaKinds.Thumbnail => "Send a WebP, JPEG or PNG image.",
        MediaKinds.Video when VideoTypes.Contains(type) => null,
        MediaKinds.Video => "Send a WebM or MP4 video.",
        _ => "Unknown kind of media.",
    };

    private static long MaxBytes(string kind) => kind switch
    {
        MediaKinds.Video => AnnotationMedia.MaxVideoBytes,
        MediaKinds.Thumbnail => AnnotationMedia.MaxThumbnailBytes,
        _ => AnnotationMedia.MaxImageBytes,
    };

    private static async Task<IResult> PutAsync(
        Guid annotationId, string kind, HttpRequest request, int? width, int? height, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        IMediaStore store, Storage.StorageMeter meter, TimeProvider clock, CancellationToken ct)
    {
        if (await CommentContext.AuthorsCommentAsync(annotationId, access, currentUser, db, ct) is { } denied)
        {
            return denied;
        }

        var owner = await db.Annotations.AsNoTracking().Where(a => a.Id == annotationId).Select(a => new { a.OrganizationId, a.ProjectId }).SingleAsync(ct);
        if (await meter.RefusalAsync(owner.OrganizationId, request.ContentLength ?? 0, ct) is { } full)
        {
            return StorageMeter.Full(full);
        }

        var type = request.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? "";
        if (Allowed(kind, type) is { } refused)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: refused);
        }

        var max = MaxBytes(kind);
        if (request.ContentLength > max)
        {
            return TooLarge(max);
        }

        // Into a temporary file first: checked whole before it's stored, and never held in memory.
        var temp = Path.GetTempFileName();
        try
        {
            long size;
            await using (var file = new FileStream(temp, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await request.Body.ReadAsync(buffer, ct)) > 0)
                {
                    if (file.Length + read > max)
                    {
                        return TooLarge(max);
                    }

                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                }

                size = file.Length;
                file.Position = 0;
                var head = new byte[16];
                var got = await file.ReadAsync(head, ct);
                if (!MediaFiles.LooksLike(type, head[..got]))
                {
                    return TypedResults.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: kind == MediaKinds.Video ? "That isn't a valid video." : "That isn't a valid image.");
                }

                if (request.ContentLength is null && await meter.RefusalAsync(owner.OrganizationId, size, ct) is { } nowFull)
                {
                    return StorageMeter.Full(nowFull);
                }

                file.Position = 0;
                var key = $"{annotationId}/{kind}-{Guid.CreateVersion7()}.{MediaFiles.Extension(type)}";
                await store.PutAsync(key, file, type, ct);
                var now = clock.GetUtcNow().UtcDateTime;
                db.StoredObjects.Add(new Domain.Storage.StoredObject
                {
                    StorageKey = key, Kind = Domain.Storage.StoredObjectKinds.ForComment(kind), Size = size, ContentType = type,
                    OrganizationId = owner.OrganizationId, ProjectId = owner.ProjectId, AnnotationId = annotationId, UploadedByUserId = currentUser.Id, CreatedAt = now,
                });

                var media = await db.AnnotationMedia.SingleOrDefaultAsync(m => m.AnnotationId == annotationId && m.Kind == kind, ct);
                var old = media?.StorageKey;
                if (media is null)
                {
                    media = new AnnotationMedia { AnnotationId = annotationId, Kind = kind, ContentType = type, StorageKey = key };
                    db.AnnotationMedia.Add(media);
                }

                media.ContentType = type;
                media.StorageKey = key;
                media.Size = size;
                media.Width = Math.Clamp(width ?? 0, 0, 100_000);
                media.Height = Math.Clamp(height ?? 0, 0, 100_000);
                media.CreatedAt = now;
                if (old is not null)
                {
                    await db.StoredObjects.Where(o => o.StorageKey == old).ExecuteDeleteAsync(ct);
                }

                await db.SaveChangesAsync(ct);
                meter.Added(owner.OrganizationId, size);
                if (old is not null)
                {
                    await store.DeleteAsync(old, ct);
                    meter.Invalidate();
                }
            }

            return TypedResults.NoContent();
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private static async Task<IResult> GetAsync(
        Guid annotationId, string kind, HttpContext http, AccessService access, PinmeldDbContext db, IMediaStore store, CancellationToken ct)
    {
        var owner = await db.Annotations.Where(a => a.Id == annotationId && a.DeletedAt == null).Select(a => new { a.ProjectId, a.FeatureId }).SingleOrDefaultAsync(ct);
        if (owner is null)
        {
            return TypedResults.NotFound();
        }

        var projectId = owner.ProjectId;
        var check = await access.CheckCommentAsync(owner.ProjectId.AsProduct(), owner.FeatureId.AsFeature(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var media = await db.AnnotationMedia.AsNoTracking().SingleOrDefaultAsync(m => m.AnnotationId == annotationId && m.Kind == kind, ct);
        if (media is null)
        {
            return TypedResults.NotFound();
        }

        http.Response.Headers.CacheControl = "private, max-age=86400";
        return await MediaFiles.SendAsync(http, store, media, ct);
    }

    private static IResult TooLarge(long max) =>
        TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: $"That can be at most {max / (1024 * 1024)} MB.");
}

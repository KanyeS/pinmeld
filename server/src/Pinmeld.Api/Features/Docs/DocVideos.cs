using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Docs;

/// <summary>
/// Videos uploaded to docs: storing and sending them.
/// </summary>
internal static partial class DocVideos
{
    public const long MaxBytes = 100L * 1024 * 1024;

    private static readonly Dictionary<string, string> Types = new(StringComparer.Ordinal) { ["video/webm"] = "webm", ["video/mp4"] = "mp4" };

    /// <summary>A video's id: a new id and the file type, e.g. <c>0193…e1.webm</c>.</summary>
    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\\.(webm|mp4)$")]
    internal static partial Regex VideoId();

    internal static string Key(Guid docId, string videoId) => $"docs/{docId:N}/videos/{videoId}";

    /// <summary>The start of every video address in a doc's text, to point a copy's at its own.</summary>
    internal static string UrlPrefix(Guid docId) => $"/api/docs/{docId}/videos/";

    /// <summary>A ticket for adding a video to the doc from a terminal, as the caller (Commenter and above).</summary>
    internal static async Task<DocVideoUploadTicket> TicketAsync(
        Guid docId, string extension, HttpRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocVideoUploadTokens tokens,
        Demo.DemoPolicy demo, CancellationToken ct)
    {
        // The upload itself carries no sign-in, so the demo's limits are checked here.
        if (demo.Enabled && await Demo.DemoCaller.LimitedUserAsync(request.HttpContext, db, ct) is not null)
        {
            throw new ModelContextProtocol.McpException(Demo.DemoPolicy.UploadsRefused);
        }

        var type = Types.SingleOrDefault(t => t.Value == extension).Key
            ?? throw new ModelContextProtocol.McpException("Docs take webm and mp4 videos. Convert others first, for example with ffmpeg.");
        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            throw new ModelContextProtocol.McpException((check.Denied as IStatusCodeHttpResult)?.StatusCode == StatusCodes.Status404NotFound
                ? "That doc doesn't exist, or you can't see it."
                : "You can't add videos to this doc: it needs Commenter or above.");
        }

        if (!await db.Docs.AnyAsync(d => d.Id == docId && d.Kind == DocKinds.Doc && d.DeletedAt == null, ct))
        {
            throw new ModelContextProtocol.McpException("Only docs take videos, not boards, kanbans or sites.");
        }

        var (token, expires) = tokens.Issue(docId, currentUser.Id!.Value);
        var url = $"{Auth.McpResource.Origin(request)}/api/docs/videos/uploads";
        var command = $"curl --fail-with-body -sS -X POST -H 'Content-Type: {type}' -H '{UploadTokens.Header}: {token}' --data-binary @video.{extension} '{url}'";
        return new DocVideoUploadTicket(url, token, expires, command);
    }

    internal static async Task<IResult> UploadAsync(
        Guid docId, HttpRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IMediaStore store, StorageMeter meter,
        TimeProvider clock, CancellationToken ct)
    {
        // Editing a doc's text is Commenter and above, as in the docs hub.
        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.Comment, ct);
        return check.IsAllowed ? await ReceiveAsync(docId, currentUser.Id!.Value, request, db, store, meter, clock, ct) : check.Denied!;
    }

    internal static async Task<IResult> TokenUploadAsync(
        HttpRequest request, DocVideoUploadTokens tokens, PinmeldDbContext db, IMediaStore store, StorageMeter meter, TimeProvider clock, CancellationToken ct)
    {
        if (tokens.Read(request.Headers[UploadTokens.Header]) is not var (docId, userId))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized,
                title: "That upload token isn't valid or has expired. Ask for a new one (get_doc_video_upload_url).");
        }

        // Checked again now: the person may have lost access since the token was made.
        if (await DocAccess.RoleAsync(db, userId, docId, includeDeleted: false, ct) is not { } access)
        {
            return TypedResults.NotFound();
        }

        return access.Role.Grants(Permission.Comment)
            ? await ReceiveAsync(docId, userId, request, db, store, meter, clock, ct)
            : TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "You can no longer edit this doc.");
    }

    /// <summary>Checks and keeps the video in the request's body. The caller has checked that the person may edit the doc.</summary>
    private static async Task<IResult> ReceiveAsync(
        Guid docId, Guid userId, HttpRequest request, PinmeldDbContext db, IMediaStore store, StorageMeter meter, TimeProvider clock, CancellationToken ct)
    {
        var doc = await db.Docs.AsNoTracking().Where(d => d.Id == docId && d.DeletedAt == null).Select(d => new { d.OrganizationId, d.Kind }).SingleOrDefaultAsync(ct);
        if (doc is null)
        {
            return TypedResults.NotFound();
        }

        if (doc.Kind != DocKinds.Doc)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Only docs take videos this way.");
        }

        var type = request.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? "";
        if (!Types.TryGetValue(type, out var extension))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "Add a WebM or MP4 video.");
        }

        if (request.ContentLength > MaxBytes)
        {
            return TooLarge();
        }

        if (await meter.RefusalAsync(doc.OrganizationId, request.ContentLength ?? 0, ct) is { } full)
        {
            return StorageMeter.Full(full);
        }

        // Into a temporary file first: checked whole before it's stored, and never held in memory.
        await using var file = TempFile();
        var buffer = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (file.Length + read > MaxBytes)
            {
                return TooLarge();
            }

            await file.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        var size = file.Length;
        file.Position = 0;
        var head = new byte[16];
        var got = await file.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
        if (!MediaFiles.LooksLike(type, head[..got]))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "That isn't a valid WebM or MP4 video.");
        }

        if (request.ContentLength is null && await meter.RefusalAsync(doc.OrganizationId, size, ct) is { } nowFull)
        {
            return StorageMeter.Full(nowFull);
        }

        var id = $"{Guid.CreateVersion7()}.{extension}";
        file.Position = 0;
        await store.PutAsync(Key(docId, id), file, type, ct);
        db.StoredObjects.Add(new StoredObject
        {
            StorageKey = Key(docId, id), Kind = StoredObjectKinds.DocVideo, Size = size, ContentType = type,
            OrganizationId = doc.OrganizationId, DocId = docId, UploadedByUserId = userId, CreatedAt = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync(ct);
        meter.Added(doc.OrganizationId, size);
        var url = UrlPrefix(docId) + id;
        return TypedResults.Created(url, new DocVideoResponse(id, url, $"![[video:{url}]]"));
    }

    internal static async Task<IResult> GetAsync(
        Guid docId, string videoId, HttpContext http, AccessService access, PinmeldDbContext db, IMediaStore store, CancellationToken ct)
    {
        // Readable in history and in the trash too, as the doc's text is.
        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.View, ct, includeDeleted: true);
        return check.IsAllowed ? await SendAsync(http, db, store, docId, videoId, ct) : check.Denied!;
    }

    /// <summary>Passes a doc's video on, whole or in part. The caller has checked that the person may read the doc.</summary>
    internal static async Task<IResult> SendAsync(HttpContext http, PinmeldDbContext db, IMediaStore store, Guid docId, string videoId, CancellationToken ct)
    {
        if (!VideoId().IsMatch(videoId))
        {
            return TypedResults.NotFound();
        }

        var key = Key(docId, videoId);
        var stored = await db.StoredObjects.AsNoTracking().Where(o => o.StorageKey == key).Select(o => new { o.ContentType, o.Size }).SingleOrDefaultAsync(ct);
        if (stored is null)
        {
            return TypedResults.NotFound();
        }

        http.Response.Headers.CacheControl = "private, max-age=86400";
        return await MediaFiles.SendAsync(http, store, key, stored.ContentType, stored.Size, ct);
    }

    /// <summary>A temporary file that's deleted when it's closed.</summary>
    internal static FileStream TempFile() =>
        new(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

    private static IResult TooLarge() =>
        TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: $"Videos can be at most {MaxBytes / (1024 * 1024)} MB.");
}

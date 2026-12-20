using System.Text.RegularExpressions;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Docs;

/// <param name="Id">The picture's id in the doc.</param>
/// <param name="Url">Its address, for the doc's Markdown: <c>![alt](url)</c>.</param>
public sealed record DocPictureResponse(string Id, string Url);

/// <summary>
/// Pictures in docs: pasted, dropped or imported, kept in the media store like a board's, and put in the text as
/// <c>![alt](/api/docs/{docId}/pictures/{id})</c>. Before these, a picture could only go in as a data: URL in the text itself,
/// which every edit, history entry and backup then carried. A picture belongs to its doc: anyone who can read the doc sees
/// it, and anyone who can edit it adds them. A copy of the doc gets its own (see <see cref="DocCopyEndpoints"/>).
/// </summary>
internal static partial class DocPictureEndpoints
{
    public static IEndpointRouteBuilder MapDocPictureEndpoints(this IEndpointRouteBuilder app)
    {
        var docs = app.MapGroup("/api/docs").WithTags("Docs").RequireAuthorization();
        docs.MapPost("/{docId:guid}/pictures", UploadAsync).Produces<DocPictureResponse>(StatusCodes.Status201Created)
            .WithMetadata(new RequestSizeLimitAttribute(BoardEndpoints.MaxImageBytes + (64 * 1024)))
            .WithSummary("Add a picture to a doc you can edit: PNG, JPEG, WebP or GIF, at most 10 MB, sent as the body. Put the url it returns in the text as ![alt](url)");
        docs.MapGet("/{docId:guid}/pictures/{pictureId}", GetAsync).WithSummary("A picture in a doc");
        return app;
    }

    /// <summary>A picture's id: a new id and the file type, e.g. <c>0193…e1.webp</c>.</summary>
    [GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\\.(png|jpg|webp|gif)$")]
    internal static partial Regex PictureId();

    internal static string Key(Guid docId, string pictureId) => $"docs/{docId:N}/{pictureId}";

    internal static string Url(Guid docId, string pictureId) => $"/api/docs/{docId}/pictures/{pictureId}";

    /// <summary>The start of every picture address in a doc's text, to find them (and to point a copy's at its own).</summary>
    internal static string UrlPrefix(Guid docId) => $"/api/docs/{docId}/pictures/";

    private static async Task<IResult> UploadAsync(
        Guid docId, HttpRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IMediaStore store, Storage.StorageMeter meter,
        TimeProvider clock, CancellationToken ct)
    {
        var doc = await db.Docs.AsNoTracking().Where(d => d.Id == docId && d.DeletedAt == null).Select(d => new { d.OrganizationId, d.Kind }).SingleOrDefaultAsync(ct);
        if (doc is null)
        {
            return TypedResults.NotFound();
        }

        // Editing a doc's text is Commenter and above, as in the docs hub.
        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (doc.Kind != DocKinds.Doc)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Only docs take pictures this way.");
        }

        if (await meter.RefusalAsync(doc.OrganizationId, request.ContentLength ?? 0, ct) is { } full)
        {
            return StorageMeter.Full(full);
        }

        var type = request.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? "";
        if (!BoardEndpoints.ImageTypes.TryGetValue(type, out var extension))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "Add a PNG, JPEG, WebP or GIF picture.");
        }

        if (request.ContentLength > BoardEndpoints.MaxImageBytes)
        {
            return TooLarge();
        }

        // Read whole (at most 10 MB) and checked before it's stored.
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > BoardEndpoints.MaxImageBytes)
            {
                return TooLarge();
            }

            buffer.Write(chunk, 0, read);
        }

        var head = buffer.GetBuffer().AsSpan(0, (int)Math.Min(16, buffer.Length)).ToArray();
        if (!MediaFiles.LooksLike(type, head))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "That isn't a valid picture.");
        }

        if (request.ContentLength is null && await meter.RefusalAsync(doc.OrganizationId, buffer.Length, ct) is { } nowFull)
        {
            return StorageMeter.Full(nowFull);
        }

        var id = $"{Guid.CreateVersion7()}.{extension}";
        buffer.Position = 0;
        await store.PutAsync(Key(docId, id), buffer, type, ct);
        db.StoredObjects.Add(new StoredObject
        {
            StorageKey = Key(docId, id), Kind = StoredObjectKinds.DocImage, Size = buffer.Length, ContentType = type,
            OrganizationId = doc.OrganizationId, DocId = docId, UploadedByUserId = currentUser.Id, CreatedAt = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync(ct);
        meter.Added(doc.OrganizationId, buffer.Length);
        return TypedResults.Created(Url(docId, id), new DocPictureResponse(id, Url(docId, id)));
    }

    private static async Task<IResult> GetAsync(
        Guid docId, string pictureId, HttpContext http, AccessService access, IMediaStore store, CancellationToken ct)
    {
        if (!PictureId().IsMatch(pictureId))
        {
            return TypedResults.NotFound();
        }

        // Readable in history and in the trash too, as the doc's text is.
        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.View, ct, includeDeleted: true);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        return await SendAsync(http, store, docId, pictureId, "private", ct);
    }

    /// <summary>
    /// Passes a picture on. Its id never names another picture, so it's kept for a year; and a browser that still has it
    /// (If-None-Match) gets a 304 before the store is asked. Never run as a page: nosniff, and a sandbox.
    /// </summary>
    internal static async Task<IResult> SendAsync(HttpContext http, IMediaStore store, Guid docId, string pictureId, string cacheability, CancellationToken ct)
    {
        var headers = http.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        headers.CacheControl = $"{cacheability}, max-age=31536000, immutable";
        var etag = $"\"{Path.GetFileNameWithoutExtension(pictureId)}\"";
        headers.ETag = etag;
        if (MediaFiles.Matches(http.Request, etag))
        {
            return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        }

        var file = await store.GetAsync(Key(docId, pictureId), null, null, ct);
        if (file is null || !BoardEndpoints.ImageTypes.ContainsKey(file.ContentType))
        {
            if (file is not null)
            {
                await file.DisposeAsync();
            }

            headers.CacheControl = "no-store";
            headers.Remove("ETag");
            return TypedResults.NotFound();
        }

        http.Response.RegisterForDisposeAsync(file);
        return TypedResults.Stream(file.Content, file.ContentType);
    }

    private static IResult TooLarge() =>
        TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Pictures can be at most 10 MB.");
}

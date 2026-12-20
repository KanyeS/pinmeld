using System.Net.Http.Headers;
using System.Security.Cryptography;
using Pinmeld.Domain.Annotations;

namespace Pinmeld.Api.Features.Media;

/// <summary>
/// What every kind of stored file needs, whichever feature it belongs to: checking that a file is what it says it is, naming
/// it, and sending it to a browser.
/// </summary>
internal static class MediaFiles
{
    /// <summary>A new public token: 32 random bytes, as base64url.</summary>
    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The file's extension for a content type, for addresses trackers recognise as images.</summary>
    public static string Extension(string contentType) => contentType switch
    {
        "image/jpeg" => "jpg",
        "image/webp" => "webp",
        "video/webm" => "webm",
        "video/mp4" => "mp4",
        _ => "png",
    };

    /// <summary>Whether the file starts the way its type says: an image's signature, WebM's EBML header, or MP4's ftyp box.</summary>
    public static bool LooksLike(string type, byte[] head) => type switch
    {
        "image/png" => head.Length > 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47,
        "image/jpeg" => head.Length > 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF,
        "image/webp" => head.Length > 12 && head[0] == 'R' && head[1] == 'I' && head[2] == 'F' && head[3] == 'F' && head[8] == 'W' && head[9] == 'E' && head[10] == 'B' && head[11] == 'P',
        "image/gif" => head.Length >= 6 && head[0] == 'G' && head[1] == 'I' && head[2] == 'F' && head[3] == '8',
        "video/webm" => head.Length >= 4 && head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3,
        "video/mp4" => head.Length >= 8 && head[4] == 'f' && head[5] == 't' && head[6] == 'y' && head[7] == 'p',
        _ => false,
    };

    /// <summary>
    /// The file's ETag. A stored file never changes (a new one gets a new key), so its key names its bytes: a browser
    /// whose cached copy has expired asks with it, and gets a 304 and no bytes instead of the file again.
    /// </summary>
    public static string ETag(string storageKey) => $"\"{Path.GetFileNameWithoutExtension(storageKey)}\"";

    /// <summary>Whether the request's <c>If-None-Match</c> names <paramref name="etag"/> (or is <c>*</c>).</summary>
    public static bool Matches(HttpRequest request, string etag) =>
        request.Headers.IfNoneMatch.Any(value => value is not null && value.Split(',').Select(t => t.Trim()).Any(t => t == "*" || t == etag || t == "W/" + etag));

    /// <summary>
    /// Passes a stored file on: the whole of it, or the part a <c>Range</c> header asks for (so videos can be skipped through).
    /// A browser that already has it gets a 304, before anything is read from the store.
    /// Never run as a page: nosniff, and a sandbox.
    /// </summary>
    public static Task<IResult> SendAsync(HttpContext http, IMediaStore store, AnnotationMedia media, CancellationToken ct) =>
        SendAsync(http, store, media.StorageKey, media.ContentType, media.Size, ct);

    /// <summary>As above, for any stored file: its key, type and size.</summary>
    public static async Task<IResult> SendAsync(HttpContext http, IMediaStore store, string storageKey, string contentType, long size, CancellationToken ct)
    {
        var headers = http.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        headers.AcceptRanges = "bytes";
        var etag = ETag(storageKey);
        headers.ETag = etag;
        if (Matches(http.Request, etag))
        {
            return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        }

        // A range against a copy the browser kept (If-Range) only applies if that copy is still this file.
        var ifRange = http.Request.Headers.IfRange.ToString();
        var rangeApplies = ifRange.Length == 0 || ifRange == etag;

        long? from = null, to = null;
        if (rangeApplies && RangeHeaderValue.TryParse(http.Request.Headers.Range.ToString(), out var range) && range.Unit == "bytes" && range.Ranges.Count == 1)
        {
            var part = range.Ranges.First();
            if (part.From is { } start && start < size)
            {
                from = start;
                to = part.To is { } end ? Math.Min(end, size - 1) : size - 1;
            }
            else if (part.From is null && part.To is { } suffix && suffix > 0)
            {
                from = Math.Max(0, size - suffix);
                to = size - 1;
            }
            else
            {
                headers.ContentRange = $"bytes */{size}";
                return TypedResults.StatusCode(StatusCodes.Status416RangeNotSatisfiable);
            }
        }

        var file = await store.GetAsync(storageKey, from, to, ct);
        if (file is null)
        {
            return TypedResults.NotFound();
        }

        http.Response.RegisterForDisposeAsync(file);
        if (from is { } a && to is { } b)
        {
            http.Response.StatusCode = StatusCodes.Status206PartialContent;
            headers.ContentRange = $"bytes {a}-{b}/{size}";
            http.Response.ContentLength = b - a + 1;
            http.Response.ContentType = contentType;
            await file.Content.CopyToAsync(http.Response.Body, ct);
            return TypedResults.Empty;
        }

        return TypedResults.Stream(file.Content, contentType);
    }
}

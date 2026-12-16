using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.SiteMaps;

/// <param name="TakeScreenshots">Whether runs take a full-page screenshot of each page.</param>
/// <param name="Hide">
/// CSS selectors of things to hide from the screenshots, replacing the map's list; left out, the list stays as it is.
/// Cookie banners, chat bubbles and dialogs are hidden without being listed.
/// </param>
public sealed record SetSiteMapScreenshotsRequest(bool TakeScreenshots, IReadOnlyList<string>? Hide = null);

/// <summary>A page's full-page screenshot: its size in pixels. Read it at <c>/api/docs/{docId}/sitemap/runs/{runId}/screenshot?url=</c>.</summary>
public sealed record SiteMapScreenshotResponse(int Width, int Height);

/// <summary>
/// Full-page screenshots of a site map's pages, when the map has <see cref="SiteMap.TakeScreenshots"/> on. Whoever crawls
/// (the extension, or the server's crawler) sends each page's screenshot after the page itself. They're files in the media
/// store, counted as the organisation's storage, and only the latest finished run's are kept: when a run finishes, the
/// map's other screenshots are deleted (see <see cref="DropOlderAsync"/>).
/// </summary>
internal static class SiteMapScreenshots
{
    public const long MaxBytes = 10 * 1024 * 1024;
    private static readonly Dictionary<string, string> Types = new() { ["image/webp"] = "webp", ["image/jpeg"] = "jpg", ["image/png"] = "png" };

    public static void Map(RouteGroupBuilder maps, RouteGroupBuilder crawler)
    {
        maps.MapPut("/screenshots", SetAsync).Produces<SetSiteMapScreenshotsRequest>()
            .WithSummary("Turn full-page screenshots of the map's pages on or off for its next runs (Commenter and above)");
        maps.MapPut("/runs/{runId:guid}/screenshot", PutAsync).Produces(StatusCodes.Status204NoContent)
            .WithMetadata(new RequestSizeLimitAttribute(MaxBytes + (64 * 1024)))
            .WithSummary("Add a page's full-page screenshot to a running run (only the person who started it): ?url= the page, the image as the body");
        maps.MapGet("/runs/{runId:guid}/screenshot", GetAsync).WithSummary("A page's full-page screenshot: ?url= the page");
        crawler.MapPut("/runs/{runId:guid}/screenshot", CrawlerPutAsync).Produces(StatusCodes.Status204NoContent)
            .WithMetadata(new RequestSizeLimitAttribute(MaxBytes + (64 * 1024)))
            .WithSummary("The crawler sends a page's full-page screenshot, after the page");
    }

    private static async Task<IResult> SetAsync(
        Guid docId, SetSiteMapScreenshotsRequest request, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, HttpContext http, CancellationToken ct)
    {
        var (_, denied) = await SiteMapEndpoints.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (demo.Enabled && await Demo.DemoCaller.LimitedUserAsync(http, db, ct) is not null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The demo's maps can't be changed.");
        }

        var map = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        map.TakeScreenshots = request.TakeScreenshots;
        if (request.Hide is { } hide)
        {
            var list = hide.Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            if (list.Count > SiteMap.MaxHideSelectors || list.Any(s => s.Length > SiteMap.MaxHideSelectorLength))
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                    title: $"A map hides at most {SiteMap.MaxHideSelectors} selectors, each at most {SiteMap.MaxHideSelectorLength} characters.");
            }

            map.ScreenshotHide = System.Text.Json.JsonSerializer.Serialize(list);
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new SetSiteMapScreenshotsRequest(map.TakeScreenshots, SiteMapEndpoints.Read<string>(map.ScreenshotHide)));
    }

    private static async Task<IResult> PutAsync(
        Guid docId, Guid runId, string url, int? width, int? height, HttpRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        IMediaStore store, Storage.StorageMeter meter, TimeProvider clock, CancellationToken ct)
    {
        var (run, denied) = await SiteMapEndpoints.RunOfOwnAsync(docId, runId, access, currentUser, db, ct);
        return denied ?? await StoreAsync(run!, url, width, height, request, currentUser.Id, db, store, meter, clock, ct);
    }

    private static async Task<IResult> CrawlerPutAsync(
        Guid runId, string url, int? width, int? height, HttpRequest request, PinmeldDbContext db, IMediaStore store, Storage.StorageMeter meter,
        TimeProvider clock, CancellationToken ct)
    {
        var run = await db.SiteMapRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.OnServer, ct);
        if (run is null)
        {
            return TypedResults.NotFound();
        }

        return run.Status == SiteMapRunStatuses.Running
            ? await StoreAsync(run, url, width, height, request, run.StartedByUserId, db, store, meter, clock, ct)
            : TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "That run has finished.");
    }

    /// <summary>Keeps the screenshot of a page the run has already sent, in place of any it had.</summary>
    private static async Task<IResult> StoreAsync(
        SiteMapRun run, string url, int? width, int? height, HttpRequest request, Guid? userId, PinmeldDbContext db, IMediaStore store,
        Storage.StorageMeter meter, TimeProvider clock, CancellationToken ct)
    {
        if (!run.Screenshots)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This run doesn't take screenshots.");
        }

        var key = SiteMapEndpoints.ParseUrl(url) is { } parsed ? SiteMapEndpoints.Clean(parsed) : null;
        var page = key is null ? null : await db.SiteMapPages.SingleOrDefaultAsync(p => p.RunId == run.Id && p.Url == key, ct);
        if (page is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "Send the page before its screenshot.");
        }

        var type = request.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? "";
        if (!Types.TryGetValue(type, out var extension))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "Send a WebP, JPEG or PNG image.");
        }

        var orgId = await db.SiteMaps.AsNoTracking().Where(m => m.DocId == run.DocId).Select(m => m.OrganizationId).SingleAsync(ct);
        if (request.ContentLength > MaxBytes)
        {
            return TooLarge();
        }

        if (await meter.RefusalAsync(orgId, request.ContentLength ?? 0, ct) is { } full)
        {
            return Storage.StorageEndpoints.Full(full);
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                return TooLarge();
            }

            buffer.Write(chunk, 0, read);
        }

        if (!Annotations.ContextEndpoints.LooksLike(type, buffer.GetBuffer().AsSpan(0, (int)Math.Min(16, buffer.Length)).ToArray()))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "That isn't a valid image.");
        }

        if (request.ContentLength is null && await meter.RefusalAsync(orgId, buffer.Length, ct) is { } nowFull)
        {
            return Storage.StorageEndpoints.Full(nowFull);
        }

        var storageKey = $"sitemaps/{run.DocId:N}/{run.Id:N}/{Guid.CreateVersion7()}.{extension}";
        buffer.Position = 0;
        await store.PutAsync(storageKey, buffer, type, ct);
        var old = page.ScreenshotKey;
        page.ScreenshotKey = storageKey;
        page.ScreenshotWidth = Math.Clamp(width ?? 0, 0, 100_000);
        page.ScreenshotHeight = Math.Clamp(height ?? 0, 0, 100_000);
        db.StoredObjects.Add(new StoredObject
        {
            StorageKey = storageKey, Kind = StoredObjectKinds.SiteMapScreenshot, Size = buffer.Length, ContentType = type,
            OrganizationId = orgId, DocId = run.DocId, UploadedByUserId = userId, CreatedAt = clock.GetUtcNow().UtcDateTime,
        });
        if (old is not null)
        {
            await db.StoredObjects.Where(o => o.StorageKey == old).ExecuteDeleteAsync(ct);
        }

        await db.SaveChangesAsync(ct);
        meter.Added(orgId, buffer.Length);
        if (old is not null)
        {
            await store.DeleteAsync(old, ct);
            meter.Invalidate();
        }

        return TypedResults.NoContent();
    }

    private static async Task<IResult> GetAsync(
        Guid docId, Guid runId, string url, HttpContext http, AccessService access, PinmeldDbContext db, IMediaStore store, CancellationToken ct)
    {
        var (_, denied) = await SiteMapEndpoints.MapAsync(docId, Permission.View, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var shot = await db.SiteMapPages.AsNoTracking().Where(p => p.RunId == runId && p.DocId == docId && p.Url == url && p.ScreenshotKey != null)
            .Select(p => new { p.ScreenshotKey }).SingleOrDefaultAsync(ct);
        var stored = shot is null ? null : await db.StoredObjects.AsNoTracking().SingleOrDefaultAsync(o => o.StorageKey == shot.ScreenshotKey, ct);
        if (stored is null)
        {
            return TypedResults.NotFound();
        }

        // The address stays the same if a page's screenshot is replaced while its run goes on: kept a day, then asked again.
        http.Response.Headers.CacheControl = "private, max-age=86400";
        return await MediaEndpoints.SendAsync(http, store, stored.StorageKey, stored.ContentType, stored.Size, ct);
    }

    /// <summary>
    /// Deletes the map's screenshots but those of <paramref name="keepRunId"/> (and of runs still going): only the latest
    /// finished run's are kept. Also catches any whose page went with an older run.
    /// </summary>
    internal static async Task DropOlderAsync(Guid docId, Guid keepRunId, PinmeldDbContext db, IMediaStore store, Storage.StorageMeter meter, CancellationToken ct)
    {
        var keep = await db.SiteMapPages.AsNoTracking()
            .Where(p => p.DocId == docId && p.ScreenshotKey != null
                && (p.RunId == keepRunId || db.SiteMapRuns.Any(r => r.Id == p.RunId && r.Status == SiteMapRunStatuses.Running)))
            .Select(p => p.ScreenshotKey!).ToListAsync(ct);
        var keepSet = keep.ToHashSet(StringComparer.Ordinal);
        var drop = (await db.StoredObjects.AsNoTracking().Where(o => o.DocId == docId && o.Kind == StoredObjectKinds.SiteMapScreenshot)
            .Select(o => o.StorageKey).ToListAsync(ct)).Where(k => !keepSet.Contains(k)).ToList();
        if (drop.Count == 0)
        {
            return;
        }

        foreach (var batch in drop.Chunk(500))
        {
            await db.SiteMapPages.Where(p => p.DocId == docId && batch.Contains(p.ScreenshotKey!))
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.ScreenshotKey, (string?)null), ct);
            await db.StoredObjects.Where(o => batch.Contains(o.StorageKey)).ExecuteDeleteAsync(ct);
        }

        foreach (var key in drop)
        {
            await store.DeleteAsync(key, ct);
        }

        meter.Invalidate();
    }

    private static IResult TooLarge() =>
        TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Screenshots can be at most 10 MB.");
}

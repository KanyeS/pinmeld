using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Sites;

/// <summary>
/// Serves hosted sites' files at <c>/sites/{slug}/</c>, in their sandbox (see <see cref="SitePolicy"/>).
/// </summary>
internal static partial class SiteServing
{
    [GeneratedRegex("^[0-9a-f]{32}$")]
    internal static partial Regex Slug();

    /* ------------------------------------------------------------------ serving the site */

    internal static async Task<IResult> ServeAsync(
        string slug, string? path, HttpContext http, AccessService access, PinmeldDbContext db, IMediaStore store, CancellationToken ct)
    {
        var origin = McpResource.Origin(http.Request);
        var headers = http.Response.Headers;
        // On every answer, the 404s too: anything served from here is a sandboxed page that can only reach its own folder.
        headers.ContentSecurityPolicy = SitePolicy.Csp(origin, Slug().IsMatch(slug) ? slug : "none", []);
        headers.XContentTypeOptions = "nosniff";
        headers["Cross-Origin-Resource-Policy"] = "cross-origin"; // loaded by its own (opaque-origin) page
        headers.AccessControlAllowOrigin = "*"; // module scripts from an opaque origin are CORS requests; never with credentials
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Robots-Tag"] = "noindex, nofollow";
        headers.CacheControl = "no-cache"; // a new version replaces files at the same addresses

        // A site may not install a service worker (its sandbox can't anyway): never serve a worker script.
        if (http.Request.Headers.ContainsKey("Service-Worker"))
        {
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (!Slug().IsMatch(slug))
        {
            return TypedResults.NotFound();
        }

        // /sites/{slug} without its slash: sent to the folder, so the page's relative paths resolve inside it.
        if (string.IsNullOrEmpty(path) && !(http.Request.Path.Value ?? "").EndsWith('/'))
        {
            return TypedResults.Redirect($"{http.Request.PathBase}{HostedSite.PathOf(slug)}");
        }

        var site = await db.HostedSites.AsNoTracking()
            .Where(s => s.Slug == slug && s.LiveVersion != null && db.Docs.Any(d => d.Id == s.DocId && d.DeletedAt == null && d.Kind == DocKinds.Site))
            .Select(s => new { s.DocId, s.LiveVersion }).SingleOrDefaultAsync(ct);
        var version = site is null ? null : await db.SiteVersions.AsNoTracking()
            .Where(v => v.DocId == site.DocId && v.Number == site.LiveVersion && v.ScanStatus != SiteScanStatuses.Blocked)
            .Select(v => new { v.Number, v.Entry, v.ExternalHosts }).SingleOrDefaultAsync(ct);
        if (site is null || version is null)
        {
            return TypedResults.NotFound();
        }

        headers.ContentSecurityPolicy = SitePolicy.Csp(origin, slug, JsonSerializer.Deserialize<List<string>>(version.ExternalHosts) ?? []);
        path ??= ""; // already decoded by routing
        if (path.Length == 0 || path.EndsWith('/'))
        {
            path += version.Entry;
        }

        if (!SiteArchive.IsSafePath(path) || SiteArchive.IsHidden(path) || path.Length > SiteArchive.MaxPathLength)
        {
            return TypedResults.NotFound();
        }

        // A version's files never change, so a file the browser already has from the live version is answered from here,
        // without reading the store. Pages never get a tag: they're always fresh (and behind the warning).
        var tag = $"\"v{version.Number}\"";
        if (http.Request.Headers.IfNoneMatch.ToString() == tag)
        {
            headers.ETag = tag;
            headers.CacheControl = Hashed(path) ? ImmutableCache : "no-cache";
            return TypedResults.StatusCode(StatusCodes.Status304NotModified);
        }

        // The file; else a folder's index.html or a page without its .html (static exports); else, for an address with no
        // file type, the entry page (single-page apps route in the browser).
        var file = await store.GetAsync(SiteUploads.FileKey(site.DocId, version.Number, path), null, null, ct);
        var noExtension = !Path.GetFileName(path).Contains('.', StringComparison.Ordinal);
        foreach (var other in noExtension ? new[] { path + "/index.html", path + ".html", version.Entry } : [])
        {
            if (file is not null)
            {
                break;
            }

            path = other;
            file = await store.GetAsync(SiteUploads.FileKey(site.DocId, version.Number, path), null, null, ct);
        }

        if (file is null)
        {
            return TypedResults.NotFound();
        }

        http.Response.RegisterForDisposeAsync(file);
        var type = SiteUploads.ContentType(path);
        if (!type.StartsWith("text/html", StringComparison.Ordinal))
        {
            headers.ETag = tag;
            headers.CacheControl = Hashed(path) ? ImmutableCache : "no-cache";
            return TypedResults.Stream(file.Content, type);
        }

        // Pages only for people who can see the site (opened from Pinmeld, the session cookie comes with them), or the site
        // map crawler with its pass for this site. The rest of the files go by the site's unguessable address alone: the
        // sandboxed page's own requests carry no cookies.
        if (!http.RequestServices.GetRequiredService<SiteMaps.SiteCrawlPass>().Allows(http.Request, site.DocId)
            && !(await access.CheckDocAsync(site.DocId.AsDoc(), Permission.View, ct)).IsAllowed)
        {
            return TypedResults.NotFound();
        }

        // Until the person accepts that this isn't Pinmeld and may not be safe, the warning comes first.
        if (!SiteWarning.Accepted(http.Request, version.Number))
        {
            return await SiteWarning.PageAsync(http, db, site.DocId, slug, version.Number, ct);
        }

        using var html = new MemoryStream();
        await file.Content.CopyToAsync(html, ct);
        return TypedResults.Bytes(SitePolicy.WithShim(html.ToArray()), type);
    }

    /* ------------------------------------------------------------------ helpers */

    /// <summary>For files named by their content: a new build names changed files afresh, so a cached copy is never stale.</summary>
    internal const string ImmutableCache = "private, max-age=31536000, immutable";

    /// <summary>
    /// Whether a file is a build tool's output named by its content: Vite's <c>assets/index-BrPeYzxq.js</c>, webpack's
    /// <c>static/js/main.3f2a1b9c.js</c>. It must be in a build output folder (files people name themselves, from
    /// <c>public/</c>, are copied to the top instead), and its name must end in eight or more letters and digits after a dash
    /// or dot, with a digit or capital among them, so words like <c>app-settings.js</c> don't count.
    /// </summary>
    internal static bool Hashed(string path) =>
        (path.StartsWith("assets/", StringComparison.Ordinal) || path.StartsWith("static/", StringComparison.Ordinal)
            || path.StartsWith("_next/static/", StringComparison.Ordinal))
        && HashedName().IsMatch(Path.GetFileName(path));

    [GeneratedRegex(@"[.\-](?=[A-Za-z0-9_]*[0-9A-Z])[A-Za-z0-9_]{8,}\.[a-z0-9]+$")]
    private static partial Regex HashedName();
}

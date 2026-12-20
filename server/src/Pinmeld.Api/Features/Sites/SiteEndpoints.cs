using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.Sites;

/// <param name="Severity">refused (nothing was stored), blocked (stored, never served), warning or info.</param>
public sealed record SiteFindingResponse(
    [property: AllowedValues("refused", "blocked", "warning", "info")] string Severity, string Title, string? Detail, string? Link);

/// <param name="Live">Whether this is the version being served.</param>
/// <param name="ExternalHosts">Hosts outside Pinmeld the site may load from (besides common font and library hosts).</param>
public sealed record SiteVersionResponse(
    int Number, int FileCount, long Bytes, [property: AllowedValues("clean", "warnings", "blocked")] string ScanStatus, IReadOnlyList<SiteFindingResponse> Findings,
    IReadOnlyList<string> ExternalHosts, DocActor UploadedBy, DateTime CreatedAt, bool Live);

/// <param name="Url">Where the site is served, from the server's root: <c>/sites/{slug}/</c>.</param>
/// <param name="CanUpload">Whether the caller can upload new versions, choose the live one and change the description.</param>
/// <param name="Description">What the site is, in the uploader's words (plain text).</param>
public sealed record SiteResponse(string Url, int? LiveVersion, IReadOnlyList<SiteVersionResponse> Versions, bool CanUpload, string Description = "")
{
    /// <summary>The Figma file the site is built from, when it was imported from Figma; null otherwise.</summary>
    public Figma.FigmaSiteSourceResponse? Figma { get; init; }
}

/// <param name="Description">Plain text, at most 2000 characters; empty to clear it.</param>
public sealed record SiteDescriptionRequest(string? Description);

/// <param name="Version">The stored version; null when the upload was refused.</param>
/// <param name="Findings">What the checks found, refusals first.</param>
public sealed record SiteUploadResponse(SiteVersionResponse? Version, IReadOnlyList<SiteFindingResponse> Findings);

/// <summary>
/// Hosted prototype sites: built static sites uploaded as a zip, served at <c>/sites/{slug}/</c> so people comment on them with
/// the extension, and shown in the graph with those comments. A site is a doc of kind "site" (see <see cref="HostedSite"/>).
/// <para>Hosted sites run code Pinmeld didn't write on Pinmeld's own host, so each page is kept away from Pinmeld
/// (see <see cref="SitePolicy"/> and <see cref="SiteIsolation"/>): a CSP that only lets it reach its own folder, a sandbox
/// with an opaque origin (no Pinmeld cookies or storage), and a server that refuses API requests from it.</para>
/// </summary>
internal static partial class SiteEndpoints
{
    public const long MaxZipBytes = 100L * 1024 * 1024;

    private static readonly FileExtensionContentTypeProvider Types = NewTypes();

    public static IEndpointRouteBuilder MapSiteEndpoints(this IEndpointRouteBuilder app)
    {
        var sites = app.MapGroup("/api/docs/{docId:guid}/site").WithTags("Sites").RequireAuthorization();
        sites.MapGet("/", GetAsync).Produces<SiteResponse>().WithSummary("A hosted site's address and versions, with what the checks at upload found");
        sites.MapPost("/", UploadAsync).Produces<SiteUploadResponse>(StatusCodes.Status201Created).Produces<SiteUploadResponse>(StatusCodes.Status422UnprocessableEntity)
            .WithMetadata(new RequestSizeLimitAttribute(MaxZipBytes + (64 * 1024)))
            .WithSummary("Upload a new version (Commenter and above): the built site as a zip, sent as the body. It goes live unless a check blocks it.");
        sites.MapPost("/versions/{number:int}/live", MakeLiveAsync).Produces<SiteResponse>().WithSummary("Serve an earlier (or blocked-free) version again");
        sites.MapPut("/description", SetDescriptionAsync).Produces<SiteResponse>().WithSummary("Say what the site is (Commenter and above), for the list of sites");
        MapSiteList(app);
        SiteWarning.Map(app);
        MapTokenUpload(app);

        // The site itself: outside /api, and served to the browser as pages, not as API answers.
        app.MapMethods("/sites/{slug}/{**path}", ["GET", "HEAD"], ServeAsync).AllowAnonymous().ExcludeFromDescription();
        return app;
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    internal static partial Regex Slug();

    internal static string FileKey(Guid docId, int version, string path) => $"{VersionPrefix(docId, version)}{path}";

    internal static string VersionPrefix(Guid docId, int version) => $"sites/{docId:N}/{version}/";

    /* ------------------------------------------------------------------ the API */

    internal static async Task<IResult> GetAsync(Guid docId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (await SiteAsync(docId, Permission.View, access, db, ct) is { Denied: { } denied })
        {
            return denied;
        }

        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.Comment, ct);
        return TypedResults.Ok(await ResponseAsync(docId, check.IsAllowed, db, ct));
    }

    private static async Task<IResult> UploadAsync(
        Guid docId, HttpRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IMediaStore store, StorageMeter meter,
        SiteScanner scanner, DocIndexer indexer, IOptions<SiteOptions> options, IConfiguration configuration, TimeProvider clock, ILogger<SiteUpload> logger,
        CancellationToken ct)
    {
        var (site, denied) = await SiteAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        return await ReceiveAsync(docId, site!, currentUser.Id!.Value, request, db, store, meter, scanner, indexer, options, configuration, clock, logger, ct);
    }

    /// <summary>
    /// Takes an upload for <paramref name="site"/> as <paramref name="userId"/>, who has been checked already (Commenter and above):
    /// the zip in the request body is unpacked, checked and stored as the next version.
    /// </summary>
    internal static async Task<IResult> ReceiveAsync(
        Guid docId, HostedSite site, Guid userId, HttpRequest request, PinmeldDbContext db, IMediaStore store, StorageMeter meter,
        SiteScanner scanner, DocIndexer indexer, IOptions<SiteOptions> options, IConfiguration configuration, TimeProvider clock, ILogger logger,
        CancellationToken ct)
    {
        if (request.ContentLength > MaxZipBytes)
        {
            return TooLarge();
        }

        if (await meter.RefusalAsync(site.OrganizationId, request.ContentLength ?? 0, ct) is { } full)
        {
            return StorageEndpoints.Full(full);
        }

        var scratch = Directory.CreateTempSubdirectory("pinmeld-site-");
        try
        {
            // The zip goes to a scratch file (it can be large), counted as it arrives.
            var zipPath = Path.Combine(scratch.FullName, "upload.zip");
            await using (var zipFile = File.Create(zipPath))
            {
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await request.Body.ReadAsync(buffer, ct)) > 0)
                {
                    if ((received += read) > MaxZipBytes)
                    {
                        return TooLarge();
                    }

                    await zipFile.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }

            return await StoreAsync(docId, site, userId, zipPath, scratch.FullName, OwnHosts(request, configuration), db, store, meter, scanner, indexer, options, clock, logger, ct);
        }
        finally
        {
            try
            {
                scratch.Delete(recursive: true);
            }
            catch (IOException ex)
            {
                Log.ScratchLeft(logger, ex, scratch.FullName);
            }
        }
    }

    /// <summary>
    /// Unpacks, checks and stores a zip already on disk (<paramref name="zipPath"/>, in <paramref name="scratchFolder"/>, which the
    /// caller deletes) as the site's next version, made by <paramref name="userId"/>: an upload, or a site built from a Figma file.
    /// </summary>
    internal static async Task<IResult> StoreAsync(
        Guid docId, HostedSite site, Guid userId, string zipPath, string scratchFolder, IReadOnlyCollection<string> ownHosts, PinmeldDbContext db, IMediaStore store,
        StorageMeter meter, SiteScanner scanner, DocIndexer indexer, IOptions<SiteOptions> options, TimeProvider clock, ILogger logger, CancellationToken ct)
    {
        var files = Directory.CreateDirectory(Path.Combine(scratchFolder, "files")).FullName;
        var extraction = SiteArchive.Extract(zipPath, files);
        if (extraction.Refused)
        {
            return Refused(extraction.Findings);
        }

        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in extraction.Files.Where(f => SiteChecks.IsText(f.Path)))
        {
            texts[file.Path] = await File.ReadAllTextAsync(file.DiskPath, ct);
        }

        var findings = extraction.Findings.Concat(SiteChecks.Preflight(extraction.Names, texts)).ToList();
        if (findings.Any(f => f.Severity == SiteFindingSeverity.Refused))
        {
            return Refused(findings);
        }

        var hosts = SiteChecks.ExternalHosts(texts, ownHosts);
        findings.AddRange(await scanner.ScanAsync(texts, hosts, ct));
        var status = findings.Any(f => f.Severity == SiteFindingSeverity.Blocked) ? SiteScanStatuses.Blocked
            : findings.Any(f => f.Severity == SiteFindingSeverity.Warning) ? SiteScanStatuses.Warnings
            : SiteScanStatuses.Clean;

        var total = extraction.Files.Sum(f => f.Size);
        if (await meter.RefusalAsync(site.OrganizationId, total, ct) is { } nowFull)
        {
            return StorageEndpoints.Full(nowFull);
        }

        // Stored under the next number, then made live in one save: a half-stored upload is never served.
        var tracked = await db.HostedSites.SingleAsync(s => s.DocId == docId, ct);
        var number = ++tracked.LastVersion;
        var now = clock.GetUtcNow().UtcDateTime;
        long stored = 0;
        foreach (var file in extraction.Files)
        {
            // Rewritten text is stored from memory; everything else (the big media files) straight from its scratch file.
            var rewritten = texts.TryGetValue(file.Path, out var text) ? SitePolicy.Rewrite(file.Path, text, tracked.Slug) : null;
            var key = FileKey(docId, number, file.Path);
            var type = ContentType(file.Path);
            long size;
            await using (Stream content = rewritten is null ? File.OpenRead(file.DiskPath) : new MemoryStream(Encoding.UTF8.GetBytes(rewritten), writable: false))
            {
                size = content.Length;
                await store.PutAsync(key, content, type, ct);
            }

            stored += size;
            db.StoredObjects.Add(new StoredObject
            {
                StorageKey = key, Kind = StoredObjectKinds.SiteFile, Size = size, ContentType = type.Length > 64 ? "application/octet-stream" : type,
                OrganizationId = site.OrganizationId, DocId = docId, UploadedByUserId = userId, CreatedAt = now,
            });
        }

        var version = new SiteVersion
        {
            DocId = docId, Number = number, FileCount = extraction.Files.Count, Bytes = stored, ScanStatus = status, UploadedByUserId = userId, CreatedAt = now,
            Findings = JsonSerializer.Serialize(findings, JsonSerializerOptions.Web), ExternalHosts = JsonSerializer.Serialize(hosts, JsonSerializerOptions.Web),
        };
        db.SiteVersions.Add(version);
        if (status != SiteScanStatuses.Blocked)
        {
            tracked.LiveVersion = number;
        }

        var doc = await db.Docs.SingleAsync(d => d.Id == docId, ct);
        doc.Content = Summary(tracked, version);
        doc.UpdatedAt = now;
        doc.UpdatedByUserId = userId;
        await db.SaveChangesAsync(ct);
        meter.Added(site.OrganizationId, stored);
        await indexer.IndexDocAsync(doc, ct);
        await db.SaveChangesAsync(ct);

        await PruneAsync(docId, tracked, options.Value.KeepVersions, db, store, meter, logger, ct);
        var response = (await ResponseAsync(docId, true, db, ct)).Versions.First(v => v.Number == number);
        return TypedResults.Created($"/api/docs/{docId}/site", new SiteUploadResponse(response, Order(findings)));
    }

    private static async Task<IResult> MakeLiveAsync(Guid docId, int number, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (await SiteAsync(docId, Permission.Comment, access, db, ct) is { Denied: { } denied })
        {
            return denied;
        }

        var version = await db.SiteVersions.AsNoTracking().SingleOrDefaultAsync(v => v.DocId == docId && v.Number == number, ct);
        if (version is null)
        {
            return TypedResults.NotFound();
        }

        if (version.ScanStatus == SiteScanStatuses.Blocked)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "That version was blocked by the checks at upload, so it can't be served.");
        }

        var site = await db.HostedSites.SingleAsync(s => s.DocId == docId, ct);
        site.LiveVersion = number;
        var doc = await db.Docs.SingleAsync(d => d.Id == docId, ct);
        doc.Content = Summary(site, version);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await ResponseAsync(docId, true, db, ct));
    }

    /// <summary>Deletes versions beyond the newest <paramref name="keep"/>, never the live one.</summary>
    private static async Task PruneAsync(
        Guid docId, HostedSite site, int keep, PinmeldDbContext db, IMediaStore store, StorageMeter meter, ILogger logger, CancellationToken ct)
    {
        var old = await db.SiteVersions.Where(v => v.DocId == docId && v.Number != site.LiveVersion).OrderByDescending(v => v.Number)
            .Skip(Math.Max(0, keep - (site.LiveVersion is null ? 0 : 1))).ToListAsync(ct);
        foreach (var version in old)
        {
            var prefix = VersionPrefix(docId, version.Number);
            var rows = await db.StoredObjects.Where(o => o.DocId == docId && o.StorageKey.StartsWith(prefix)).ToListAsync(ct);
            foreach (var row in rows)
            {
                try
                {
                    await store.DeleteAsync(row.StorageKey, ct);
                    db.StoredObjects.Remove(row);
                }
                catch (Exception ex) when (ex is IOException or Amazon.S3.AmazonS3Exception)
                {
                    Log.OldFileLeft(logger, ex, row.StorageKey);
                }
            }

            db.SiteVersions.Remove(version);
            meter.Added(site.OrganizationId, -rows.Sum(r => r.Size));
        }

        await db.SaveChangesAsync(ct);
    }

    /* ------------------------------------------------------------------ serving the site */

    private static async Task<IResult> ServeAsync(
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
            return TypedResults.Redirect($"{http.Request.PathBase}{SitePolicy.Prefix(slug)}");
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
        var file = await store.GetAsync(FileKey(site.DocId, version.Number, path), null, null, ct);
        var noExtension = !Path.GetFileName(path).Contains('.', StringComparison.Ordinal);
        foreach (var other in noExtension ? new[] { path + "/index.html", path + ".html", version.Entry } : [])
        {
            if (file is not null)
            {
                break;
            }

            path = other;
            file = await store.GetAsync(FileKey(site.DocId, version.Number, path), null, null, ct);
        }

        if (file is null)
        {
            return TypedResults.NotFound();
        }

        http.Response.RegisterForDisposeAsync(file);
        var type = ContentType(path);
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

    /// <summary>The site (null with the answer to give when the caller can't do <paramref name="permission"/> on it).</summary>
    internal static async Task<(HostedSite? Site, IResult? Denied)> SiteAsync(Guid docId, Permission permission, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var site = await db.HostedSites.AsNoTracking()
            .Where(s => s.DocId == docId && db.Docs.Any(d => d.Id == docId && d.DeletedAt == null && d.Kind == DocKinds.Site)).SingleOrDefaultAsync(ct);
        if (site is null)
        {
            return (null, TypedResults.NotFound());
        }

        var check = await access.CheckDocAsync(docId.AsDoc(), permission, ct);
        return check.IsAllowed ? (site, null) : (null, check.Denied!);
    }

    internal static async Task<SiteResponse> ResponseAsync(Guid docId, bool canUpload, PinmeldDbContext db, CancellationToken ct)
    {
        var site = await db.HostedSites.AsNoTracking().SingleAsync(s => s.DocId == docId, ct);
        var versions = await db.SiteVersions.AsNoTracking().Where(v => v.DocId == docId).OrderByDescending(v => v.Number).ToListAsync(ct);
        var userIds = versions.Select(v => v.UploadedByUserId).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => new DocActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        return new SiteResponse(SitePolicy.Prefix(site.Slug), site.LiveVersion, [.. versions.Select(v => new SiteVersionResponse(
            v.Number, v.FileCount, v.Bytes, v.ScanStatus, Order(JsonSerializer.Deserialize<List<SiteFinding>>(v.Findings, JsonSerializerOptions.Web) ?? []),
            JsonSerializer.Deserialize<List<string>>(v.ExternalHosts, JsonSerializerOptions.Web) ?? [],
            people.GetValueOrDefault(v.UploadedByUserId) ?? new DocActor(v.UploadedByUserId, "Someone"), v.CreatedAt, v.Number == site.LiveVersion))], canUpload, site.Description)
        {
            Figma = await Figma.FigmaSiteEndpoints.SourceAsync(db, docId, ct),
        };
    }

    internal static List<SiteFindingResponse> Order(IEnumerable<SiteFinding> findings) =>
    [
        .. findings.OrderBy(f => f.Severity switch
        {
            SiteFindingSeverity.Refused => 0, SiteFindingSeverity.Blocked => 1, SiteFindingSeverity.Warning => 2, _ => 3,
        }).Select(f => new SiteFindingResponse(f.Severity, f.Title, f.Detail, f.Link)),
    ];

    /// <summary>What search, links and assistants see of a site: where it is, what it is and which version is live.</summary>
    internal static string Summary(HostedSite site, SiteVersion? version) =>
        $"Hosted site: [{SitePolicy.Prefix(site.Slug)}]({SitePolicy.Prefix(site.Slug)})\n\n"
        + (site.Description.Length > 0 ? site.Description + "\n\n" : "")
        + (version is null ? "Nothing uploaded yet.\n" : $"Version {version.Number} · {version.FileCount} files · uploaded {version.CreatedAt:yyyy-MM-dd}\n");

    internal static async Task<IResult> SetDescriptionAsync(
        Guid docId, SiteDescriptionRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock,
        CancellationToken ct)
    {
        if (await SiteAsync(docId, Permission.Comment, access, db, ct) is { Denied: { } denied })
        {
            return denied;
        }

        var description = (request.Description ?? "").Trim();
        if (description.Length > HostedSite.MaxDescriptionLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["description"] = [$"A description can be at most {HostedSite.MaxDescriptionLength} characters."],
            });
        }

        var site = await db.HostedSites.SingleAsync(s => s.DocId == docId, ct);
        site.Description = description;
        var live = site.LiveVersion is { } n ? await db.SiteVersions.AsNoTracking().SingleOrDefaultAsync(v => v.DocId == docId && v.Number == n, ct) : null;
        var doc = await db.Docs.SingleAsync(d => d.Id == docId, ct);
        doc.Content = Summary(site, live);
        doc.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        doc.UpdatedByUserId = currentUser.Id!.Value;
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await ResponseAsync(docId, true, db, ct));
    }

    /// <summary>Pinmeld's own host names, which a site's CSP must never allow.</summary>
    internal static List<string> OwnHosts(HttpRequest request, IConfiguration configuration)
    {
        var hosts = new List<string> { request.Host.Host.ToLowerInvariant() };
        if (Uri.TryCreate(configuration["Pinmeld:PublicUrl"], UriKind.Absolute, out var publicUrl))
        {
            hosts.Add(publicUrl.Host.ToLowerInvariant());
        }

        return hosts;
    }

    internal static string ContentType(string path) => Types.TryGetContentType(path, out var type)
        ? type is "text/html" or "text/css" or "text/javascript" or "application/javascript" or "application/json" or "image/svg+xml" or "text/plain" ? type + "; charset=utf-8" : type
        : "application/octet-stream";

    private static FileExtensionContentTypeProvider NewTypes()
    {
        var types = new FileExtensionContentTypeProvider();
        types.Mappings[".mjs"] = "text/javascript";
        types.Mappings[".js"] = "text/javascript";
        types.Mappings[".wasm"] = "application/wasm";
        types.Mappings[".webmanifest"] = "application/manifest+json";
        return types;
    }

    private static IResult Refused(List<SiteFinding> findings) =>
        TypedResults.UnprocessableEntity(new SiteUploadResponse(null, Order(findings)));

    private static IResult TooLarge() =>
        TypedResults.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: $"Sites can be at most {MaxZipBytes / 1024 / 1024} MB zipped.");

    /// <summary>For the upload's log category.</summary>
    internal sealed class SiteUpload;

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't remove an upload's scratch folder {Folder}")]
        public static partial void ScratchLeft(ILogger logger, Exception ex, string folder);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete {Key}, an old version of a hosted site; it stays listed for the Storage page")]
        public static partial void OldFileLeft(ILogger logger, Exception ex, string key);
    }
}

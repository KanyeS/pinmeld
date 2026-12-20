using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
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
/// Storing a hosted site's versions: from a browser, with a link for a terminal, or built from Figma. Every one goes through the same checks (see <see cref="SiteScanner"/>).
/// </summary>
internal static partial class SiteUploads
{
    /// <summary>A ticket for uploading the site's next version from a terminal as the caller (Commenter and above).</summary>
    internal static async Task<SiteUploadTicket> TicketAsync(Guid docId, HttpRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, SiteUploadTokens tokens, CancellationToken ct)
    {
        if (await SiteQueries.SiteAsync(docId, Permission.Comment, access, db, ct) is { Denied: { } denied })
        {
            throw new ModelContextProtocol.McpException((denied as IStatusCodeHttpResult)?.StatusCode == StatusCodes.Status404NotFound
                ? "That isn't a hosted site, or you can't see it."
                : "You can't upload to this site: it needs Commenter or above.");
        }

        var (token, expires) = tokens.Issue(docId, currentUser.Id!.Value);
        var url = $"{Auth.McpResource.Origin(request)}/api/sites/uploads";
        var command = $"curl --fail-with-body -sS -X POST -H 'Content-Type: application/zip' -H '{SiteUploadTokens.Header}: {token}' --data-binary @site.zip '{url}'";
        return new SiteUploadTicket(url, token, expires, command);
    }

    internal static async Task<IResult> TokenUploadAsync(
        HttpRequest request, SiteUploadTokens tokens, PinmeldDbContext db, IMediaStore store, StorageMeter meter, SiteScanner scanner, DocIndexer indexer,
        IOptions<SiteOptions> options, IConfiguration configuration, TimeProvider clock, ILogger<SiteUpload> logger, CancellationToken ct)
    {
        if (tokens.Read(request.Headers[SiteUploadTokens.Header]) is not var (docId, userId))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status401Unauthorized,
                title: "That upload token isn't valid or has expired. Ask for a new one (get_site_upload_url).");
        }

        // Checked again now: the person may have lost access since the token was made.
        var role = await DocAccess.RoleAsync(db, userId, docId, includeDeleted: false, ct);
        var site = await db.HostedSites.AsNoTracking().SingleOrDefaultAsync(s => s.DocId == docId, ct);
        if (role is null || site is null || !await db.Docs.AnyAsync(d => d.Id == docId && d.Kind == DocKinds.Site && d.DeletedAt == null, ct))
        {
            return TypedResults.NotFound();
        }

        if (!role.Role.Grants(Permission.Comment))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "You can no longer upload to this site.");
        }

        return await ReceiveAsync(docId, site, userId, request, db, store, meter, scanner, indexer, options, configuration, clock, logger, ct);
    }

    public const long MaxZipBytes = 100L * 1024 * 1024;

    private static readonly FileExtensionContentTypeProvider Types = NewTypes();

    internal static string FileKey(Guid docId, int version, string path) => $"{VersionPrefix(docId, version)}{path}";

    internal static string VersionPrefix(Guid docId, int version) => $"sites/{docId:N}/{version}/";

    internal static async Task<IResult> UploadAsync(
        Guid docId, HttpRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IMediaStore store, StorageMeter meter,
        SiteScanner scanner, DocIndexer indexer, IOptions<SiteOptions> options, IConfiguration configuration, TimeProvider clock, ILogger<SiteUpload> logger,
        CancellationToken ct)
    {
        var (site, denied) = await SiteQueries.SiteAsync(docId, Permission.Comment, access, db, ct);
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
            return StorageMeter.Full(full);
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
            return StorageMeter.Full(nowFull);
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
        doc.Content = SiteKind.Summary(tracked, version);
        doc.UpdatedAt = now;
        doc.UpdatedByUserId = userId;
        await db.SaveChangesAsync(ct);
        meter.Added(site.OrganizationId, stored);
        await indexer.IndexDocAsync(doc, ct);
        await db.SaveChangesAsync(ct);

        await PruneAsync(docId, tracked, options.Value.KeepVersions, db, store, meter, logger, ct);
        var response = (await SiteQueries.ResponseAsync(docId, true, db, ct)).Versions.First(v => v.Number == number);
        return TypedResults.Created($"/api/docs/{docId}/site", new SiteUploadResponse(response, SiteQueries.Order(findings)));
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
        TypedResults.UnprocessableEntity(new SiteUploadResponse(null, SiteQueries.Order(findings)));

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

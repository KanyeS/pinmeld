using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.SiteMaps;

/// <summary>
/// What the crawler service asks of Pinmeld: the next run to do, and storing what it found.
/// </summary>
internal static class CrawlerJobs
{
    public const string KeyHeader = "X-Pinmeld-Crawler-Key";

    /* ------------------------------------------------------------------ the crawler */

    internal static async ValueTask<object?> KeyFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<SiteMapOptions>>().Value;
        var sent = context.HttpContext.Request.Headers[KeyHeader].ToString();
        if (!options.CrawlerEnabled || !CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(sent), System.Text.Encoding.UTF8.GetBytes(options.CrawlerKey)))
        {
            return TypedResults.NotFound();
        }

        return await next(context);
    }

    internal static async Task<IResult> ClaimAsync(
        PinmeldDbContext db, SiteMapSecrets secrets, SiteCrawlPass passes, IOptions<SiteMapOptions> options, IConfiguration configuration, TimeProvider clock,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        // One crawler, one run at a time: a run it had when it asks again was cut short (it restarted).
        foreach (var orphan in await db.SiteMapRuns.Where(r => r.OnServer && r.Status == SiteMapRunStatuses.Running).ToListAsync(ct))
        {
            orphan.Status = SiteMapRunStatuses.Stopped;
            orphan.Note = "The server's crawler restarted before the run finished.";
            orphan.FinishedAt = now;
        }

        await db.SaveChangesAsync(ct);
        while (true)
        {
            var run = await db.SiteMapRuns
                .Where(r => r.OnServer && r.Status == SiteMapRunStatuses.Queued && db.Docs.Any(d => d.Id == r.DocId && d.DeletedAt == null))
                .OrderBy(r => r.StartedAt).FirstOrDefaultAsync(ct);
            if (run is null)
            {
                return TypedResults.NoContent();
            }

            run.Status = SiteMapRunStatuses.Running;
            run.ClaimedAt = now;
            await db.SaveChangesAsync(ct);

            var map = await db.SiteMaps.AsNoTracking().SingleAsync(m => m.DocId == run.DocId, ct);
            var start = SiteMapRuns.ParseUrl(run.StartUrl);
            var hosted = start is null ? null : await SiteMapServerRuns.HostedSiteAsync(start, SiteMapServerRuns.OwnOrigins(null, options.Value, map, configuration), map.OrganizationId, db, ct);
            string? failure = start is null ? "The map's start address isn't an http or https address."
                : hosted is null && map.VerifyToken is null && !options.Value.IsDevSite(start) ? "The site hasn't been verified for server runs." : null;
            if (failure is not null)
            {
                run.Status = SiteMapRunStatuses.Failed;
                run.Note = failure;
                run.FinishedAt = now;
                await db.SaveChangesAsync(ct);
                continue;
            }

            try
            {
                return TypedResults.Ok(Job(run, map, hosted, secrets, passes, devSite: options.Value.IsDevSite(start!)));
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
            {
                // A map whose stored settings can't be read (a sign-in saved under keys since lost, say) fails its run
                // rather than leave it running for the next claim to stop.
                run.Status = SiteMapRunStatuses.Failed;
                run.Note = ex is System.Security.Cryptography.CryptographicException
                    ? "Pinmeld couldn't read the map's saved sign-in. Enter it again under On the server."
                    : "Pinmeld couldn't read the map's settings.";
                run.FinishedAt = now;
                await db.SaveChangesAsync(ct);
            }
        }
    }

    /// <param name="devSite">A site on this machine the development crawler may visit: it isn't asked for pinmeld.txt.</param>
    private static CrawlerJobResponse Job(SiteMapRun run, SiteMap map, SiteMapServerRuns.SiteToCrawl? hosted, SiteMapSecrets secrets, SiteCrawlPass passes, bool devSite)
    {
        CrawlerLogin? login = map.LoginKind switch
        {
            SiteMapLoginKinds.Form => new CrawlerLogin(SiteMapLoginKinds.Form, map.LoginUrl, map.LoginUsername, secrets.Unprotect(map.LoginPassword),
                secrets.Unprotect(map.LoginTotp), null, null),
            SiteMapLoginKinds.Header => new CrawlerLogin(SiteMapLoginKinds.Header, null, null, null, null, map.LoginHeaderName,
                secrets.Unprotect(map.LoginHeaderValue)),
            _ => null,
        };
        List<CrawlerCookie> cookies = hosted is { } site
            ?
            [
                new(SiteWarning.CookieName, site.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), site.Folder),
                new(SiteCrawlPass.CookieName, passes.Issue(site.DocId), site.Folder),
            ]
            : [];
        return new CrawlerJobResponse(run.Id, run.DocId, run.StartUrl, run.MaxPages, hosted?.Folder,
            SiteMapQueries.Read<SiteMapRouteRule>(map.RouteRules), hosted is null && !devSite ? map.VerifyToken : null, hosted is null ? login : null, cookies,
            run.Screenshots, SiteMapQueries.Read<string>(map.ScreenshotHide), SiteMapQueries.Read<string>(map.DismissSelectors));
    }

    internal static async Task<IResult> AddPagesAsync(Guid runId, SiteMapPagesRequest request, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var run = await db.SiteMapRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.OnServer, ct);
        if (run is null || run.Status != SiteMapRunStatuses.Running)
        {
            // Finished elsewhere (stopped as orphaned, say): the crawler stops.
            return run is null ? TypedResults.NotFound() : TypedResults.Ok(new CrawlerPagesResponse(true));
        }

        if (request.Pages.Count > 0 && await SiteMapRuns.StorePagesAsync(run, request, db, clock, ct) is { } problem)
        {
            return problem;
        }

        return TypedResults.Ok(new CrawlerPagesResponse(run.StopRequested));
    }

    internal static async Task<IResult> FinishAsync(
        Guid runId, FinishSiteMapRunRequest request, PinmeldDbContext db, DocIndexer indexer, Media.IMediaStore store, Storage.StorageMeter meter, TimeProvider clock,
        CancellationToken ct)
    {
        var run = await db.SiteMapRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.OnServer, ct);
        if (run is null)
        {
            return TypedResults.NotFound();
        }

        if (run.Status != SiteMapRunStatuses.Running)
        {
            return TypedResults.NoContent();
        }

        var finish = run.StopRequested && request.Status == SiteMapRunStatuses.Stopped && request.Note is null
            ? request with { Note = "Stopped by hand." }
            : request;
        if (await SiteMapRuns.FinishRunAsync(run, finish, run.StartedByUserId, db, indexer, clock, ct) is { } problem)
        {
            return problem;
        }

        if (finish.Status == SiteMapRunStatuses.Done)
        {
            await SiteMapScreenshots.DropOlderAsync(run.DocId, run.Id, db, store, meter, ct);
        }

        return TypedResults.NoContent();
    }
}

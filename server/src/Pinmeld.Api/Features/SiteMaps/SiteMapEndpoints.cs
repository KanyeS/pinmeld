using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.SiteMaps;

/// <param name="Status">
/// queued (a server run waiting for the crawler), running, done, stopped (by the person, or it stopped answering) or failed.
/// </param>
/// <param name="Capped">Whether it stopped at <paramref name="MaxPages"/> with pages still to visit.</param>
/// <param name="Groups">The routes whose next part the crawl learned is a slug: <c>/c</c> for <c>/c/:slug</c>.</param>
/// <param name="OnServer">Crawled by Pinmeld's server, not the extension.</param>
/// <param name="StopRequested">Someone asked this server run to stop; it stops after the page it's on.</param>
public sealed record SiteMapRunResponse(
    Guid Id, string StartUrl, [property: AllowedValues("queued", "running", "done", "stopped", "failed")] string Status, bool Capped, int PageCount,
    int MaxPages, string? Note, DocActor StartedBy, DateTime StartedAt, DateTime? FinishedAt, IReadOnlyList<string> Groups, bool OnServer = false,
    bool StopRequested = false, bool Screenshots = false);

/// <param name="StartUrl">Where the latest run started; empty before the first.</param>
/// <param name="CanRun">Whether the caller can run it again (Commenter and above).</param>
/// <param name="Runs">Newest first.</param>
/// <param name="RouteRules">People's rules for which parts of the site's addresses are slugs.</param>
/// <param name="TakeScreenshots">Whether runs take a full-page screenshot of each page (only the latest finished run's are kept).</param>
/// <param name="DismissSelectors">CSS selectors of the site's pop-up buttons the crawl clicks before reading each page.</param>
public sealed record SiteMapResponse(
    string StartUrl, bool CanRun, IReadOnlyList<SiteMapRunResponse> Runs, IReadOnlyList<SiteMapRouteRule> RouteRules, bool TakeScreenshots = false,
    IReadOnlyList<string>? ScreenshotHide = null, IReadOnlyList<string>? DismissSelectors = null);

/// <param name="Rules">At most 100; each parent once.</param>
public sealed record SetSiteMapRouteRulesRequest(IReadOnlyList<SiteMapRouteRule> Rules);

/// <param name="Url">The address visited.</param>
/// <param name="Route">The address with ids replaced by placeholders, like <c>/docs/:id</c>.</param>
/// <param name="FinalUrl">Where it ended up after redirects, when that's somewhere else.</param>
/// <param name="Status">The HTTP status, when the browser said.</param>
/// <param name="Depth">Clicks from the start page.</param>
/// <param name="Error">Why it couldn't be read.</param>
/// <param name="Skeleton">
/// Its skeleton: in a run's pages only for the page shown for its route (the shallowest), and always from the page itself.
/// </param>
/// <param name="Axe">
/// The accessibility rules it breaks. In a run's pages the elements (nodes) are only there for the page shown for its route.
/// </param>
/// <param name="AxeError">Why axe-core couldn't check it.</param>
public sealed record SiteMapPageResponse(
    string Url, string Route, string? FinalUrl, int? Status, string Title, int Depth, string? Error, IReadOnlyList<SiteMapLink> Links,
    IReadOnlyList<SiteMapClickable> Clickables, SiteMapTiming? Timing = null, SiteMapSkeleton? Skeleton = null, IReadOnlyList<AxeViolation>? Axe = null,
    string? AxeError = null, SiteMapScreenshotResponse? Screenshot = null);

/// <param name="Findings">Errors first, then warnings, then notes.</param>
public sealed record SiteMapRunDetailResponse(SiteMapRunResponse Run, IReadOnlyList<SiteMapPageResponse> Pages, IReadOnlyList<SiteMapFindingResponse> Findings);

/// <summary>A site map, as the extension lists them to run one again.</summary>
/// <param name="TakeScreenshots">Whether its runs take screenshots (which browsers allow only with access to all sites).</param>
public sealed record SiteMapSummaryResponse(
    Guid DocId, Guid OrganizationId, string OrganizationName, Guid? ProjectId, string Title, string StartUrl, DateTime? LastRunAt, bool TakeScreenshots = false);

/// <param name="StartUrl">An http or https address: the run follows links on its site only.</param>
/// <param name="MaxPages">At most this many pages (1 to 500; 200 when left out).</param>
public sealed record StartSiteMapRunRequest(string StartUrl, int? MaxPages = null);

/// <param name="Links">The page's links on the same site (at most 500).</param>
/// <param name="Clickables">Things that look clickable but can't be reached with the keyboard (at most 20).</param>
/// <param name="Skeleton">The page's skeleton (at most 600 boxes).</param>
/// <param name="Axe">What axe-core found (at most 40 rules, 5 elements each).</param>
/// <param name="AxeError">Why axe-core couldn't check the page.</param>
public sealed record SiteMapPageRequest(
    string Url, string Route, string? FinalUrl, int? Status, string? Title, int Depth, string? Error, IReadOnlyList<SiteMapLink>? Links,
    IReadOnlyList<SiteMapClickable>? Clickables, SiteMapSkeleton? Skeleton = null, SiteMapTiming? Timing = null, IReadOnlyList<AxeViolation>? Axe = null,
    string? AxeError = null);

/// <param name="Strategy">mobile (the default) or desktop.</param>
public sealed record StartSiteMapAuditRequest(string Url, [property: AllowedValues("mobile", "desktop")] string Strategy = "mobile");

/// <summary>A PageSpeed Insights audit of a page.</summary>
public sealed record SiteMapAuditResponse(
    Guid Id, string Url, [property: AllowedValues("mobile", "desktop")] string Strategy, PageSpeedScores Scores, PageSpeedLab Lab, PageSpeedField? Field,
    DocActor RequestedBy, DateTime CreatedAt);

/// <param name="Pages">At most 50 at a time.</param>
/// <param name="Groups">The routes whose next part the crawl has learned is a slug so far.</param>
public sealed record SiteMapPagesRequest(IReadOnlyList<SiteMapPageRequest> Pages, IReadOnlyList<string>? Groups = null);

/// <param name="Capped">Whether it stopped at its page limit with pages still to visit.</param>
/// <param name="Note">Why it stopped or failed.</param>
/// <param name="SitemapUrls">The addresses the site's sitemap.xml lists (at most 2000).</param>
/// <param name="Groups">The routes whose next part the crawl learned is a slug.</param>
public sealed record FinishSiteMapRunRequest(
    [property: AllowedValues("done", "stopped", "failed")] string Status, bool Capped = false, string? Note = null, IReadOnlyList<string>? SitemapUrls = null,
    IReadOnlyList<string>? Groups = null);

/// <summary>
/// Site maps: the pages of a site reachable by following its links. The extension does the crawling, in the person's own
/// browser, and sends what it finds here a batch at a time; Pinmeld's server never visits the site itself. A site map is a
/// doc of kind "sitemap" (see <see cref="SiteMap"/>).
/// </summary>
internal static class SiteMapEndpoints
{
    public static IEndpointRouteBuilder MapSiteMapEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/sitemaps", SiteMapQueries.ListAsync).WithTags("Site maps").RequireAuthorization().Produces<List<SiteMapSummaryResponse>>()
            .WithSummary("Site maps the caller can see whose site is at the given origin (https://example.com), to run one again");

        var maps = app.MapGroup("/api/docs/{docId:guid}/sitemap").WithTags("Site maps").RequireAuthorization();
        maps.MapGet("/", SiteMapQueries.GetAsync).Produces<SiteMapResponse>().WithSummary("A site map's site and its runs, newest first");
        maps.MapGet("/runs/{runId:guid}", SiteMapQueries.GetRunAsync).Produces<SiteMapRunDetailResponse>()
            .WithSummary("One run: the pages it visited, their links, and what it found");
        maps.MapPost("/runs", SiteMapRuns.StartAsync).Produces<SiteMapRunResponse>(StatusCodes.Status201Created)
            .WithSummary("Start a run (Commenter and above). The extension then sends the pages it visits, and finishes it.");
        maps.MapPost("/runs/{runId:guid}/pages", SiteMapRuns.AddPagesAsync).Produces<SiteMapRunResponse>()
            .WithSummary("Add visited pages to a running run (only the person who started it)");
        maps.MapPost("/runs/{runId:guid}/finish", SiteMapRuns.FinishAsync).Produces<SiteMapRunResponse>()
            .WithSummary("Finish a run (only the person who started it)");
        maps.MapPut("/route-rules", SiteMapRuns.SetRouteRulesAsync).Produces<List<SiteMapRouteRule>>()
            .WithSummary("Set which parts of the site's addresses are slugs, so their pages are one route (Commenter and above)");
        maps.MapGet("/runs/{runId:guid}/page", SiteMapQueries.GetPageAsync).Produces<SiteMapPageResponse>()
            .WithSummary("One page of a run in full: its skeleton and every element axe-core reported");
        maps.MapGet("/audits", SiteMapAudits.ListAsync).Produces<List<SiteMapAuditResponse>>()
            .WithSummary("The PageSpeed Insights audits of the map's pages, newest first");
        maps.MapPost("/audits", SiteMapAudits.AuditAsync).Produces<SiteMapAuditResponse>(StatusCodes.Status201Created)
            .WithSummary("Audit one of the map's pages with PageSpeed Insights (Commenter and above). Google fetches the page, so it must be public.");
        maps.MapSiteMapCheckEndpoints();
        return app;
    }
}

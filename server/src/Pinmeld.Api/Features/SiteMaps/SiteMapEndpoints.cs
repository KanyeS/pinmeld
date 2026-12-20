using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
    public const int DefaultMaxPages = 200;
    public const int MaxPagesPerBatch = 50;

    /// <summary>A running crawl that sends nothing for this long has stopped (its tab was closed, say).</summary>
    internal static readonly TimeSpan Silent = TimeSpan.FromMinutes(15);

    public static IEndpointRouteBuilder MapSiteMapEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/sitemaps", ListAsync).WithTags("Site maps").RequireAuthorization().Produces<List<SiteMapSummaryResponse>>()
            .WithSummary("Site maps the caller can see whose site is at the given origin (https://example.com), to run one again");

        var maps = app.MapGroup("/api/docs/{docId:guid}/sitemap").WithTags("Site maps").RequireAuthorization();
        maps.MapGet("/", GetAsync).Produces<SiteMapResponse>().WithSummary("A site map's site and its runs, newest first");
        maps.MapGet("/runs/{runId:guid}", GetRunAsync).Produces<SiteMapRunDetailResponse>()
            .WithSummary("One run: the pages it visited, their links, and what it found");
        maps.MapPost("/runs", StartAsync).Produces<SiteMapRunResponse>(StatusCodes.Status201Created)
            .WithSummary("Start a run (Commenter and above). The extension then sends the pages it visits, and finishes it.");
        maps.MapPost("/runs/{runId:guid}/pages", AddPagesAsync).Produces<SiteMapRunResponse>()
            .WithSummary("Add visited pages to a running run (only the person who started it)");
        maps.MapPost("/runs/{runId:guid}/finish", FinishAsync).Produces<SiteMapRunResponse>()
            .WithSummary("Finish a run (only the person who started it)");
        maps.MapPut("/route-rules", SetRouteRulesAsync).Produces<List<SiteMapRouteRule>>()
            .WithSummary("Set which parts of the site's addresses are slugs, so their pages are one route (Commenter and above)");
        maps.MapGet("/runs/{runId:guid}/page", GetPageAsync).Produces<SiteMapPageResponse>()
            .WithSummary("One page of a run in full: its skeleton and every element axe-core reported");
        maps.MapGet("/audits", ListAuditsAsync).Produces<List<SiteMapAuditResponse>>()
            .WithSummary("The PageSpeed Insights audits of the map's pages, newest first");
        maps.MapPost("/audits", AuditAsync).Produces<SiteMapAuditResponse>(StatusCodes.Status201Created)
            .WithSummary("Audit one of the map's pages with PageSpeed Insights (Commenter and above). Google fetches the page, so it must be public.");
        maps.MapSiteMapCheckEndpoints();
        return app;
    }

    /* ------------------------------------------------------------------ reading */

    internal static async Task<IResult> ListAsync(string origin, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (ParseUrl(origin) is not { } site)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["origin"] = ["Give an http or https address."] });
        }

        var prefix = $"{site.Scheme}://{site.Authority}";
        var all = await db.SiteMaps.AsNoTracking()
            .Where(m => m.StartUrl == prefix || m.StartUrl.StartsWith(prefix + "/"))
            .Join(db.Docs.Where(d => d.DeletedAt == null && d.Kind == DocKinds.SiteMap), m => m.DocId, d => d.Id,
                (m, d) => new { m.DocId, m.OrganizationId, m.StartUrl, m.TakeScreenshots, d.Title, d.ProjectId })
            .ToListAsync(ct);
        var visible = await DocAccess.VisibleAsync(db, currentUser.Id!.Value, [.. all.Select(m => m.DocId)], ct);
        var maps = all.Where(m => visible.Contains(m.DocId)).ToList();
        var docIds = maps.Select(m => m.DocId).ToList();
        var lastRuns = await db.SiteMapRuns.AsNoTracking().Where(r => docIds.Contains(r.DocId))
            .GroupBy(r => r.DocId).Select(g => new { DocId = g.Key, At = g.Max(r => r.StartedAt) }).ToDictionaryAsync(x => x.DocId, x => x.At, ct);
        var orgIds = maps.Select(m => m.OrganizationId).Distinct().ToList();
        var orgNames = await db.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        return TypedResults.Ok(maps
            .Select(m => new SiteMapSummaryResponse(m.DocId, m.OrganizationId, orgNames.GetValueOrDefault(m.OrganizationId) ?? "", m.ProjectId, m.Title, m.StartUrl,
                lastRuns.TryGetValue(m.DocId, out var at) ? at : null, m.TakeScreenshots))
            .OrderByDescending(m => m.LastRunAt ?? DateTime.MinValue)
            .ToList());
    }

    internal static async Task<IResult> GetAsync(
        Guid docId, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, HttpContext http, TimeProvider clock, CancellationToken ct)
    {
        var (map, denied) = await MapAsync(docId, Permission.View, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        // Demo visitors look round maps but don't run them (or audit their pages).
        var canRun = (await access.CheckDocAsync(docId.AsDoc(), Permission.Comment, ct)).IsAllowed
            && !(demo.Enabled && await Demo.DemoCaller.LimitedUserAsync(http, db, ct) is not null);
        var runs = await db.SiteMapRuns.AsNoTracking().Where(r => r.DocId == docId).OrderByDescending(r => r.StartedAt).ToListAsync(ct);
        var responses = await RunResponsesAsync(runs, db, clock, ct);
        return TypedResults.Ok(new SiteMapResponse(map!.StartUrl, canRun, responses, Read<SiteMapRouteRule>(map.RouteRules), map.TakeScreenshots,
            Read<string>(map.ScreenshotHide), Read<string>(map.DismissSelectors)));
    }

    internal static async Task<IResult> GetRunAsync(Guid docId, Guid runId, AccessService access, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var (map, denied) = await MapAsync(docId, Permission.View, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var run = await db.SiteMapRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.DocId == docId, ct);
        if (run is null)
        {
            return TypedResults.NotFound();
        }

        var rows = await db.SiteMapPages.AsNoTracking().Where(p => p.RunId == runId).ToListAsync(ct);
        Regroup(rows, run, map!);
        // The page shown for each route (the shallowest) comes in full; the others without their skeleton and elements.
        var shown = rows.GroupBy(p => p.Route, StringComparer.Ordinal)
            .Select(g => g.OrderBy(p => p.Depth).ThenBy(p => p.Url, StringComparer.Ordinal).First().Id).ToHashSet();
        var pages = rows.Select(p => PageResponse(p, full: shown.Contains(p.Id)))
            .OrderBy(p => p.Depth).ThenBy(p => p.Url, StringComparer.Ordinal)
            .ToList();

        // Features of the map's product that the caller can see: their pages should be reachable.
        var doc = await db.Docs.AsNoTracking().Where(d => d.Id == docId).Select(d => new { d.OrganizationId, d.ProjectId }).SingleAsync(ct);
        var features = doc.ProjectId is { } projectId
            ? await db.ProductFeatures.AsNoTracking().Where(f => f.ProjectId == projectId).ToListAsync(ct)
            : [];
        var hidden = features.Count == 0 ? [] : await access.GetHiddenFeaturesAsync(doc.OrganizationId.AsOrganization(), ct);
        features = [.. features.Where(f => !hidden.Contains(f.Id))];

        var findings = SiteMapFindings.Compute(run.StartUrl,
            [.. rows.Select(p => new CrawledPage(p.Url, p.Route, p.FinalUrl, p.Status, p.Depth, p.Error, Read<SiteMapLink>(p.Links),
                Read<SiteMapClickable>(p.Clickables))
            {
                Timing = ReadOne<SiteMapTiming>(p.Timing),
                Axe = p.Axe is null ? null : Read<AxeViolation>(p.Axe),
                Skeleton = ReadOne<SiteMapSkeleton>(p.Skeleton),
            })],
            Read<string>(run.SitemapUrls), features, run.Capped);
        var response = (await RunResponsesAsync([run], db, clock, ct))[0];
        return TypedResults.Ok(new SiteMapRunDetailResponse(response, pages, findings));
    }

    /* ------------------------------------------------------------------ crawling */

    internal static async Task<IResult> StartAsync(
        Guid docId, StartSiteMapRunRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var (_, denied) = await MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (ParseUrl(request.StartUrl) is not { } start)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["startUrl"] = ["Give an http or https address."] });
        }

        var maxPages = request.MaxPages ?? DefaultMaxPages;
        if (maxPages is < 1 or > SiteMapRun.MaxPagesLimit)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["maxPages"] = [$"A run visits 1 to {SiteMapRun.MaxPagesLimit} pages."] });
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var map = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        map.StartUrl = Clean(start);

        // One run at a time from the extension: an earlier one still marked running has been left behind. (The server's runs
        // are the crawler's to finish.)
        foreach (var running in await db.SiteMapRuns.Where(r => r.DocId == docId && r.Status == SiteMapRunStatuses.Running && !r.OnServer).ToListAsync(ct))
        {
            running.Status = SiteMapRunStatuses.Stopped;
            running.Note = "A newer run started.";
            running.FinishedAt = now;
        }

        var run = new SiteMapRun
        {
            DocId = docId, StartUrl = map.StartUrl, MaxPages = maxPages, StartedByUserId = currentUser.Id!.Value, StartedAt = now, Screenshots = map.TakeScreenshots,
        };
        db.SiteMapRuns.Add(run);
        await db.SaveChangesAsync(ct);
        await PruneRunsAsync(docId, db, ct);
        return TypedResults.Created($"/api/docs/{docId}/sitemap/runs/{run.Id}", (await RunResponsesAsync([run], db, clock, ct))[0]);
    }

    internal static async Task<IResult> AddPagesAsync(
        Guid docId, Guid runId, SiteMapPagesRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var (run, denied) = await RunOfOwnAsync(docId, runId, access, currentUser, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (await StorePagesAsync(run!, request, db, clock, ct) is { } problem)
        {
            return problem;
        }

        var tracked = await db.SiteMapRuns.AsNoTracking().SingleAsync(r => r.Id == runId, ct);
        return TypedResults.Ok((await RunResponsesAsync([tracked], db, clock, ct))[0]);
    }

    /// <summary>Keeps the newest <see cref="SiteMap.KeepRuns"/> runs of a map; older ones go with their pages.</summary>
    internal static async Task PruneRunsAsync(Guid docId, PinmeldDbContext db, CancellationToken ct)
    {
        var old = await db.SiteMapRuns.Where(r => r.DocId == docId).OrderByDescending(r => r.StartedAt).Skip(SiteMap.KeepRuns).Select(r => r.Id).ToListAsync(ct);
        if (old.Count > 0)
        {
            await db.SiteMapPages.Where(p => old.Contains(p.RunId)).ExecuteDeleteAsync(ct);
            await db.SiteMapCheckMarks.Where(m => m.DocId == docId && old.Contains(m.RunId)).ExecuteDeleteAsync(ct);
            await db.SiteMapRuns.Where(r => old.Contains(r.Id)).ExecuteDeleteAsync(ct);
        }
    }

    /// <summary>Stores a batch of a running run's pages, from the extension or the server's crawler; a problem when it can't.</summary>
    internal static async Task<IResult?> StorePagesAsync(SiteMapRun run, SiteMapPagesRequest request, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (request.Pages.Count > MaxPagesPerBatch)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["pages"] = [$"Send at most {MaxPagesPerBatch} pages at a time."] });
        }

        var runId = run.Id;
        var docId = run.DocId;
        var start = new Uri(run.StartUrl);
        var now = clock.GetUtcNow().UtcDateTime;
        var incoming = new Dictionary<string, SiteMapPageRequest>(StringComparer.Ordinal);
        foreach (var page in request.Pages)
        {
            if (ParseUrl(page.Url) is not { } url || !SiteMapFindings.SameSite(start, url))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["pages"] = [$"Pages must be on {start.Scheme}://{start.Authority}."] });
            }

            incoming[Clean(url)] = page;
        }

        var keys = incoming.Keys.ToList();
        var existing = await db.SiteMapPages.Where(p => p.RunId == runId && keys.Contains(p.Url)).ToDictionaryAsync(p => p.Url, StringComparer.Ordinal, ct);
        var count = await db.SiteMapPages.CountAsync(p => p.RunId == runId, ct);
        if (count + incoming.Keys.Count(k => !existing.ContainsKey(k)) > run.MaxPages)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: $"This run is limited to {run.MaxPages} pages.");
        }

        foreach (var (url, page) in incoming)
        {
            if (!existing.TryGetValue(url, out var row))
            {
                row = new SiteMapPage { RunId = runId, DocId = docId, Url = url, Route = "", CrawledAt = now };
                db.SiteMapPages.Add(row);
            }

            row.Route = Truncate(page.Route, SiteMap.MaxUrlLength);
            row.FinalUrl = ParseUrl(page.FinalUrl) is { } final && Clean(final) != url ? Truncate(final.AbsoluteUri, SiteMap.MaxUrlLength) : null;
            row.Status = page.Status is >= 100 and < 600 ? page.Status : null;
            row.Title = Truncate(page.Title?.Trim() ?? "", SiteMapPage.MaxTitleLength);
            row.Depth = Math.Clamp(page.Depth, 0, run.MaxPages);
            row.Error = page.Error is { Length: > 0 } error ? Truncate(error, SiteMapPage.MaxErrorLength) : null;
            row.Links = JsonSerializer.Serialize(
                (page.Links ?? [])
                    .Select(l => ParseUrl(l.Url) is { } to && SiteMapFindings.SameSite(start, to)
                        ? new SiteMapLink(Truncate(Clean(to), SiteMap.MaxUrlLength), Truncate(l.Route ?? "", SiteMap.MaxUrlLength), Truncate(l.Text?.Trim() ?? "", 200),
                            Opens(Clean(to), l.Opens))
                        : null)
                    .OfType<SiteMapLink>().DistinctBy(l => l.Url, StringComparer.Ordinal).Take(SiteMapPage.MaxLinks),
                JsonSerializerOptions.Web);
            row.Skeleton = SiteMapDetails.Clean(page.Skeleton) is { } skeleton ? JsonSerializer.Serialize(skeleton, JsonSerializerOptions.Web) : null;
            row.Timing = SiteMapDetails.Clean(page.Timing) is { } timing ? JsonSerializer.Serialize(timing, JsonSerializerOptions.Web) : null;
            row.Axe = SiteMapDetails.Clean(page.Axe) is { } axe ? JsonSerializer.Serialize(axe, JsonSerializerOptions.Web) : null;
            row.AxeError = page.AxeError is { Length: > 0 } axeError ? Truncate(axeError, SiteMapPage.MaxErrorLength) : null;
            row.Clickables = JsonSerializer.Serialize(
                (page.Clickables ?? []).Take(SiteMapPage.MaxClickables)
                    .Select(c => new SiteMapClickable(Truncate(c.Text?.Trim() ?? "", 200), Truncate(c.Element ?? "", 200))),
                JsonSerializerOptions.Web);
        }

        await db.SaveChangesAsync(ct);
        var tracked = await db.SiteMapRuns.SingleAsync(r => r.Id == runId, ct);
        tracked.PageCount = await db.SiteMapPages.CountAsync(p => p.RunId == runId, ct);
        AddGroups(tracked, request.Groups);
        await db.SaveChangesAsync(ct);
        return null;
    }

    internal static async Task<IResult> FinishAsync(
        Guid docId, Guid runId, FinishSiteMapRunRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer,
        Media.IMediaStore store, Storage.StorageMeter meter, TimeProvider clock, CancellationToken ct)
    {
        var (run, denied) = await RunOfOwnAsync(docId, runId, access, currentUser, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (await FinishRunAsync(run!, request, currentUser.Id!.Value, db, indexer, clock, ct) is { } problem)
        {
            return problem;
        }

        if (request.Status == SiteMapRunStatuses.Done)
        {
            await SiteMapScreenshots.DropOlderAsync(docId, runId, db, store, meter, ct);
        }

        var tracked = await db.SiteMapRuns.AsNoTracking().SingleAsync(r => r.Id == runId, ct);
        return TypedResults.Ok((await RunResponsesAsync([tracked], db, clock, ct))[0]);
    }

    /// <summary>Finishes a running run and updates the doc's text; a problem when the status isn't one a run finishes with.</summary>
    internal static async Task<IResult?> FinishRunAsync(
        SiteMapRun run, FinishSiteMapRunRequest request, Guid actorUserId, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, CancellationToken ct)
    {
        if (request.Status is not (SiteMapRunStatuses.Done or SiteMapRunStatuses.Stopped or SiteMapRunStatuses.Failed))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["A run finishes as done, stopped or failed."] });
        }

        var runId = run.Id;
        var docId = run.DocId;
        var start = new Uri(run.StartUrl);
        var now = clock.GetUtcNow().UtcDateTime;
        var tracked = await db.SiteMapRuns.SingleAsync(r => r.Id == runId, ct);
        tracked.Status = request.Status;
        tracked.Capped = request.Capped;
        tracked.Note = request.Note is { Length: > 0 } note ? Truncate(note, SiteMapRun.MaxNoteLength) : null;
        tracked.SitemapUrls = JsonSerializer.Serialize(
            (request.SitemapUrls ?? []).Select(ParseUrl).OfType<Uri>().Where(u => SiteMapFindings.SameSite(start, u))
                .Select(u => Truncate(Clean(u), SiteMap.MaxUrlLength)).Distinct(StringComparer.Ordinal).Take(SiteMapRun.MaxSitemapUrls),
            JsonSerializerOptions.Web);
        tracked.FinishedAt = now;
        tracked.PageCount = await db.SiteMapPages.CountAsync(p => p.RunId == runId, ct);
        AddGroups(tracked, request.Groups);

        // The doc's text says what the latest run found, for search.
        var map = await db.SiteMaps.AsNoTracking().SingleAsync(m => m.DocId == docId, ct);
        var routing = Routing(tracked, map);
        var routes = (await db.SiteMapPages.AsNoTracking().Where(p => p.RunId == runId).Select(p => new { p.Url, p.Route }).ToListAsync(ct))
            .Select(p => routing.Apply(p.Url, p.Route)).Distinct(StringComparer.Ordinal).Count();
        var doc = await db.Docs.SingleAsync(d => d.Id == docId, ct);
        doc.Content = Summary(tracked, routes);
        doc.UpdatedAt = now;
        doc.UpdatedByUserId = actorUserId;
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await db.SaveChangesAsync(ct);
        return null;
    }

    internal static async Task<IResult> GetPageAsync(Guid docId, Guid runId, string url, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var (map, denied) = await MapAsync(docId, Permission.View, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var page = await db.SiteMapPages.AsNoTracking().SingleOrDefaultAsync(p => p.RunId == runId && p.DocId == docId && p.Url == url, ct);
        if (page is null)
        {
            return TypedResults.NotFound();
        }

        var run = await db.SiteMapRuns.AsNoTracking().SingleAsync(r => r.Id == runId, ct);
        Regroup([page], run, map!);
        return TypedResults.Ok(PageResponse(page, full: true));
    }

    internal static async Task<IResult> SetRouteRulesAsync(
        Guid docId, SetSiteMapRouteRulesRequest request, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var (_, denied) = await MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (request.Rules.Count > SiteMap.MaxRouteRules)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["rules"] = [$"A map keeps at most {SiteMap.MaxRouteRules} rules."] });
        }

        var rules = SiteMapRoutes.Clean(request.Rules);
        if (rules.Count != request.Rules.DistinctBy(r => r.Parent, StringComparer.Ordinal).Count())
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["rules"] = [$"Each rule's parent is a route like /c: starting with /, no spaces or #, at most {SiteMapRoutes.MaxParentLength} characters."],
            });
        }

        var map = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        map.RouteRules = JsonSerializer.Serialize(rules, JsonSerializerOptions.Web);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(rules);
    }

    /* ------------------------------------------------------------------ PageSpeed Insights */

    internal static async Task<IResult> ListAuditsAsync(Guid docId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var (_, denied) = await MapAsync(docId, Permission.View, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var audits = await db.SiteMapAudits.AsNoTracking().Where(a => a.DocId == docId).OrderByDescending(a => a.CreatedAt).Take(500).ToListAsync(ct);
        return TypedResults.Ok(await AuditResponsesAsync(audits, db, ct));
    }

    internal static async Task<IResult> AuditAsync(
        Guid docId, StartSiteMapAuditRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IPageSpeedClient pageSpeed,
        TimeProvider clock, CancellationToken ct)
    {
        var (_, denied) = await MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var strategy = request.Strategy;
        if (strategy is not ("mobile" or "desktop"))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["strategy"] = ["The strategy is mobile or desktop."] });
        }

        // Only the map's own pages: Pinmeld doesn't audit addresses for anyone who asks.
        if (ParseUrl(request.Url) is not { } url || !await db.SiteMapPages.AnyAsync(p => p.DocId == docId && p.Url == Clean(url), ct))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["url"] = ["Choose one of the map's pages."] });
        }

        PageSpeedResult result;
        try
        {
            result = await pageSpeed.AuditAsync(Clean(url), strategy, ct);
        }
        catch (Exception ex) when (ex is PageSpeedException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: "PageSpeed Insights couldn't audit the page.",
                detail: ex is PageSpeedException ? ex.Message : "It didn't answer in time, or its answer couldn't be read. Is the page public?");
        }

        var audit = new SiteMapAudit
        {
            DocId = docId, Url = Clean(url), Strategy = strategy, RequestedByUserId = currentUser.Id!.Value, CreatedAt = clock.GetUtcNow().UtcDateTime,
            Scores = JsonSerializer.Serialize(result.Scores, JsonSerializerOptions.Web), Lab = JsonSerializer.Serialize(result.Lab, JsonSerializerOptions.Web),
            Field = result.Field is null ? null : JsonSerializer.Serialize(result.Field, JsonSerializerOptions.Web),
        };
        db.SiteMapAudits.Add(audit);
        await db.SaveChangesAsync(ct);
        var old = await db.SiteMapAudits.Where(a => a.DocId == docId && a.Url == audit.Url && a.Strategy == strategy)
            .OrderByDescending(a => a.CreatedAt).Skip(SiteMapAudit.Keep).ToListAsync(ct);
        db.SiteMapAudits.RemoveRange(old);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/docs/{docId}/sitemap/audits", (await AuditResponsesAsync([audit], db, ct))[0]);
    }

    private static async Task<List<SiteMapAuditResponse>> AuditResponsesAsync(IReadOnlyList<SiteMapAudit> audits, PinmeldDbContext db, CancellationToken ct)
    {
        var userIds = audits.Select(a => a.RequestedByUserId).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new DocActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        return [.. audits.Select(a => new SiteMapAuditResponse(a.Id, a.Url, a.Strategy,
            ReadOne<PageSpeedScores>(a.Scores) ?? new PageSpeedScores(null, null, null, null), ReadOne<PageSpeedLab>(a.Lab) ?? new PageSpeedLab(null, null, null, null, null),
            ReadOne<PageSpeedField>(a.Field), people.GetValueOrDefault(a.RequestedByUserId) ?? new DocActor(a.RequestedByUserId, "Someone"), a.CreatedAt))];
    }

    /// <summary>The doc's text: what it maps and what the latest run found.</summary>
    internal static string Summary(SiteMapRun? run, int routes = 0) =>
        run is null
            ? "Site map: nothing mapped yet. Open the site, then choose Map this site in the Pinmeld extension.\n"
            : $"Site map of [{run.StartUrl}]({run.StartUrl})\n\n{run.PageCount} pages, {routes} routes · mapped {run.StartedAt:yyyy-MM-dd}\n";

    /* ------------------------------------------------------------------ helpers */

    internal static async Task<(SiteMap? Map, IResult? Denied)> MapAsync(Guid docId, Permission permission, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var map = await db.SiteMaps.AsNoTracking()
            .Where(m => m.DocId == docId && db.Docs.Any(d => d.Id == docId && d.DeletedAt == null && d.Kind == DocKinds.SiteMap)).SingleOrDefaultAsync(ct);
        if (map is null)
        {
            return (null, TypedResults.NotFound());
        }

        var check = await access.CheckDocAsync(docId.AsDoc(), permission, ct);
        return check.IsAllowed ? (map, null) : (null, check.Denied!);
    }

    /// <summary>A running run of the map, started by the caller, who can still edit the map.</summary>
    internal static async Task<(SiteMapRun? Run, IResult? Denied)> RunOfOwnAsync(
        Guid docId, Guid runId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var (_, denied) = await MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return (null, denied);
        }

        var run = await db.SiteMapRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.DocId == docId, ct);
        if (run is null || run.StartedByUserId != currentUser.Id || run.OnServer)
        {
            return (null, TypedResults.NotFound());
        }

        return run.Status == SiteMapRunStatuses.Running
            ? (run, null)
            : (null, TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "That run has finished."));
    }

    internal static async Task<List<SiteMapRunResponse>> RunResponsesAsync(IReadOnlyList<SiteMapRun> runs, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var userIds = runs.Select(r => r.StartedByUserId).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new DocActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        var runningIds = runs.Where(r => r.Status == SiteMapRunStatuses.Running).Select(r => r.Id).ToList();
        var lastPage = runningIds.Count == 0 ? [] : await db.SiteMapPages.AsNoTracking().Where(p => runningIds.Contains(p.RunId))
            .GroupBy(p => p.RunId).Select(g => new { RunId = g.Key, At = g.Max(p => p.CrawledAt) }).ToDictionaryAsync(x => x.RunId, x => x.At, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        return [.. runs.Select(r =>
        {
            // A run whose extension went quiet (its tab closed, the computer slept), or whose crawler did, is shown as stopped.
            var since = lastPage.TryGetValue(r.Id, out var at) ? at : r.ClaimedAt ?? r.StartedAt;
            var silent = r.Status == SiteMapRunStatuses.Running && now - since > Silent;
            return new SiteMapRunResponse(r.Id, r.StartUrl, silent ? SiteMapRunStatuses.Stopped : r.Status, r.Capped, r.PageCount, r.MaxPages,
                silent ? "The crawl stopped answering before it finished." : r.Note,
                people.GetValueOrDefault(r.StartedByUserId) ?? new DocActor(r.StartedByUserId, "Someone"), r.StartedAt, r.FinishedAt, Read<string>(r.Groups),
                r.OnServer, r.StopRequested, r.Screenshots);
        })];
    }

    /// <summary>How a run's pages group into routes: what it learned, then the map's rules.</summary>
    private static SiteMapRoutes Routing(SiteMapRun run, SiteMap map) => new(Read<string>(run.Groups), Read<SiteMapRouteRule>(map.RouteRules));

    /// <summary>The pages' routes, and their links', regrouped (not saved: the rules can change later).</summary>
    private static void Regroup(IReadOnlyList<SiteMapPage> pages, SiteMapRun run, SiteMap map)
    {
        var routing = Routing(run, map);
        if (routing.IsEmpty)
        {
            return;
        }

        foreach (var page in pages)
        {
            page.Route = routing.Apply(page.Url, page.Route);
            var links = Read<SiteMapLink>(page.Links);
            if (links.Count > 0)
            {
                page.Links = JsonSerializer.Serialize(links.Select(l => l with { Route = routing.Apply(l.Url, l.Route) }), JsonSerializerOptions.Web);
            }
        }
    }

    /// <summary>Adds what the crawl has learned so far to the run's groups.</summary>
    private static void AddGroups(SiteMapRun run, IReadOnlyList<string>? learned)
    {
        if (learned is not { Count: > 0 })
        {
            return;
        }

        var groups = Read<string>(run.Groups).Concat(SiteMapRoutes.CleanGroups(learned)).Distinct(StringComparer.Ordinal).Take(SiteMapRun.MaxGroups);
        run.Groups = JsonSerializer.Serialize(groups, JsonSerializerOptions.Web);
    }

    internal static List<T> Read<T>(string? json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<T>>(json, JsonSerializerOptions.Web) ?? [];

    private static T? ReadOne<T>(string? json)
        where T : class => string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web);

    /// <summary>A stored page as sent; <paramref name="full"/> false leaves out its skeleton and the elements axe reported.</summary>
    private static SiteMapPageResponse PageResponse(SiteMapPage p, bool full)
    {
        var axe = p.Axe is null ? null : Read<AxeViolation>(p.Axe);
        return new SiteMapPageResponse(p.Url, p.Route, p.FinalUrl, p.Status, p.Title, p.Depth, p.Error, Read<SiteMapLink>(p.Links), Read<SiteMapClickable>(p.Clickables),
            ReadOne<SiteMapTiming>(p.Timing), full ? ReadOne<SiteMapSkeleton>(p.Skeleton) : null,
            full ? axe : axe?.Select(v => v with { Nodes = [] }).ToList(), p.AxeError,
            p.ScreenshotKey is null ? null : new SiteMapScreenshotResponse(p.ScreenshotWidth, p.ScreenshotHeight));
    }

    /// <summary>An absolute http or https address, or null.</summary>
    internal static Uri? ParseUrl(string? value) =>
        value is { Length: > 0 and <= SiteMap.MaxUrlLength } && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.UserInfo.Length == 0
            ? uri
            : null;

    /// <summary>The address as pages are kept by: without its query or fragment (a <c>#/</c> route stays).</summary>
    internal static string Clean(Uri uri)
    {
        var fragment = uri.Fragment.StartsWith("#/", StringComparison.Ordinal) || uri.Fragment.StartsWith("#!/", StringComparison.Ordinal) ? uri.Fragment : "";
        return $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}{fragment}";
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>A link's full addresses, kept only where they're the linked page with a query: nowhere else.</summary>
    private static List<string>? Opens(string url, IReadOnlyList<string>? opens)
    {
        var kept = (opens ?? [])
            .Select(o => ParseUrl(o) is { } uri && uri.Query.Length > 1 && Clean(uri) == url && uri.AbsoluteUri.Length <= SiteMap.MaxUrlLength ? uri.AbsoluteUri : null)
            .OfType<string>().Distinct(StringComparer.Ordinal).Take(SiteMapLink.MaxOpens).ToList();
        return kept.Count > 0 ? kept : null;
    }
}

using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.SiteMaps;

/// <summary>
/// Reading site maps: every one a person can see, one with its runs, a run's pages, and a page.
/// </summary>
internal static class SiteMapQueries
{
    /// <summary>A running crawl that sends nothing for this long has stopped (its tab was closed, say).</summary>
    internal static readonly TimeSpan Silent = TimeSpan.FromMinutes(15);

    /* ------------------------------------------------------------------ reading */

    internal static async Task<IResult> ListAsync(string origin, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (SiteMapRuns.ParseUrl(origin) is not { } site)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["origin"] = ["Give an http or https address."] });
        }

        var prefix = $"{site.Scheme}://{site.Authority}";
        var all = await db.SiteMaps.AsNoTracking()
            .Where(m => m.StartUrl == prefix || m.StartUrl.StartsWith(prefix + "/"))
            .Select(m => new { m.DocId, m.OrganizationId, m.StartUrl, m.TakeScreenshots }).ToListAsync(ct);
        var visible = await DocAccess.VisibleAsync(db, currentUser.Id!.Value, [.. all.Select(m => m.DocId)], ct);
        var docs = await db.Docs.AsNoTracking().Where(d => visible.Contains(d.Id) && d.DeletedAt == null && d.Kind == DocKinds.SiteMap)
            .Select(d => new { d.Id, d.Title, d.ProjectId }).ToListAsync(ct);
        var maps = all.Join(docs, m => m.DocId, d => d.Id, (m, d) => new { m.DocId, m.OrganizationId, m.StartUrl, m.TakeScreenshots, d.Title, d.ProjectId }).ToList();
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
    internal static SiteMapRoutes Routing(SiteMapRun run, SiteMap map) => new(Read<string>(run.Groups), Read<SiteMapRouteRule>(map.RouteRules));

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

    internal static List<T> Read<T>(string? json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<T>>(json, JsonSerializerOptions.Web) ?? [];

    internal static T? ReadOne<T>(string? json)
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
}

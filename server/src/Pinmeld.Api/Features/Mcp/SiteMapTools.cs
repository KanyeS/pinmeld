using System.ComponentModel;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Pinmeld.Api.Features.Mcp;

/// <summary>
/// Site maps for MCP clients: what a run found (routes, the links between them, problems, and what changed since the run
/// before), one page in full, and a run on the server's crawler. Reading is for anyone who can see the map; running is for
/// the organisation's Admins and Owners only, as an assistant shouldn't set a crawler loose on a site on a whim.
/// </summary>
[McpServerToolType]
internal static class SiteMapTools
{
    /// <summary>Hidden and refused while site maps (or docs) are turned off.</summary>
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal) { "read_site_map", "read_site_map_page", "run_site_map" };

    private const int MaxRuns = 10;
    private const int MaxRoutes = 300;
    private const int MaxLinksPerRoute = 25;
    private const int MaxFindings = 150;
    private const int MaxFindingPages = 10;
    private const int MaxChanges = 50;
    private const int MaxAddresses = 10;

    private static readonly HashSet<string> Finished = new(StringComparer.Ordinal) { SiteMapRunStatuses.Done, SiteMapRunStatuses.Stopped };

    /// <summary>Kinds of finding about many pages: the same finding however its first page changes.</summary>
    private static readonly HashSet<string> SiteWide = new(StringComparer.Ordinal) { "accessibility", "structure", "keyboard", "feature" };

    [McpServerTool(Name = "read_site_map", ReadOnly = true), Description(
        "What a site map's run found: its runs (newest first), and for one run (the latest finished one unless runId is given) " +
        "its routes (pages grouped by address pattern, like /product/:slug, with an example page, status, depth, the routes it " +
        "links to and how many accessibility problems its example page has), its findings (broken links, unreachable pages, " +
        "keyboard and accessibility problems, slow pages, with the pages involved), and what changed since the finished run " +
        "before it (routes added and gone, pages newly broken and fixed, findings new and resolved). Long lists are cut short " +
        "and say so. For one page in full, with the CSS selectors of the elements at fault, use read_site_map_page.")]
    public static async Task<string> ReadSiteMap(
        [Description("Site map id (kind \"sitemap\" in list_docs)")] Guid mapId, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo,
        IHttpContextAccessor http, TimeProvider clock, CancellationToken ct,
        [Description("A run id from the map's runs; omit for the latest finished run")] Guid? runId = null)
    {
        var map = ToolResults.Value<SiteMapResponse>(await SiteMapEndpoints.GetAsync(mapId, access, db, demo, http.HttpContext!, clock, ct));
        var chosen = runId is { } id
            ? map.Runs.FirstOrDefault(r => r.Id == id) ?? throw new McpException("That run isn't one of this map's runs.")
            : map.Runs.FirstOrDefault(r => Finished.Contains(r.Status)) ?? (map.Runs.Count > 0 ? map.Runs[0] : null);
        var runs = map.Runs.Take(MaxRuns).Select(r => new
        {
            r.Id, r.Status, r.StartUrl, r.PageCount, r.Capped, r.OnServer, r.StartedAt, r.FinishedAt, r.Note, StartedBy = r.StartedBy.DisplayName,
        });
        if (chosen is null)
        {
            return ToolResults.ToJson(new { map.StartUrl, Runs = runs, Note = "This map hasn't been run yet." });
        }

        var detail = await RunAsync(mapId, chosen.Id, access, db, clock, ct);
        var earlier = map.Runs.SkipWhile(r => r.Id != chosen.Id).Skip(1).FirstOrDefault(r => Finished.Contains(r.Status));
        var changes = earlier is null ? null : Compare(earlier, await RunAsync(mapId, earlier.Id, access, db, clock, ct), detail);

        var routes = Routes(detail.Pages);
        var findings = detail.Findings.Take(MaxFindings).Select(f => new
        {
            f.Kind, f.Severity, f.Title, f.Detail, f.Url, f.Rule,
            Pages = f.Pages.Take(MaxFindingPages), MorePages = Math.Max(0, f.Pages.Count - MaxFindingPages),
        });
        return ToolResults.ToJson(new
        {
            map.StartUrl,
            Runs = runs,
            MoreRuns = Math.Max(0, map.Runs.Count - MaxRuns),
            Run = new { chosen.Id, chosen.Status, chosen.StartUrl, chosen.PageCount, chosen.Capped, chosen.StartedAt, chosen.FinishedAt, chosen.Note },
            RouteCount = routes.Count,
            Routes = routes.Take(MaxRoutes),
            FindingCount = detail.Findings.Count,
            Findings = findings,
            ChangesSinceRun = earlier?.Id,
            Changes = changes,
        });
    }

    [McpServerTool(Name = "read_site_map_page", ReadOnly = true), Description(
        "One page of a site map's run in full: status, title, depth, load timing, the accessibility rules it breaks with the CSS " +
        "selectors and HTML of the elements at fault, problems with its structure (headings, labels, landmarks), clickable things " +
        "keyboards can't reach, its links, and the full addresses (with a query) links reached it at, which some pages need to " +
        "show anything. Pages are kept without their query: give the address as read_site_map lists it.")]
    public static async Task<string> ReadSiteMapPage(
        [Description("Site map id")] Guid mapId, [Description("Run id, from read_site_map")] Guid runId,
        [Description("The page's address, as read_site_map lists it")] string url, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var result = await SiteMapEndpoints.GetPageAsync(mapId, runId, url, access, db, ct);
        if (result is Microsoft.AspNetCore.Http.HttpResults.NotFound
            && Uri.TryCreate(url, UriKind.Absolute, out var parsed) && (parsed.Query.Length > 0 || parsed.Fragment.Length > 0))
        {
            url = parsed.GetLeftPart(UriPartial.Path);
            result = await SiteMapEndpoints.GetPageAsync(mapId, runId, url, access, db, ct);
        }

        if (result is Microsoft.AspNetCore.Http.HttpResults.NotFound)
        {
            throw new McpException("That run has no page at that address. read_site_map lists the run's pages by route.");
        }

        var page = ToolResults.Value<SiteMapPageResponse>(result);

        // Where links reached it with a query: pages are kept without one.
        var linking = await db.SiteMapPages.AsNoTracking().Where(p => p.RunId == runId && p.DocId == mapId && p.Links.Contains(url))
            .Select(p => p.Links).ToListAsync(ct);
        var addresses = linking.SelectMany(SiteMapEndpoints.Read<SiteMapLink>).Where(l => l.Url == url && l.Opens is not null)
            .SelectMany(l => l.Opens!).Distinct(StringComparer.Ordinal).Take(MaxAddresses).ToList();
        return ToolResults.ToJson(new
        {
            page.Url, page.Route, page.FinalUrl, page.Status, page.Title, page.Depth, page.Error,
            FoundAt = addresses,
            page.Timing,
            Accessibility = page.Axe?.Select(v => new { v.Id, v.Impact, v.Help, v.Url, v.Count, Elements = v.Nodes.Select(n => new { Selector = n.S, n.Html }) }),
            page.AxeError,
            Structure = page.Skeleton is null ? null : new
            {
                Page = page.Skeleton.Issues,
                Elements = page.Skeleton.Blocks.Where(b => b.I is { Count: > 0 })
                    .Select(b => new { Kind = b.K, Label = b.T, Level = b.L, Problems = b.I, Selector = b.S }),
            },
            KeyboardCantReach = page.Clickables,
            Links = page.Links.Select(l => new { l.Url, l.Text }),
        });
    }

    [McpServerTool(Name = "run_site_map", OpenWorld = true), Description(
        "Run a site map again on the server's crawler: it follows the site's links from the map's start address in a browser on " +
        "the server, checking each page, and the run shows up in read_site_map once it's taken (usually within a minute; a run " +
        "of 200 pages takes a few minutes). Only the organisation's Admins and Owners can run maps from here. Refused when this " +
        "Pinmeld has no crawler, when the map has a run going already, or when the site hasn't been verified for the map.")]
    public static async Task<string> RunSiteMap(
        [Description("Site map id")] Guid mapId, IHttpContextAccessor http, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        IOptions<SiteMapOptions> options, TimeProvider clock, CancellationToken ct,
        [Description("The most pages to visit (1 to 1000); omit for 200")] int? maxPages = null)
    {
        var seen = await access.CheckDocAsync(mapId, Permission.View, ct);
        if (!seen.IsAllowed)
        {
            ToolResults.Value<object>(seen.Denied!);
        }

        // An assistant runs maps only for the map's organisation's Admins and Owners (not people it's shared with from elsewhere).
        var orgId = await db.SiteMaps.AsNoTracking().Where(m => m.DocId == mapId).Select(m => (Guid?)m.OrganizationId).SingleOrDefaultAsync(ct)
            ?? throw new McpException("That isn't a site map.");
        if (await access.GetOrganizationRoleAsync(orgId, ct) is not >= Role.Admin)
        {
            throw new McpException("Only the organisation's Admins and Owners can run site maps from an assistant. Others can run it in Pinmeld.");
        }

        var run = ToolResults.Value<SiteMapRunResponse>(await SiteMapServerEndpoints.QueueAsync(
            mapId, new StartServerSiteMapRunRequest(maxPages), http.HttpContext!, access, currentUser, db, options, clock, ct));
        return ToolResults.ToJson(new
        {
            run.Id, run.Status, run.StartUrl, run.MaxPages, run.StartedAt,
            Note = "Queued for the server's crawler. Read it with read_site_map (and this run's id) once it's done.",
        });
    }

    private static async Task<SiteMapRunDetailResponse> RunAsync(Guid mapId, Guid runId, AccessService access, PinmeldDbContext db, TimeProvider clock, CancellationToken ct) =>
        ToolResults.Value<SiteMapRunDetailResponse>(await SiteMapEndpoints.GetRunAsync(mapId, runId, access, db, clock, ct));

    /// <summary>Pages grouped by route, shallowest first, with the routes each links to.</summary>
    private static List<object> Routes(IReadOnlyList<SiteMapPageResponse> pages)
    {
        var routeOf = pages.GroupBy(p => p.Url, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Route, StringComparer.Ordinal);
        return
        [
            .. pages.GroupBy(p => p.Route, StringComparer.Ordinal)
                .Select(g => (Route: g.Key, Pages: g.OrderBy(p => p.Depth).ThenBy(p => p.Url, StringComparer.Ordinal).ToList()))
                .OrderBy(r => r.Pages[0].Depth).ThenBy(r => r.Route, StringComparer.Ordinal)
                .Select(r =>
                {
                    var example = r.Pages[0];
                    var linksTo = r.Pages.SelectMany(p => p.Links)
                        .Select(l => routeOf.TryGetValue(l.Url, out var route) ? route : l.Url)
                        .Where(x => x != r.Route).Distinct(StringComparer.Ordinal).ToList();
                    return (object)new
                    {
                        r.Route,
                        Pages = r.Pages.Count,
                        Example = example.Url,
                        example.Title,
                        example.Status,
                        example.Depth,
                        Broken = r.Pages.Count(IsBroken),
                        AccessibilityProblems = example.Axe?.Sum(v => v.Count),
                        LinksTo = linksTo.Take(MaxLinksPerRoute),
                        MoreLinks = Math.Max(0, linksTo.Count - MaxLinksPerRoute),
                    };
                }),
        ];
    }

    private static bool IsBroken(SiteMapPageResponse p) => p.Error is not null || p.Status >= 400;

    private static string Key(SiteMapFindingResponse f) =>
        SiteWide.Contains(f.Kind) ? $"{f.Kind}|{f.Rule ?? f.Title}" : $"{f.Kind}|{f.Rule ?? f.Title}|{f.Url}";

    /// <summary>What changed from an earlier run to a later one (as the map's Changes tab shows it).</summary>
    private static object Compare(SiteMapRunResponse earlierRun, SiteMapRunDetailResponse earlier, SiteMapRunDetailResponse later)
    {
        var routesBefore = earlier.Pages.Select(p => p.Route).ToHashSet(StringComparer.Ordinal);
        var routesAfter = later.Pages.Select(p => p.Route).ToHashSet(StringComparer.Ordinal);
        var before = earlier.Pages.GroupBy(p => p.Url, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var after = later.Pages.GroupBy(p => p.Url, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var keysBefore = earlier.Findings.Select(Key).ToHashSet(StringComparer.Ordinal);
        var keysAfter = later.Findings.Select(Key).ToHashSet(StringComparer.Ordinal);
        static object Brief(SiteMapPageResponse p) => new { p.Url, p.Status, p.Error };
        static object Finding(SiteMapFindingResponse f) => new { f.Kind, f.Severity, f.Title, f.Url, f.Rule };
        return new
        {
            Since = earlierRun.StartedAt,
            RoutesAdded = routesAfter.Except(routesBefore).Order(StringComparer.Ordinal).Take(MaxChanges),
            RoutesGone = routesBefore.Except(routesAfter).Order(StringComparer.Ordinal).Take(MaxChanges),
            NewlyBroken = later.Pages.Where(p => IsBroken(p) && before.TryGetValue(p.Url, out var b) && !IsBroken(b)).Take(MaxChanges).Select(Brief),
            Fixed = earlier.Pages.Where(p => IsBroken(p) && after.TryGetValue(p.Url, out var a) && !IsBroken(a)).Take(MaxChanges).Select(Brief),
            NewFindings = later.Findings.Where(f => !keysBefore.Contains(Key(f))).Take(MaxChanges).Select(Finding),
            ResolvedFindings = earlier.Findings.Where(f => !keysAfter.Contains(Key(f))).Take(MaxChanges).Select(Finding),
        };
    }
}

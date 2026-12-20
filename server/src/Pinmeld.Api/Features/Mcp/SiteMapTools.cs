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
/// the organisation's Admins and Owners only, as an assistant shouldn't set a crawler loose on a site on a whim. Checklists
/// on elements are read by anyone who can see the map, and kept (added to, ticked, changed) by its Commenters and above, as
/// in Pinmeld.
/// </summary>
[McpServerToolType]
internal static class SiteMapTools
{
    /// <summary>Hidden and refused while site maps (or docs) are turned off.</summary>
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "read_site_map", "read_site_map_page", "run_site_map", "read_site_map_checklists", "add_site_map_checks", "update_site_map_check",
        "remove_site_map_check",
    };

    private const int MaxRuns = 10;
    private const int MaxRoutes = 300;
    private const int MaxLinksPerRoute = 25;
    private const int MaxFindings = 150;
    private const int MaxFindingPages = 10;
    private const int MaxChecklistElements = 300;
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
            f.Kind, f.Severity, f.Title, f.Detail, f.Url, f.Rule, f.SiteWide,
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
        "keyboards can't reach, everything on it a person can use (links, buttons, fields, tabs, menu items, anything focusable; " +
        "with their names, states and CSS selectors, those with problems unless allElements), its links, and the full addresses (with a query) links reached it at, which some pages need to " +
        "show anything, and the checklists kept on its elements (with this run's ticks). With allElements, every element of the " +
        "page and every control with its CSS selector, to start a checklist on one with add_site_map_checks. Pages are kept without their query: " +
        "give the address as read_site_map lists it.")]
    public static async Task<string> ReadSiteMapPage(
        [Description("Site map id")] Guid mapId, [Description("Run id, from read_site_map")] Guid runId,
        [Description("The page's address, as read_site_map lists it")] string url, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo,
        IHttpContextAccessor http, CancellationToken ct,
        [Description("List every element of the page (its kind, label and CSS selector), not only those with problems: to choose one to keep a checklist on")]
        bool allElements = false)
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
        var checks = ToolResults.Value<SiteMapChecksResponse>(await SiteMapChecks.ListAsync(mapId, runId, access, db, demo, http.HttpContext!, ct));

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
                Elements = page.Skeleton.Blocks.Where(b => allElements || b.I is { Count: > 0 })
                    .Select(b => new { Kind = b.K, Label = b.T, Level = b.L, Problems = b.I, Selector = b.S }),
            },
            Controls = page.Skeleton?.Controls is not { } controls ? null : new
            {
                Count = controls.Count,
                MoreNotListed = page.Skeleton.ControlsCapped,
                ByRole = controls.GroupBy(c => c.K).ToDictionary(g => g.Key, g => g.Count()),
                Listed = controls.Where(c => allElements || c.I is { Count: > 0 })
                    .Select(c => new { Role = c.K, Name = c.N, Element = c.T, States = c.St, Problems = c.I, Selector = c.S }),
            },
            Checklists = Checklists(checks.Checks.Where(c => c.Route == page.Route), page),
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
        var seen = await access.CheckDocAsync(mapId.AsDoc(), Permission.View, ct);
        if (!seen.IsAllowed)
        {
            ToolResults.Value<object>(seen.Denied!);
        }

        // An assistant runs maps only for the map's organisation's Admins and Owners (not people it's shared with from elsewhere).
        var orgId = await db.SiteMaps.AsNoTracking().Where(m => m.DocId == mapId).Select(m => (Guid?)m.OrganizationId).SingleOrDefaultAsync(ct)
            ?? throw new McpException("That isn't a site map.");
        if (await access.GetOrganizationRoleAsync(orgId.AsOrganization(), ct) is not >= Role.Admin)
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

    [McpServerTool(Name = "read_site_map_checklists", ReadOnly = true), Description(
        "The checklists people keep on a site map's elements: things a crawl can't check (that a field's error is read out, " +
        "that a form works with the keyboard alone), by route and element (its CSS selector; \"body\" for a page as a whole), " +
        "each item with its id and whether it's ticked on the run (the latest unless runId is given; when the map keeps ticks " +
        "for good, runs don't matter). To go through them: open the element's page in a browser, try each item, tick what " +
        "passes with update_site_map_check, and leave a Pinmeld comment on the element for what fails.")]
    public static async Task<string> ReadSiteMapChecklists(
        [Description("Site map id")] Guid mapId, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, IHttpContextAccessor http,
        TimeProvider clock, CancellationToken ct,
        [Description("A run id from read_site_map; omit for the latest")] Guid? runId = null,
        [Description("Only the items not ticked yet")] bool openOnly = false,
        [Description("Only this route's, like /checkout or /product/:slug")] string? route = null)
    {
        var data = ToolResults.Value<SiteMapChecksResponse>(await SiteMapChecks.ListAsync(mapId, runId, access, db, demo, http.HttpContext!, ct));
        var routes = await RouteExamplesAsync(mapId, data.RunId, access, db, clock, ct);
        var groups = data.Checks
            .Where(c => route is null || c.Route == route)
            .GroupBy(c => (c.Route, c.Selector))
            .Select(g => new
            {
                g.Key.Route,
                Page = routes.GetValueOrDefault(g.Key.Route),
                g.Key.Selector,
                Element = g.First().Selector == SiteMapChecks.PageSelector ? "the whole page" : g.First().Kind,
                g.First().Label,
                Ticked = g.Count(c => c.Done is not null),
                Total = g.Count(),
                Items = g.Where(c => !openOnly || c.Done is null).Select(Item).ToList(),
            })
            .Where(g => g.Items.Count > 0)
            .ToList();
        return ToolResults.ToJson(new
        {
            data.StartUrl,
            data.ResetEachRun,
            data.RunId,
            CanEdit = data.CanEdit,
            Ticked = data.Checks.Count(c => c.Done is not null),
            Total = data.Checks.Count,
            ElementCount = groups.Count,
            Elements = groups.Take(MaxChecklistElements),
            Note = data.Checks.Count == 0
                ? "No checklists yet. read_site_map_page with allElements lists a page's elements; add_site_map_checks starts one."
                : groups.Count > MaxChecklistElements ? $"Only the first {MaxChecklistElements} elements: give a route for the rest." : null,
        });
    }

    [McpServerTool(Name = "add_site_map_checks", OpenWorld = false), Description(
        "Add items to the checklist on one element of a site map's page (or the page as a whole, with selector \"body\"), " +
        "for things a crawl can't check: keyboard use, focus, error messages and how they're announced, autocomplete, " +
        "captions… Short, checkable statements, like \"A wrong value shows an error next to the field\". Take the route and " +
        "selector from read_site_map_page (with allElements). At most 40 items an element. Commenters and above.")]
    public static async Task<string> AddSiteMapChecks(
        [Description("Site map id")] Guid mapId,
        [Description("The page's route, as read_site_map_page gives it")] string route,
        [Description("The element's CSS selector, from read_site_map_page; \"body\" for the page as a whole")] string selector,
        [Description("The items to add, in order")] string[] texts,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, Demo.DemoPolicy demo, IHttpContextAccessor http, TimeProvider clock,
        CancellationToken ct,
        [Description("The element's kind (field, button, link, heading, form, image…) or a control's role, as read_site_map_page gives it")] string? kind = null,
        [Description("The element's label, as read_site_map_page gives it")] string? label = null)
    {
        var added = ToolResults.Value<List<SiteMapCheckResponse>>(await SiteMapChecks.AddAsync(
            mapId, new AddSiteMapChecksRequest(route, selector, kind, label, texts), access, currentUser, db, demo, http.HttpContext!, clock, ct));
        return ToolResults.ToJson(new { Added = added.Select(Item) });
    }

    [McpServerTool(Name = "update_site_map_check", OpenWorld = false), Description(
        "Tick or untick an item of a site map's checklist, and/or change its text. Ticks go on the run given (the latest when " +
        "left out) when the map unticks everything for each run, or for good otherwise. Tick only what you've tried and seen " +
        "pass. Commenters and above.")]
    public static async Task<string> UpdateSiteMapCheck(
        [Description("Site map id")] Guid mapId, [Description("The item's id, from read_site_map_checklists")] Guid checkId,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, Demo.DemoPolicy demo, IHttpContextAccessor http, TimeProvider clock,
        CancellationToken ct,
        [Description("true to tick it, false to untick it; omit to leave it")] bool? done = null,
        [Description("New text; omit to leave it")] string? text = null,
        [Description("The run to tick it on; omit for the latest")] Guid? runId = null)
    {
        if (done is null && text is null)
        {
            throw new McpException("Give done, text or both.");
        }

        SiteMapCheckResponse? item = null;
        if (text is not null)
        {
            item = ToolResults.Value<SiteMapCheckResponse>(await SiteMapChecks.UpdateAsync(
                mapId, checkId, new UpdateSiteMapCheckRequest(text), access, db, demo, http.HttpContext!, ct));
        }

        if (done is { } tick)
        {
            item = ToolResults.Value<SiteMapCheckResponse>(await SiteMapChecks.SetDoneAsync(
                mapId, checkId, new SetSiteMapCheckDoneRequest(tick, runId), access, currentUser, db, demo, http.HttpContext!, clock, ct));
        }

        return ToolResults.ToJson(Item(item!));
    }

    [McpServerTool(Name = "remove_site_map_check", Destructive = true, OpenWorld = false), Description(
        "Remove an item from a site map's checklist, with its ticks on every run. Commenters and above.")]
    public static async Task<string> RemoveSiteMapCheck(
        [Description("Site map id")] Guid mapId, [Description("The item's id, from read_site_map_checklists")] Guid checkId,
        AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, IHttpContextAccessor http, CancellationToken ct)
    {
        ToolResults.Ok(await SiteMapChecks.DeleteAsync(mapId, checkId, access, db, demo, http.HttpContext!, ct));
        return ToolResults.ToJson(new { Removed = checkId });
    }

    private static object Item(SiteMapCheckResponse c) => new
    {
        c.Id, c.Text, Ticked = c.Done is not null, TickedBy = c.Done?.By.DisplayName, TickedAt = c.Done?.At,
    };

    /// <summary>A page's checklists, by element, saying when an element isn't on the page any more.</summary>
    private static IEnumerable<object> Checklists(IEnumerable<SiteMapCheckResponse> checks, SiteMapPageResponse page)
    {
        var found = page.Skeleton?.Blocks.Select(b => b.S).OfType<string>()
            .Concat(page.Skeleton?.Controls?.Select(c => c.S) ?? []).ToHashSet(StringComparer.Ordinal);
        return checks.GroupBy(c => c.Selector).Select(g => (object)new
        {
            Selector = g.Key,
            Element = g.Key == SiteMapChecks.PageSelector ? "the whole page" : g.First().Kind,
            g.First().Label,
            OnThisPage = g.Key == SiteMapChecks.PageSelector || found is null ? (bool?)null : found.Contains(g.Key),
            Items = g.Select(Item),
        });
    }

    /// <summary>
    /// An address for each route of a run (its shallowest page), so a checklist's element can be opened: routes as the map
    /// groups them now, as checklists are kept.
    /// </summary>
    private static async Task<Dictionary<string, string>> RouteExamplesAsync(
        Guid mapId, Guid? runId, AccessService access, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var run = runId ?? await db.SiteMapRuns.AsNoTracking().Where(r => r.DocId == mapId).OrderByDescending(r => r.StartedAt)
            .Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
        if (run is not { } id)
        {
            return [];
        }

        var detail = await RunAsync(mapId, id, access, db, clock, ct);
        return detail.Pages.GroupBy(p => p.Route, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Depth).ThenBy(p => p.Url, StringComparer.Ordinal).First().Url, StringComparer.Ordinal);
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
        SiteWide.Contains(f.Kind) ? $"{f.Kind}|{f.Rule ?? f.Title}{(f.SiteWide ? "|site-wide" : "")}" : $"{f.Kind}|{f.Rule ?? f.Title}|{f.Url}";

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
        static object Finding(SiteMapFindingResponse f) => new { f.Kind, f.Severity, f.Title, f.Url, f.Rule, f.SiteWide };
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

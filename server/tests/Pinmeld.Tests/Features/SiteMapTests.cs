using System.Net;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Domain.Projects;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Tests.Features;

public sealed record SiteMapRunDto(Guid Id, string StartUrl, string Status, bool Capped, int PageCount, int MaxPages, string? Note);

public sealed record SiteMapDto(string StartUrl, bool CanRun, List<SiteMapRunDto> Runs);

public sealed record SiteMapPageDto(string Url, string Route, string? FinalUrl, int? Status, string Title, int Depth, string? Error, List<SiteMapLink> Links);

public sealed record SiteMapFindingDto(string Kind, string Severity, string Title, string? Url, List<string> Pages);

public sealed record SiteMapRunDetailDto(SiteMapRunDto Run, List<SiteMapPageDto> Pages, List<SiteMapFindingDto> Findings);

public sealed record SiteMapSummaryDto(Guid DocId, string Title, string StartUrl, DateTime? LastRunAt);

/// <summary>
/// Site maps: the extension crawls a site's links in the person's browser and sends the pages here; the server keeps the
/// runs and works out what they found.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class SiteMapTests(PinmeldApiFactory factory)
{
    private const string Site = "https://shop.example.com";

    private async Task<(Guid OrgId, HttpClient Ana, HttpClient Viewer, HttpClient Ben, Guid MapId)> MapAsync(Guid? productId = null, HttpClient? admin = null, Guid? orgId = null)
    {
        admin ??= await factory.SignInAsAdminAsync();
        var org = orgId ?? (await Scenario.CreateOrganizationAsync(admin)).Id;
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org, "Commenter");
        var (ben, _) = await Scenario.AddMemberAsync(factory, admin, org, "Commenter");
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org, "Viewer");
        using var created = await ana.PostJsonAsync($"/api/orgs/{org}/docs", new { title = $"Shop map {Guid.NewGuid():N}", kind = "sitemap", projectId = productId });
        return (org, ana, viewer, ben, (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id);
    }

    private static async Task<SiteMapRunDto> StartAsync(HttpClient client, Guid mapId, string startUrl = Site + "/", int? maxPages = null)
    {
        using var response = await client.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs", new { startUrl, maxPages });
        return await response.ReadAsync<SiteMapRunDto>(HttpStatusCode.Created);
    }

    private static object Page(string path, int depth, params string[] links) => new
    {
        url = Site + path, route = path, status = 200, title = path, depth,
        links = links.Select(l => new { url = Site + l, route = l, text = l.Trim('/') }).ToArray(),
    };

    private static async Task<SiteMapRunDetailDto> RunAsync(HttpClient client, Guid mapId, Guid runId)
    {
        using var response = await client.GetAsync(new Uri($"/api/docs/{mapId}/sitemap/runs/{runId}", UriKind.Relative));
        return await response.ReadAsync<SiteMapRunDetailDto>();
    }

    [Fact]
    public async Task A_run_keeps_the_pages_sent_and_reports_what_it_found()
    {
        var (_, ana, viewer, _, mapId) = await MapAsync();
        var run = await StartAsync(ana, mapId);
        Assert.Equal("running", run.Status);
        Assert.Equal(200, run.MaxPages);

        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages", new
        {
            pages = new object[]
            {
                Page("/", 0, "/products", "/gone", "https://elsewhere.example.org/x"),
                Page("/products", 1, "/products/42"),
                new { url = Site + "/gone", route = "/gone", status = 404, title = "Not found", depth = 1 },
                new
                {
                    url = Site + "/products/42", route = "/products/:id", status = 200, title = "Widget", depth = 2,
                    clickables = new[] { new { text = "Add to basket", element = "div.buy" } },
                },
            },
        }).ExpectAsync(HttpStatusCode.OK);
        using (var finished = await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/finish",
            new { status = "done", sitemapUrls = new[] { Site + "/secret-sale", Site + "/products/", "https://elsewhere.example.org/" } }))
        {
            var done = await finished.ReadAsync<SiteMapRunDto>();
            Assert.Equal("done", done.Status);
            Assert.Equal(4, done.PageCount);
        }

        // Viewers can read it.
        var detail = await RunAsync(viewer, mapId, run.Id);
        Assert.Equal(4, detail.Pages.Count);
        var home = detail.Pages.Single(p => p.Depth == 0);
        Assert.DoesNotContain(home.Links, l => l.Url.Contains("elsewhere", StringComparison.Ordinal)); // other sites' links aren't kept

        var broken = Assert.Single(detail.Findings, f => f.Kind == "broken");
        Assert.Equal(Site + "/gone", broken.Url);
        Assert.Equal([Site + "/"], broken.Pages);
        Assert.Equal("error", detail.Findings[0].Severity);
        Assert.Single(detail.Findings, f => f.Kind == "keyboard" && f.Title.Contains("Add to basket", StringComparison.Ordinal));
        // In sitemap.xml without a link: /secret-sale. /products/ is linked (trailing slash aside); other sites are dropped.
        Assert.Equal(Site + "/secret-sale", Assert.Single(detail.Findings, f => f.Kind == "sitemap").Url);

        var map = await (await viewer.GetAsync(new Uri($"/api/docs/{mapId}/sitemap", UriKind.Relative))).ReadAsync<SiteMapDto>();
        Assert.False(map.CanRun);
        Assert.Equal(Site + "/", map.StartUrl);
        Assert.Single(map.Runs);

        // The doc's text says what the latest run found.
        using var scope = factory.Services.CreateScope();
        var content = await scope.ServiceProvider.GetRequiredService<PinmeldDbContext>().Docs.Where(d => d.Id == mapId).Select(d => d.Content).SingleAsync();
        Assert.Contains("4 pages, 4 routes", content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Links_keep_the_addresses_with_a_query_their_page_was_reached_at_and_nothing_else()
    {
        var (_, ana, _, _, mapId) = await MapAsync();
        var run = await StartAsync(ana, mapId);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages", new
        {
            pages = new object[]
            {
                new
                {
                    url = Site + "/", route = "/", status = 200, title = "Home", depth = 0,
                    links = new object[]
                    {
                        new
                        {
                            url = Site + "/watch", route = "/watch", text = "Video",
                            opens = new[]
                            {
                                Site + "/watch?v=1", Site + "/watch?v=1", Site + "/watch?v=2",
                                Site + "/other?v=3", "https://elsewhere.example.org/watch?v=4", Site + "/watch", "javascript:alert(1)",
                                Site + "/watch?v=5", Site + "/watch?v=6", Site + "/watch?v=7", Site + "/watch?v=8",
                            },
                        },
                        new { url = Site + "/about", route = "/about", text = "About", opens = new[] { Site + "/about" } },
                    },
                },
            },
        }).ExpectAsync(HttpStatusCode.OK);

        var home = Assert.Single((await RunAsync(ana, mapId, run.Id)).Pages);
        Assert.Equal(
            [Site + "/watch?v=1", Site + "/watch?v=2", Site + "/watch?v=5", Site + "/watch?v=6", Site + "/watch?v=7"],
            home.Links.Single(l => l.Url == Site + "/watch").Opens);
        Assert.Null(home.Links.Single(l => l.Url == Site + "/about").Opens);
    }

    public sealed record RouteRunDto(Guid Id, List<string> Groups);

    public sealed record RouteMapDto(List<RouteRunDto> Runs, List<SiteMapRouteRule> RouteRules);

    [Fact]
    public async Task Slugs_learned_during_a_run_and_peoples_rules_regroup_its_routes()
    {
        var (_, ana, viewer, _, mapId) = await MapAsync();
        var run = await StartAsync(ana, mapId);
        var pages = $"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages";

        // The first pages are sent before the crawl learned /c is followed by slugs; the later ones after.
        await ana.PostJsonAsync(pages, new { pages = new[] { Page("/", 0, "/c/ThinkSchool", "/c/Veritasium"), Page("/c/ThinkSchool", 1, "/c/ThinkSchool/videos") } })
            .ExpectAsync(HttpStatusCode.OK);
        await ana.PostJsonAsync(pages, new
        {
            pages = new[] { new { url = Site + "/c/Veritasium", route = "/c/:slug", status = 200, title = "V", depth = 1 } },
            groups = new[] { "/c", "/", "not a route" },
        }).ExpectAsync(HttpStatusCode.OK);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/finish", new { status = "done" }).ExpectAsync(HttpStatusCode.OK);

        var detail = await RunAsync(viewer, mapId, run.Id);
        Assert.Equal(["/", "/c/:slug", "/c/:slug"], detail.Pages.Select(p => p.Route));
        Assert.Equal(["/c/:slug", "/c/:slug"], detail.Pages[0].Links.Select(l => l.Route));
        Assert.Equal("/c/:slug/videos", detail.Pages.Single(p => p.Url.EndsWith("ThinkSchool", StringComparison.Ordinal)).Links[0].Route);
        var map = await (await viewer.GetAsync(new Uri($"/api/docs/{mapId}/sitemap", UriKind.Relative))).ReadAsync<RouteMapDto>();
        Assert.Equal(["/c"], map.Runs[0].Groups); // the root and nonsense aren't kept
        Assert.Empty(map.RouteRules);

        // Someone says /c's pages are each their own: the run's routes follow, without running it again.
        var rules = $"/api/docs/{mapId}/sitemap/route-rules";
        await viewer.PutJsonAsync(rules, new { rules = new[] { new { parent = "/c", group = false } } }).ExpectAsync(HttpStatusCode.Forbidden);
        await ana.PutJsonAsync(rules, new { rules = new[] { new { parent = "c", group = true } } }).ExpectAsync(HttpStatusCode.BadRequest);
        await ana.PutJsonAsync(rules, new { rules = new[] { new { parent = "/c", group = false } } }).ExpectAsync(HttpStatusCode.OK);
        detail = await RunAsync(viewer, mapId, run.Id);
        Assert.Equal(["/", "/c/ThinkSchool", "/c/Veritasium"], detail.Pages.Select(p => p.Route));

        map = await (await viewer.GetAsync(new Uri($"/api/docs/{mapId}/sitemap", UriKind.Relative))).ReadAsync<RouteMapDto>();
        Assert.Equal([new SiteMapRouteRule("/c", false)], map.RouteRules);
    }

    [Fact]
    public void Routes_apply_groups_left_to_right_and_rules_override_them()
    {
        var learned = new SiteMapRoutes(["/c"], []);
        Assert.Equal("/c/:slug/videos", learned.Apply(Site + "/c/ThinkSchool/videos", "/c/ThinkSchool/videos"));
        Assert.Equal("/c", learned.Apply(Site + "/c", "/c"));
        Assert.Equal("/c/:slug#/tab", learned.Apply(Site + "/c/A#/tab", "/c/A#/tab"));

        // Each its own: back to the address's text, even where the extension saw an id.
        var kept = new SiteMapRoutes(["/c"], [new SiteMapRouteRule("/c", false), new SiteMapRouteRule("/blog", false)]);
        Assert.Equal("/c/ThinkSchool/videos", kept.Apply(Site + "/c/ThinkSchool/videos", "/c/:slug/videos"));
        Assert.Equal("/blog/2026-12", kept.Apply(Site + "/blog/2026-12", "/blog/:id"));

        // People can group at the root, which the crawl never learns.
        var root = new SiteMapRoutes([], [new SiteMapRouteRule("/", true)]);
        Assert.Equal("/:slug/videos", root.Apply(Site + "/ThinkSchool/videos", "/ThinkSchool/videos"));
        Assert.Equal("/", root.Apply(Site + "/", "/"));
    }

    [Fact]
    public async Task Only_the_person_running_it_can_add_pages_and_only_on_its_site()
    {
        var (_, ana, viewer, ben, mapId) = await MapAsync();
        await viewer.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs", new { startUrl = Site }).ExpectAsync(HttpStatusCode.Forbidden);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs", new { startUrl = "javascript:alert(1)" }).ExpectAsync(HttpStatusCode.BadRequest);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs", new { startUrl = Site, maxPages = Pinmeld.Domain.Docs.SiteMapRun.MaxPagesLimit + 1 }).ExpectAsync(HttpStatusCode.BadRequest);

        var run = await StartAsync(ana, mapId, maxPages: 2);
        await ben.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages", new { pages = new[] { Page("/", 0) } }).ExpectAsync(HttpStatusCode.NotFound);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages", new
        {
            pages = new[] { new { url = "https://evil.example.net/", route = "/", depth = 0 } },
        }).ExpectAsync(HttpStatusCode.BadRequest);

        // The same page sent twice is one page; the cap counts pages.
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages", new { pages = new[] { Page("/", 0), Page("/a", 1) } }).ExpectAsync(HttpStatusCode.OK);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages", new { pages = new[] { Page("/", 0) } }).ExpectAsync(HttpStatusCode.OK);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages", new { pages = new[] { Page("/b", 1) } }).ExpectAsync(HttpStatusCode.Conflict);

        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/finish", new { status = "done", capped = true }).ExpectAsync(HttpStatusCode.OK);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages", new { pages = new[] { Page("/", 0) } }).ExpectAsync(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_new_run_stops_one_left_running_and_old_runs_are_dropped()
    {
        var (_, ana, _, _, mapId) = await MapAsync();
        var first = await StartAsync(ana, mapId);
        for (var i = 0; i < 11; i++)
        {
            await StartAsync(ana, mapId);
        }

        var map = await (await ana.GetAsync(new Uri($"/api/docs/{mapId}/sitemap", UriKind.Relative))).ReadAsync<SiteMapDto>();
        Assert.Equal(10, map.Runs.Count);
        Assert.DoesNotContain(map.Runs, r => r.Id == first.Id);
        Assert.Single(map.Runs, r => r.Status == "running");
        Assert.Equal("A newer run started.", map.Runs[1].Note);
    }

    [Fact]
    public async Task Maps_are_found_by_their_site_for_people_who_can_see_them()
    {
        var (_, ana, viewer, _, mapId) = await MapAsync();
        await StartAsync(ana, mapId, Site + "/start");
        var stranger = await factory.SignInAsAdminAsync();
        var (other, _) = await Scenario.AddMemberAsync(factory, stranger, (await Scenario.CreateOrganizationAsync(stranger)).Id, "Commenter");

        var found = await (await viewer.GetAsync(new Uri($"/api/sitemaps?origin={Uri.EscapeDataString(Site + "/whatever")}", UriKind.Relative))).ReadAsync<List<SiteMapSummaryDto>>();
        Assert.Contains(found, m => m.DocId == mapId && m.LastRunAt is not null);
        var none = await (await other.GetAsync(new Uri($"/api/sitemaps?origin={Uri.EscapeDataString(Site)}", UriKind.Relative))).ReadAsync<List<SiteMapSummaryDto>>();
        Assert.DoesNotContain(none, m => m.DocId == mapId);
        var otherSite = await (await viewer.GetAsync(new Uri("/api/sitemaps?origin=https%3A%2F%2Fshop.example.com.evil.net", UriKind.Relative))).ReadAsync<List<SiteMapSummaryDto>>();
        Assert.DoesNotContain(otherSite, m => m.DocId == mapId);
    }

    [Fact]
    public async Task A_products_features_whose_pages_no_link_reaches_are_reported()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var product = await Scenario.CreateProjectAsync(admin, org.Id);
        await admin.PostJsonAsync($"/api/projects/{product.Id}/features", new { name = "Checkout", urlPatterns = new[] { "shop.example.com/checkout*" } }).ExpectAsync(HttpStatusCode.Created);
        await admin.PostJsonAsync($"/api/projects/{product.Id}/features", new { name = "Catalogue", urlPatterns = new[] { "shop.example.com/products*" } }).ExpectAsync(HttpStatusCode.Created);
        await admin.PostJsonAsync($"/api/projects/{product.Id}/features", new { name = "Blog", urlPatterns = new[] { "blog.example.com/*" } }).ExpectAsync(HttpStatusCode.Created);
        using var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = "Shop", kind = "sitemap", projectId = product.Id });
        var mapId = (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;

        var run = await StartAsync(admin, mapId);
        await admin.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages", new { pages = new[] { Page("/", 0, "/products") } }).ExpectAsync(HttpStatusCode.OK);
        var detail = await RunAsync(admin, mapId, run.Id);
        var feature = Assert.Single(detail.Findings, f => f.Kind == "feature");
        Assert.Contains("Checkout", feature.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void Findings_group_keyboard_problems_and_skip_deep_pages_that_are_broken()
    {
        static CrawledPage P(string path, int depth, int? status = 200, params SiteMapClickable[] clickables) =>
            new(Site + path, path, null, status, depth, null, [], clickables);
        var menu = new SiteMapClickable("Menu", "div.menu");
        var findings = SiteMapFindings.Compute(Site + "/",
            [P("/", 0, 200, menu), P("/a", 1, 200, menu), P("/a/b/c/d/e", 5), P("/x/y/z/w/v", 5, 500)], [], [], capped: false);

        var keyboard = Assert.Single(findings, f => f.Kind == "keyboard");
        Assert.Equal(2, keyboard.Pages.Count);
        Assert.Equal(Site + "/a/b/c/d/e", Assert.Single(findings, f => f.Kind == "deep").Url);
        Assert.Equal("broken", findings[0].Kind);
    }

    [Theory]
    [InlineData("shop.example.com/checkout*", true)]
    [InlineData("https://shop.example.com/*", true)]
    [InlineData("shop.example.com*", true)]
    [InlineData("shop.example.com.evil.net/*", false)]
    [InlineData("*/checkout", false)]
    public void Feature_patterns_are_about_the_site_when_they_start_with_its_host(string pattern, bool expected) =>
        Assert.Equal(expected, SiteMapFindings.IsOnSite(pattern, new Uri(Site + "/")));

    [Fact]
    public void Matching_features_uses_the_feature_patterns() =>
        Assert.True(FeaturePatterns.Matches("shop.example.com/products*", Site + "/products/42"));
}

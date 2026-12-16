using System.Net;
using System.Text.Json;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record SiteMapDetailPageDto(
    string Url, string Route, int Depth, SiteMapTiming? Timing, SiteMapSkeleton? Skeleton, List<AxeViolation>? Axe, string? AxeError);

public sealed record SiteMapDetailFindingDto(string Kind, string Severity, string Title, string? Detail, string? Url, List<string> Pages, string? Link, string? Rule);

public sealed record SiteMapDetailRunDto(List<SiteMapDetailPageDto> Pages, List<SiteMapDetailFindingDto> Findings);

public sealed record SiteMapAuditDto(Guid Id, string Url, string Strategy, PageSpeedScores Scores, PageSpeedLab Lab, PageSpeedField? Field, DateTime CreatedAt);

/// <summary>
/// Site maps, phase 2 and 3: each page's skeleton, load timing and axe-core results; the accessibility and structure
/// findings worked out from them; and PageSpeed Insights audits of the map's pages.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class SiteMapDetailTests(PinmeldApiFactory factory)
{
    private const string Site = "https://shop.example.com";

    private async Task<(HttpClient Ana, HttpClient Viewer, Guid MapId)> MapAsync()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = (await Scenario.CreateOrganizationAsync(admin)).Id;
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org, "Commenter");
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org, "Viewer");
        using var created = await ana.PostJsonAsync($"/api/orgs/{org}/docs", new { title = $"Shop map {Guid.NewGuid():N}", kind = "sitemap" });
        return (ana, viewer, (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id);
    }

    private static object Skeleton(params object[] blocks) => new { w = 1280, h = 2000, blocks, issues = new[] { "no-h1", "made-up" } };

    private static object Axe(string id, string impact, int count) => new
    {
        id, impact, help = $"Rule {id}", url = $"https://dequeuniversity.com/rules/axe/4.10/{id}", count,
        nodes = Enumerable.Range(0, 8).Select(i => new { s = $"#{id}-{count}-n{i}", html = "<img src=x>", r = new[] { 10, 20 * i, 100, 20 } }).ToArray(),
    };

    private static object Page(string path, string route, int depth, object? skeleton, object[]? axe, int load = 900) => new
    {
        url = Site + path, route, status = 200, title = path, depth,
        skeleton, axe, timing = new { ttfb = 80, dcl = 400, load, bytes = 120_000L, requests = 14 },
    };

    private static async Task<(Guid RunId, SiteMapDetailRunDto Detail)> CrawledAsync(HttpClient ana, HttpClient reader, Guid mapId)
    {
        using var started = await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs", new { startUrl = Site + "/" });
        var runId = (await started.ReadAsync<SiteMapRunDto>(HttpStatusCode.Created)).Id;
        var field = new { k = "field", r = new[] { 10, 300, 200, 30 }, t = "Email (email)", i = new[] { "placeholder-label" }, s = "#email" };
        var unlabelled = new { k = "field", r = new[] { 10, 340, 200, 30 }, t = "(text)", i = new[] { "no-label" }, s = "#q" };
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{runId}/pages", new
        {
            pages = new object[]
            {
                Page("/", "/", 0, Skeleton(field, new { k = "heading", r = new[] { 10, 10, 300, 40 }, t = "Shop", l = 9 }, new { k = "blink", r = new[] { 0, 0, 1, 1 } }),
                    [Axe("image-alt", "critical", 3), Axe("region", "moderate", 1)]),
                // Two pages of one route: the shallower is shown in full.
                Page("/products/1", "/products/:id", 1, Skeleton(field), [Axe("image-alt", "critical", 2)]),
                Page("/products/2", "/products/:id", 2, Skeleton(field), [Axe("image-alt", "critical", 4)], load: 7200),
                // axe-core couldn't check this one, so its skeleton's own problems are reported.
                new
                {
                    url = Site + "/search", route = "/search", status = 200, title = "Search", depth = 1,
                    skeleton = Skeleton(unlabelled, field), axeError = "Blocked by the page's Content Security Policy",
                },
            },
        }).ExpectAsync(HttpStatusCode.OK);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{runId}/finish", new { status = "done" }).ExpectAsync(HttpStatusCode.OK);
        using var response = await reader.GetAsync(new Uri($"/api/docs/{mapId}/sitemap/runs/{runId}", UriKind.Relative));
        return (runId, await response.ReadAsync<SiteMapDetailRunDto>());
    }

    [Fact]
    public async Task Pages_keep_their_skeleton_timing_and_axe_results_within_bounds()
    {
        var (ana, viewer, mapId) = await MapAsync();
        var (runId, detail) = await CrawledAsync(ana, viewer, mapId);

        var home = detail.Pages.Single(p => p.Url == Site + "/");
        Assert.NotNull(home.Skeleton);
        // Unknown kinds and problems are dropped; a heading level outside 1-6 is forgotten.
        Assert.Equal(["field", "heading"], home.Skeleton.Blocks.Select(b => b.K));
        Assert.Null(home.Skeleton.Blocks[1].L);
        Assert.Equal(["no-h1"], home.Skeleton.Issues);
        Assert.Equal(900, home.Timing?.Load);
        var imageAlt = Assert.Single(home.Axe!, v => v.Id == "image-alt");
        Assert.Equal(SiteMapDetails.MaxNodes, imageAlt.Nodes.Count);

        // The deeper page of a route comes without its skeleton and elements, until it's asked for.
        var deeper = detail.Pages.Single(p => p.Url == Site + "/products/2");
        Assert.Null(deeper.Skeleton);
        Assert.Empty(Assert.Single(deeper.Axe!).Nodes);
        using var full = await viewer.GetAsync(new Uri($"/api/docs/{mapId}/sitemap/runs/{runId}/page?url={Uri.EscapeDataString(Site + "/products/2")}", UriKind.Relative));
        var page = await full.ReadAsync<SiteMapDetailPageDto>();
        Assert.NotNull(page.Skeleton);
        Assert.Equal(SiteMapDetails.MaxNodes, Assert.Single(page.Axe!).Nodes.Count);
        Assert.Equal("Blocked by the page's Content Security Policy", detail.Pages.Single(p => p.Route == "/search").AxeError);

        using var missing = await viewer.GetAsync(new Uri($"/api/docs/{mapId}/sitemap/runs/{runId}/page?url={Uri.EscapeDataString(Site + "/nope")}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Pages_keep_everything_on_them_a_person_can_use_within_bounds()
    {
        var (ana, viewer, mapId) = await MapAsync();
        using var started = await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs", new { startUrl = Site + "/" });
        var runId = (await started.ReadAsync<SiteMapRunDto>(HttpStatusCode.Created)).Id;
        object[] controls =
        [
            new { k = "button", n = "Add to basket", t = "button", s = "#add", r = new[] { 10, 9000, 120, 40 }, st = new[] { "disabled", "sparkly" } },
            new { k = "tab", n = "", t = "div", s = "main > div > div:nth-of-type(2)", i = new[] { "no-name", "made-up" }, st = new[] { "hidden", "selected" } },
            new { k = "checkbox", n = "Gift wrap", t = "checkbox", s = "my-widget >>> input", r = new[] { 0, 0, 0, 0 }, st = new[] { "checked" } },
            new { k = "blink", n = "Old", t = "blink", s = "blink" },
            new { k = "link", n = "No selector", t = "a", s = "" },
        ];
        var many = Enumerable.Range(0, SiteMapDetails.MaxControls + 5).Select(i => (object)new { k = "link", n = $"Link {i}", t = "a", s = $"#l{i}" }).ToArray();
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{runId}/pages", new
        {
            pages = new object[]
            {
                Page("/", "/", 0, new { w = 1280, h = 2000, blocks = Array.Empty<object>(), issues = Array.Empty<string>(), controls }, null),
                Page("/links", "/links", 1, new { w = 1280, h = 2000, blocks = Array.Empty<object>(), issues = Array.Empty<string>(), controls = many }, null),
                Page("/old", "/old", 1, Skeleton(), null),
            },
        }).ExpectAsync(HttpStatusCode.OK);

        SiteMapSkeleton? SkeletonOf(SiteMapDetailRunDto run, string path) => run.Pages.Single(p => p.Url == Site + path).Skeleton;
        using var response = await viewer.GetAsync(new Uri($"/api/docs/{mapId}/sitemap/runs/{runId}", UriKind.Relative));
        var detail = await response.ReadAsync<SiteMapDetailRunDto>();

        // Unknown roles, states and problems are dropped, and so are controls without a selector; empty boxes are forgotten.
        var home = SkeletonOf(detail, "/")!;
        Assert.Equal(["button", "tab", "checkbox"], home.Controls!.Select(c => c.K));
        Assert.Equal(["disabled"], home.Controls![0].St);
        Assert.Equal([10, 9000, 120, 40], home.Controls![0].R);
        Assert.Equal(["no-name"], home.Controls![1].I);
        Assert.Null(home.Controls![2].R);
        Assert.Equal("my-widget >>> input", home.Controls![2].S);
        Assert.False(home.ControlsCapped);

        // A page with more than the most kept says so; pages crawled before the list have none.
        var links = SkeletonOf(detail, "/links")!;
        Assert.Equal(SiteMapDetails.MaxControls, links.Controls!.Count);
        Assert.True(links.ControlsCapped);
        Assert.Null(SkeletonOf(detail, "/old")!.Controls);

        // A checklist kept on a control is kept as the kind of element it is.
        using var added = await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/checks",
            new { route = "/", selector = "my-widget >>> input", kind = "checkbox", label = "Gift wrap", texts = new[] { "Space ticks it" } });
        Assert.Equal(HttpStatusCode.Created, added.StatusCode);
        Assert.Contains("\"kind\":\"field\"", await added.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Accessibility_and_structure_problems_are_reported_once_per_rule_across_pages()
    {
        var (ana, viewer, mapId) = await MapAsync();
        var (_, detail) = await CrawledAsync(ana, viewer, mapId);

        var images = Assert.Single(detail.Findings, f => f.Rule == "image-alt");
        Assert.Equal("accessibility", images.Kind);
        Assert.Equal("error", images.Severity);
        Assert.Equal(3, images.Pages.Count);
        Assert.Contains("9 elements on 3 pages", images.Detail, StringComparison.Ordinal);
        Assert.StartsWith("https://dequeuniversity.com/", images.Link, StringComparison.Ordinal);
        Assert.Equal("warning", Assert.Single(detail.Findings, f => f.Rule == "region").Severity);

        // axe-core covers a missing label and h1 where it ran; the skeleton reports them where it couldn't.
        var noLabel = Assert.Single(detail.Findings, f => f.Rule == "no-label");
        Assert.Equal([Site + "/search"], noLabel.Pages);
        Assert.Equal([Site + "/search"], Assert.Single(detail.Findings, f => f.Rule == "no-h1").Pages);
        // axe-core doesn't flag placeholder-only labels, so they're reported on every page.
        Assert.Equal(4, Assert.Single(detail.Findings, f => f.Rule == "placeholder-label").Pages.Count);

        Assert.Equal(Site + "/products/2", Assert.Single(detail.Findings, f => f.Kind == "slow").Url);
        Assert.Equal("error", detail.Findings[0].Severity);
    }

    [Fact]
    public async Task Commenters_audit_the_maps_own_pages_with_PageSpeed_Insights()
    {
        var (ana, viewer, mapId) = await MapAsync();
        await CrawledAsync(ana, viewer, mapId);
        var audits = $"/api/docs/{mapId}/sitemap/audits";

        await viewer.PostJsonAsync(audits, new { url = Site + "/" }).ExpectAsync(HttpStatusCode.Forbidden);
        // Only pages of the map: it isn't a way to have Google fetch any address.
        await ana.PostJsonAsync(audits, new { url = "https://elsewhere.example.org/" }).ExpectAsync(HttpStatusCode.BadRequest);
        await ana.PostJsonAsync(audits, new { url = Site + "/", strategy = "watch" }).ExpectAsync(HttpStatusCode.BadRequest);

        using (var created = await ana.PostJsonAsync(audits, new { url = Site + "/", strategy = "desktop" }))
        {
            var audit = await created.ReadAsync<SiteMapAuditDto>(HttpStatusCode.Created);
            Assert.Equal("desktop", audit.Strategy);
            Assert.Equal(91, audit.Scores.Performance);
            Assert.Equal(1800, audit.Lab.LcpMs);
        }

        Assert.Contains((Site + "/", "desktop"), factory.PageSpeed.Calls);

        for (var i = 0; i < Pinmeld.Domain.Docs.SiteMapAudit.Keep + 1; i++)
        {
            await ana.PostJsonAsync(audits, new { url = Site + "/products/1" }).ExpectAsync(HttpStatusCode.Created);
        }

        using var listed = await viewer.GetAsync(new Uri(audits, UriKind.Relative));
        var list = await listed.ReadAsync<List<SiteMapAuditDto>>();
        Assert.Equal(Pinmeld.Domain.Docs.SiteMapAudit.Keep, list.Count(a => a.Url == Site + "/products/1"));
        Assert.Equal("mobile", list.First(a => a.Url == Site + "/products/1").Strategy);

        factory.PageSpeed.Failure = "Lighthouse returned error: FAILED_DOCUMENT_REQUEST";
        try
        {
            using var failed = await ana.PostJsonAsync(audits, new { url = Site + "/" });
            Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
            Assert.Contains("FAILED_DOCUMENT_REQUEST", await failed.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        finally
        {
            factory.PageSpeed.Failure = null;
        }
    }

    [Fact]
    public void PageSpeed_answers_are_read_into_scores_and_metrics()
    {
        using var json = JsonDocument.Parse("""
            {
              "lighthouseResult": {
                "categories": { "performance": { "score": 0.734 }, "accessibility": { "score": 1 }, "seo": { "score": null } },
                "audits": {
                  "largest-contentful-paint": { "numericValue": 2512.345678 },
                  "cumulative-layout-shift": { "numericValue": 0.0412 },
                  "total-blocking-time": { "numericValue": 310 }
                }
              },
              "loadingExperience": {
                "overall_category": "AVERAGE",
                "metrics": {
                  "LARGEST_CONTENTFUL_PAINT_MS": { "percentile": 2600 },
                  "CUMULATIVE_LAYOUT_SHIFT_SCORE": { "percentile": 12 },
                  "INTERACTION_TO_NEXT_PAINT": { "percentile": 180 }
                }
              }
            }
            """);
        var result = PageSpeedClient.Parse(json.RootElement);
        Assert.Equal(new PageSpeedScores(73, 100, null, null), result.Scores);
        Assert.Equal(2512.3457, result.Lab.LcpMs);
        Assert.Equal(0.0412, result.Lab.Cls);
        Assert.Null(result.Lab.FcpMs);
        Assert.Equal(new PageSpeedField(2600, 0.12, 180, "AVERAGE"), result.Field);
    }
}

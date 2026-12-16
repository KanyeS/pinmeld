using System.Net;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record DismissMapDto(List<string>? DismissSelectors);

public sealed record DismissJobDto(Guid RunId, Guid DocId, List<string>? Dismiss);

/// <summary>
/// Pop-ups on every page: the map names the buttons that close them, both crawls click them, and accessibility problems
/// that repeat on most pages are reported once as site-wide.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class SiteMapPopupTests(PinmeldApiFactory factory)
{
    private const string Site = "https://popups.example.com";

    private async Task<(HttpClient Ana, HttpClient Viewer, Guid MapId)> MapAsync()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = (await Scenario.CreateOrganizationAsync(admin)).Id;
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org, "Commenter");
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org, "Viewer");
        using var created = await ana.PostJsonAsync($"/api/orgs/{org}/docs", new { title = $"Popups {Guid.NewGuid():N}", kind = "sitemap" });
        return (ana, viewer, (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id);
    }

    [Fact]
    public async Task Commenters_set_the_buttons_to_click_and_the_servers_crawler_is_given_them()
    {
        var (ana, viewer, mapId) = await MapAsync();
        using var _a = ana;
        using var _v = viewer;

        await viewer.PutJsonAsync($"/api/docs/{mapId}/sitemap/dismiss", new { selectors = new[] { "#x" } }).ExpectAsync(HttpStatusCode.Forbidden);
        await ana.PutJsonAsync($"/api/docs/{mapId}/sitemap/dismiss", new { selectors = Enumerable.Range(0, 11).Select(i => $"#b{i}").ToArray() })
            .ExpectAsync(HttpStatusCode.BadRequest);
        await ana.PutJsonAsync($"/api/docs/{mapId}/sitemap/dismiss", new { selectors = new[] { " #accept ", "", "#accept", ".newsletter .close" } })
            .ExpectAsync(HttpStatusCode.OK);

        using (var read = await viewer.GetAsync(new Uri($"/api/docs/{mapId}/sitemap", UriKind.Relative)))
        {
            Assert.Equal(["#accept", ".newsletter .close"], (await read.ReadAsync<DismissMapDto>()).DismissSelectors);
        }

        await ana.PutJsonAsync($"/api/docs/{mapId}/sitemap/server", new
        {
            schedule = new { kind = "none", day = 0, minute = 0, timeZone = "UTC", maxPages = 10 },
            login = new { kind = "none" },
            startUrl = Site + "/",
        }).ExpectAsync(HttpStatusCode.OK);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/server-runs", new { maxPages = 10 }).ExpectAsync(HttpStatusCode.Created);

        using var crawler = factory.CreateClient();
        crawler.DefaultRequestHeaders.Add(SiteMapServerEndpoints.CrawlerKeyHeader, PinmeldApiFactory.CrawlerKey);
        crawler.DefaultRequestHeaders.Add("X-Pinmeld-Csrf", "1");
        DismissJobDto? job = null;
        for (var i = 0; i < 50 && job?.DocId != mapId; i++)
        {
            using var claimed = await crawler.PostJsonAsync("/api/crawler/claim", new { });
            job = await claimed.ReadAsync<DismissJobDto>();
        }

        Assert.Equal(["#accept", ".newsletter .close"], job!.Dismiss);
        await crawler.PostJsonAsync($"/api/crawler/runs/{job.RunId}/finish", new { status = "done" }).ExpectAsync(HttpStatusCode.NoContent);
    }

    [Fact]
    public void Problems_with_the_same_elements_on_most_pages_are_reported_once_as_site_wide()
    {
        static AxeViolation Contrast(params string[] selectors) =>
            new("color-contrast", "serious", "Elements must have enough colour contrast", "https://dequeuniversity.com/rules/axe/color-contrast", selectors.Length,
                [.. selectors.Select(s => new AxeNode(s, "<button>", null))]);
        static CrawledPage P(string path, AxeViolation axe) => new(Site + path, path, null, 200, 1, null, [], []) { Axe = [axe] };

        var findings = SiteMapFindings.Compute(Site + "/",
        [
            P("/", Contrast("#consent .accept")),
            P("/a", Contrast("#consent .accept")),
            P("/b", Contrast("#consent .accept", "main .price")),
            P("/c", Contrast("#consent .accept")),
            P("/d", Contrast("main .sale")),
        ], [], [], capped: false);

        var accessibility = findings.Where(f => f.Kind == "accessibility").ToList();
        Assert.Equal(2, accessibility.Count);
        var wide = Assert.Single(accessibility, f => f.SiteWide);
        Assert.Equal(4, wide.Pages.Count);
        Assert.Contains("on 4 of 5 pages", wide.Detail, StringComparison.Ordinal);
        var local = Assert.Single(accessibility, f => !f.SiteWide);
        Assert.Equal([Site + "/b", Site + "/d"], local.Pages);
        Assert.StartsWith("Serious: 2 elements", local.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_few_pages_are_too_few_to_call_anything_site_wide()
    {
        static CrawledPage P(string path) => new(Site + path, path, null, 200, 1, null, [], [])
        {
            Axe = [new("region", "moderate", "Content should be in landmarks", "", 1, [new AxeNode("#banner", "<div>", null)])],
        };

        var findings = SiteMapFindings.Compute(Site + "/", [P("/"), P("/a")], [], [], capped: false);
        Assert.DoesNotContain(findings, f => f.SiteWide);
    }
}

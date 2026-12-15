using System.Net;
using System.Net.Http.Headers;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Tests.Features;

public sealed record ShotRunDto(Guid Id, string Status, bool Screenshots);

public sealed record ShotSizeDto(int Width, int Height);

public sealed record ShotPageDto(string Url, ShotSizeDto? Screenshot);

public sealed record ShotRunDetailDto(ShotRunDto Run, List<ShotPageDto> Pages);

public sealed record ShotMapDto(bool TakeScreenshots);

public sealed record ShotJobDto(Guid RunId, Guid DocId, bool Screenshots);

/// <summary>Full-page screenshots of a site map's pages: a switch on the map, sent by either crawl, only the latest run's kept.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class SiteMapScreenshotTests(PinmeldApiFactory factory)
{
    private const string Site = "https://pics.example.com";
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52, 1, 2, 3, 4];

    private async Task<(HttpClient Ana, HttpClient Viewer, Guid MapId)> MapAsync()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = (await Scenario.CreateOrganizationAsync(admin)).Id;
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org, "Commenter");
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org, "Viewer");
        using var created = await ana.PostJsonAsync($"/api/orgs/{org}/docs", new { title = $"Pics {Guid.NewGuid():N}", kind = "sitemap" });
        return (ana, viewer, (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id);
    }

    private static Task<HttpResponseMessage> SwitchAsync(HttpClient client, Guid mapId, bool on) =>
        client.PutJsonAsync($"/api/docs/{mapId}/sitemap/screenshots", new { takeScreenshots = on });

    private static async Task<ShotRunDto> StartAsync(HttpClient client, Guid mapId)
    {
        using var response = await client.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs", new { startUrl = Site + "/" });
        return await response.ReadAsync<ShotRunDto>(HttpStatusCode.Created);
    }

    private static object Page(string path) => new { url = Site + path, route = path, status = 200, title = path, depth = 0, links = Array.Empty<object>() };

    private static async Task<HttpResponseMessage> ShotAsync(HttpClient client, string path, byte[] bytes, string type = "image/png")
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return await client.PutAsync(new Uri(path, UriKind.Relative), content);
    }

    private static string ShotUrl(Guid mapId, Guid runId, string page) =>
        $"/api/docs/{mapId}/sitemap/runs/{runId}/screenshot?url={Uri.EscapeDataString(Site + page)}";

    [Fact]
    public async Task Screenshots_are_off_until_turned_on_and_only_the_latest_runs_are_kept()
    {
        var (ana, viewer, mapId) = await MapAsync();
        using var _a = ana;
        using var _v = viewer;

        // Off for a new map: its runs don't take them.
        var off = await StartAsync(ana, mapId);
        Assert.False(off.Screenshots);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{off.Id}/pages", new { pages = new[] { Page("/") } }).ExpectAsync(HttpStatusCode.OK);
        using (var refused = await ShotAsync(ana, ShotUrl(mapId, off.Id, "/") + "&width=1280&height=900", Png))
        {
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        }

        // Only someone who can run the map turns them on.
        using (var byViewer = await SwitchAsync(viewer, mapId, true))
        {
            Assert.Equal(HttpStatusCode.Forbidden, byViewer.StatusCode);
        }

        await SwitchAsync(ana, mapId, true).ExpectAsync(HttpStatusCode.OK);
        using (var map = await viewer.GetAsync(new Uri($"/api/docs/{mapId}/sitemap", UriKind.Relative)))
        {
            Assert.True((await map.ReadAsync<ShotMapDto>()).TakeScreenshots);
        }

        var first = await StartAsync(ana, mapId);
        Assert.True(first.Screenshots);
        var url = ShotUrl(mapId, first.Id, "/");

        // A page's screenshot comes after the page, and must be an image.
        using (var early = await ShotAsync(ana, url, Png))
        {
            Assert.Equal(HttpStatusCode.NotFound, early.StatusCode);
        }

        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{first.Id}/pages", new { pages = new[] { Page("/") } }).ExpectAsync(HttpStatusCode.OK);
        using (var fake = await ShotAsync(ana, url, "not a png"u8.ToArray()))
        {
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, fake.StatusCode);
        }

        await ShotAsync(ana, url + "&width=1280&height=4000", Png).ExpectAsync(HttpStatusCode.NoContent);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{first.Id}/finish", new { status = "done" }).ExpectAsync(HttpStatusCode.OK);

        // Anyone who can see the map sees it, and the page says it has one.
        using (var seen = await viewer.GetAsync(new Uri(url, UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, seen.StatusCode);
            Assert.Equal(Png, await seen.Content.ReadAsByteArrayAsync());
        }

        using (var detail = await viewer.GetAsync(new Uri($"/api/docs/{mapId}/sitemap/runs/{first.Id}", UriKind.Relative)))
        {
            var page = Assert.Single((await detail.ReadAsync<ShotRunDetailDto>()).Pages);
            Assert.Equal(new ShotSizeDto(1280, 4000), page.Screenshot);
        }

        // The next finished run's replace them.
        var second = await StartAsync(ana, mapId);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{second.Id}/pages", new { pages = new[] { Page("/") } }).ExpectAsync(HttpStatusCode.OK);
        await ShotAsync(ana, ShotUrl(mapId, second.Id, "/"), Png).ExpectAsync(HttpStatusCode.NoContent);

        // Still there while the new run is going.
        using (var meanwhile = await viewer.GetAsync(new Uri(url, UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, meanwhile.StatusCode);
        }

        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{second.Id}/finish", new { status = "done" }).ExpectAsync(HttpStatusCode.OK);
        await viewer.GetAsync(new Uri(url, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        using (var latest = await viewer.GetAsync(new Uri(ShotUrl(mapId, second.Id, "/"), UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, latest.StatusCode);
        }

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        Assert.Equal(1, await db.StoredObjects.CountAsync(o => o.DocId == mapId && o.Kind == "sitemap.screenshot"));
        Assert.Null(await db.SiteMapPages.Where(p => p.RunId == first.Id).Select(p => p.ScreenshotKey).SingleAsync());
    }

    [Fact]
    public async Task The_servers_crawler_is_told_to_take_them_and_sends_them()
    {
        var (ana, _, mapId) = await MapAsync();
        using var _a = ana;
        await ana.PutJsonAsync($"/api/docs/{mapId}/sitemap/server", new
        {
            schedule = new { kind = "none", day = 0, minute = 0, timeZone = "UTC", maxPages = 10 },
            login = new { kind = "none" },
            startUrl = Site + "/",
        }).ExpectAsync(HttpStatusCode.OK);
        await SwitchAsync(ana, mapId, true).ExpectAsync(HttpStatusCode.OK);
        using (var queued = await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/server-runs", new { maxPages = 10 }))
        {
            Assert.True((await queued.ReadAsync<ShotRunDto>(HttpStatusCode.Created)).Screenshots);
        }

        using var crawler = factory.CreateClient();
        crawler.DefaultRequestHeaders.Add(SiteMapServerEndpoints.CrawlerKeyHeader, PinmeldApiFactory.CrawlerKey);
        crawler.DefaultRequestHeaders.Add("X-Pinmeld-Csrf", "1");
        ShotJobDto? job = null;
        for (var i = 0; i < 50 && job?.DocId != mapId; i++)
        {
            using var claimed = await crawler.PostJsonAsync("/api/crawler/claim", new { });
            job = await claimed.ReadAsync<ShotJobDto>();
        }

        Assert.True(job!.Screenshots);
        await crawler.PostJsonAsync($"/api/crawler/runs/{job.RunId}/pages", new { pages = new[] { Page("/") } }).ExpectAsync(HttpStatusCode.OK);
        await ShotAsync(crawler, $"/api/crawler/runs/{job.RunId}/screenshot?url={Uri.EscapeDataString(Site + "/")}&width=1280&height=2000", Png, "image/png")
            .ExpectAsync(HttpStatusCode.NoContent);
        await crawler.PostJsonAsync($"/api/crawler/runs/{job.RunId}/finish", new { status = "done" }).ExpectAsync(HttpStatusCode.NoContent);

        using var seen = await ana.GetAsync(new Uri(ShotUrl(mapId, job.RunId, "/"), UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, seen.StatusCode);
        Assert.Equal(Png, await seen.Content.ReadAsByteArrayAsync());
    }
}

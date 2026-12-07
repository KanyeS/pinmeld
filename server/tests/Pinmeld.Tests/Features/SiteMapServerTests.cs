using System.Net;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Tests.Features;

public sealed record SiteMapLoginDto(string Kind, string? Url, string? Username, bool HasPassword, bool HasTotp, string? HeaderName, bool HasHeaderValue);

public sealed record SiteMapScheduleDto(string Kind, int Day, int Minute, string TimeZone, int MaxPages);

public sealed record SiteMapServerDto(
    bool Available, string StartUrl, bool Hosted, string? VerifyUrl, string VerifyLine, SiteMapScheduleDto Schedule, SiteMapLoginDto Login, DateTime? NextRunAt);

public sealed record ServerRunDto(Guid Id, string Status, bool OnServer, bool StopRequested, string? Note, int PageCount);

public sealed record CrawlerLoginDto(string Kind, string? Url, string? Username, string? Password, string? Totp, string? HeaderName, string? HeaderValue);

public sealed record CrawlerCookieDto(string Name, string Value, string Url);

public sealed record CrawlerJobDto(
    Guid RunId, Guid DocId, string StartUrl, int MaxPages, string? Scope, string? VerifyToken, CrawlerLoginDto? Login, List<CrawlerCookieDto> Cookies);

/// <summary>
/// Site maps run on Pinmeld's server: people queue runs or schedule them, and the crawler service (with its key) takes them,
/// sends pages and finishes them. Sign-in secrets are kept encrypted and only ever go to the crawler.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class SiteMapServerTests(PinmeldApiFactory factory)
{
    private const string Site = "https://app.example.com";

    private async Task<(Guid OrgId, HttpClient Ana, HttpClient Viewer, Guid MapId)> MapAsync(string startUrl = Site + "/")
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = (await Scenario.CreateOrganizationAsync(admin)).Id;
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org, "Commenter");
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org, "Viewer");
        using var created = await ana.PostJsonAsync($"/api/orgs/{org}/docs", new { title = $"App map {Guid.NewGuid():N}", kind = "sitemap" });
        var mapId = (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;
        await SetAsync(ana, mapId, new { kind = "none" }, startUrl: startUrl);
        return (org, ana, viewer, mapId);
    }

    private static async Task<SiteMapServerDto> SetAsync(
        HttpClient client, Guid mapId, object login, object? schedule = null, string? startUrl = null, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.PutJsonAsync($"/api/docs/{mapId}/sitemap/server", new
        {
            startUrl,
            schedule = schedule ?? new { kind = "none", day = 0, minute = 0, timeZone = "UTC", maxPages = 200 },
            login,
        });
        if (expected != HttpStatusCode.OK)
        {
            Assert.Equal(expected, response.StatusCode);
            return null!;
        }

        return await response.ReadAsync<SiteMapServerDto>();
    }

    private HttpClient Crawler(string key = PinmeldApiFactory.CrawlerKey)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(SiteMapServerEndpoints.CrawlerKeyHeader, key);
        client.DefaultRequestHeaders.Add("X-Pinmeld-Csrf", "1");
        return client;
    }

    /// <summary>Takes every queued run until the one wanted (other tests' runs may be queued too).</summary>
    private static async Task<CrawlerJobDto> ClaimAsync(HttpClient crawler, Guid mapId)
    {
        for (var i = 0; i < 50; i++)
        {
            using var response = await crawler.PostJsonAsync("/api/crawler/claim", new { });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var job = await response.ReadAsync<CrawlerJobDto>();
            if (job.DocId == mapId)
            {
                return job;
            }
        }

        throw new InvalidOperationException("The map's run was never claimed.");
    }

    private static async Task<ServerRunDto> QueueAsync(HttpClient client, Guid mapId, int? maxPages = null)
    {
        using var response = await client.PostJsonAsync($"/api/docs/{mapId}/sitemap/server-runs", new { maxPages });
        return await response.ReadAsync<ServerRunDto>(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Sign_in_secrets_are_kept_encrypted_never_shown_and_only_go_to_the_crawler()
    {
        var (_, ana, viewer, mapId) = await MapAsync();
        await viewer.GetAsync(new Uri($"/api/docs/{mapId}/sitemap/server", UriKind.Relative)).ExpectAsync(HttpStatusCode.Forbidden);

        using (var get = await ana.GetAsync(new Uri($"/api/docs/{mapId}/sitemap/server", UriKind.Relative)))
        {
            var server = await get.ReadAsync<SiteMapServerDto>();
            Assert.True(server.Available);
            Assert.False(server.Hosted);
            Assert.Equal(Site + "/.well-known/pinmeld.txt", server.VerifyUrl);
            Assert.Matches("^pinmeld-site-map: [0-9a-f]{32}$", server.VerifyLine);
        }

        // A sign-in page elsewhere, a missing password and a made-up TOTP secret are refused.
        await SetAsync(ana, mapId, new { kind = "form", url = "https://evil.example.org/login", username = "qa@app.example.com", password = "pw" },
            expected: HttpStatusCode.BadRequest);
        await SetAsync(ana, mapId, new { kind = "form", url = Site + "/login", username = "qa@app.example.com" }, expected: HttpStatusCode.BadRequest);
        await SetAsync(ana, mapId, new { kind = "form", url = Site + "/login", username = "qa", password = "pw", totp = "not-base32!" },
            expected: HttpStatusCode.BadRequest);
        await SetAsync(ana, mapId, new { kind = "header", headerName = "Cookie", headerValue = "x" }, expected: HttpStatusCode.BadRequest);

        var saved = await SetAsync(ana, mapId, new
        {
            kind = "form", url = Site + "/login", username = "qa@app.example.com", password = "correct horse", totp = "JBSW Y3DP EHPK 3PXP",
        });
        Assert.Equal(new SiteMapLoginDto("form", Site + "/login", "qa@app.example.com", true, true, null, false), saved.Login);

        // Left out, the password stays.
        saved = await SetAsync(ana, mapId, new { kind = "form", url = Site + "/login", username = "qa2@app.example.com" });
        Assert.True(saved.Login.HasPassword);

        using (var scope = factory.Services.CreateScope())
        {
            var map = await scope.ServiceProvider.GetRequiredService<PinmeldDbContext>().SiteMaps.AsNoTracking().SingleAsync(m => m.DocId == mapId);
            Assert.NotNull(map.LoginPassword);
            Assert.DoesNotContain("correct horse", map.LoginPassword, StringComparison.Ordinal);
            Assert.DoesNotContain("JBSWY3DPEHPK3PXP", map.LoginTotp!, StringComparison.Ordinal);
        }

        await QueueAsync(ana, mapId);
        await Crawler("wrong-key-0123456789abcdef0123456789abcdef").PostJsonAsync("/api/crawler/claim", new { }).ExpectAsync(HttpStatusCode.NotFound);
        var job = await ClaimAsync(Crawler(), mapId);
        Assert.Equal(new CrawlerLoginDto("form", Site + "/login", "qa2@app.example.com", "correct horse", "JBSWY3DPEHPK3PXP", null, null), job.Login);
        Assert.Matches("^[0-9a-f]{32}$", job.VerifyToken!);
        Assert.Null(job.Scope);
        Assert.Empty(job.Cookies);

        // Switching to a header forgets the form's secrets.
        saved = await SetAsync(ana, mapId, new { kind = "header", headerName = "X-Test-Login", headerValue = "token-123" });
        Assert.Equal(new SiteMapLoginDto("header", null, null, false, false, "X-Test-Login", true), saved.Login);
    }

    [Fact]
    public async Task The_crawler_takes_a_queued_run_sends_its_pages_and_stops_when_asked()
    {
        var (_, ana, viewer, mapId) = await MapAsync();
        await viewer.PostJsonAsync($"/api/docs/{mapId}/sitemap/server-runs", new { }).ExpectAsync(HttpStatusCode.Forbidden);

        var run = await QueueAsync(ana, mapId, maxPages: 20);
        Assert.Equal(("queued", true), (run.Status, run.OnServer));
        // One at a time.
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/server-runs", new { }).ExpectAsync(HttpStatusCode.Conflict);
        // Only the crawler sends a server run's pages.
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/pages", new { pages = Array.Empty<object>() }).ExpectAsync(HttpStatusCode.NotFound);

        var crawler = Crawler();
        var job = await ClaimAsync(crawler, mapId);
        Assert.Equal((run.Id, Site + "/", 20), (job.RunId, job.StartUrl, job.MaxPages));

        using (var sent = await crawler.PostJsonAsync($"/api/crawler/runs/{run.Id}/pages", new
        {
            pages = new[] { new { url = Site + "/", route = "/", status = 200, title = "Home", depth = 0 } }, groups = new[] { "/c" },
        }))
        {
            Assert.False((await sent.ReadAsync<CrawlerPagesResponse>()).Stop);
        }

        // Pages from another site are refused.
        await crawler.PostJsonAsync($"/api/crawler/runs/{run.Id}/pages", new
        {
            pages = new[] { new { url = "https://elsewhere.example.org/", route = "/", status = 200, title = "x", depth = 1 } },
        }).ExpectAsync(HttpStatusCode.BadRequest);

        using (var stopped = await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/stop", new { }))
        {
            Assert.True((await stopped.ReadAsync<ServerRunDto>()).StopRequested);
        }

        using (var sent = await crawler.PostJsonAsync($"/api/crawler/runs/{run.Id}/pages", new { pages = Array.Empty<object>() }))
        {
            Assert.True((await sent.ReadAsync<CrawlerPagesResponse>()).Stop);
        }

        await crawler.PostJsonAsync($"/api/crawler/runs/{run.Id}/finish", new { status = "stopped" }).ExpectAsync(HttpStatusCode.NoContent);
        using var map = await ana.GetAsync(new Uri($"/api/docs/{mapId}/sitemap", UriKind.Relative));
        var latest = (await map.ReadAsync<ServerMapDto>()).Runs[0];
        Assert.Equal(("stopped", 1, "Stopped by hand."), (latest.Status, latest.PageCount, latest.Note));

        // A queued run stops at once.
        var queued = await QueueAsync(ana, mapId);
        using var stop = await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{queued.Id}/stop", new { });
        Assert.Equal("stopped", (await stop.ReadAsync<ServerRunDto>()).Status);
    }

    [Fact]
    public async Task A_hosted_site_needs_no_verification_and_the_crawler_gets_a_pass_to_its_pages_only()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = (await Scenario.CreateOrganizationAsync(admin)).Id;
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org, "Commenter");
        using var siteCreated = await ana.PostJsonAsync($"/api/orgs/{org}/docs", new { title = $"Proto {Guid.NewGuid():N}", kind = "site" });
        var siteId = (await siteCreated.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;
        using (var content = new ByteArrayContent(SiteTests.Zip(("index.html", "<!doctype html><title>Proto</title><a href=\"about\">About</a>"))))
        {
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/zip");
            using var uploaded = await ana.PostAsync(new Uri($"/api/docs/{siteId}/site", UriKind.Relative), content);
            Assert.Equal(HttpStatusCode.Created, uploaded.StatusCode);
        }

        using var siteInfo = await ana.GetAsync(new Uri($"/api/docs/{siteId}/site", UriKind.Relative));
        var folder = "http://localhost" + (await siteInfo.ReadAsync<SiteDto>()).Url;

        using var mapCreated = await ana.PostJsonAsync($"/api/orgs/{org}/docs", new { title = $"Proto map {Guid.NewGuid():N}", kind = "sitemap" });
        var mapId = (await mapCreated.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;
        var server = await SetAsync(ana, mapId, new { kind = "none" }, startUrl: folder);
        Assert.True(server.Hosted);

        await QueueAsync(ana, mapId);
        var job = await ClaimAsync(Crawler(), mapId);
        Assert.Equal(folder, job.Scope);
        Assert.Null(job.VerifyToken);
        Assert.Equal([SiteWarning.CookieName, SiteCrawlPass.CookieName], job.Cookies.Select(c => c.Name));

        // Someone with no Pinmeld session sees nothing; with the pass and the warning's cookie, the page.
        var path = new Uri(folder).AbsolutePath;
        using var stranger = factory.CreateClient(new() { HandleCookies = false });
        using (var nothing = await stranger.GetAsync(new Uri(path, UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.NotFound, nothing.StatusCode);
        }

        using var withPass = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        withPass.Headers.Add("Cookie", string.Join("; ", job.Cookies.Select(c => $"{c.Name}={c.Value}")));
        using (var page = await stranger.SendAsync(withPass))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Contains("<title>Proto</title>", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // The pass is for that site only.
        var pass = factory.Services.GetRequiredService<SiteCrawlPass>().Issue(Guid.NewGuid());
        using var otherPass = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        otherPass.Headers.Add("Cookie", $"{SiteCrawlPass.CookieName}={pass}; {SiteWarning.CookieName}={job.Cookies[0].Value}");
        using var refused = await stranger.SendAsync(otherPass);
        Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
    }

    [Fact]
    public async Task Scheduled_runs_are_queued_when_due_and_queued_runs_the_crawler_never_takes_fail()
    {
        var (_, ana, _, mapId) = await MapAsync();
        await SetAsync(ana, mapId, new { kind = "none" }, schedule: new { kind = "weekly", day = 9, minute = 0, timeZone = "UTC", maxPages = 50 },
            expected: HttpStatusCode.BadRequest);
        await SetAsync(ana, mapId, new { kind = "none" }, schedule: new { kind = "daily", day = 0, minute = 0, timeZone = "Mars/Olympus", maxPages = 50 },
            expected: HttpStatusCode.BadRequest);
        var saved = await SetAsync(ana, mapId, new { kind = "none" },
            schedule: new { kind = "daily", day = 0, minute = 9 * 60, timeZone = "Australia/Sydney", maxPages = 50 });
        Assert.NotNull(saved.NextRunAt);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            var map = await db.SiteMaps.SingleAsync(m => m.DocId == mapId);
            map.NextRunAt = DateTime.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        Assert.True(await factory.Services.GetRequiredService<SiteMapScheduler>().RunAsync(CancellationToken.None) >= 1);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            var run = await db.SiteMapRuns.SingleAsync(r => r.DocId == mapId);
            Assert.Equal((SiteMapRunStatuses.Queued, 50, true), (run.Status, run.MaxPages, run.OnServer));
            Assert.True((await db.SiteMaps.SingleAsync(m => m.DocId == mapId)).NextRunAt > DateTime.UtcNow);

            // Nobody took it for hours: it fails, saying why.
            await db.SiteMapRuns.Where(r => r.Id == run.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.StartedAt, DateTime.UtcNow.AddHours(-7)));
        }

        await factory.Services.GetRequiredService<SiteMapScheduler>().RunAsync(CancellationToken.None);
        using (var scope = factory.Services.CreateScope())
        {
            var run = await scope.ServiceProvider.GetRequiredService<PinmeldDbContext>().SiteMapRuns.AsNoTracking().SingleAsync(r => r.DocId == mapId);
            Assert.Equal(SiteMapRunStatuses.Failed, run.Status);
            Assert.Contains("crawler", run.Note, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Schedules_run_at_the_local_time_chosen_across_clock_changes()
    {
        var map = new SiteMap { DocId = Guid.NewGuid(), OrganizationId = Guid.NewGuid(), Schedule = SiteMapSchedules.Daily, ScheduleMinute = 9 * 60, ScheduleTimeZone = "Australia/Sydney" };
        // 9:00 in Sydney is 22:00 UTC the day before in summer (UTC+11), 23:00 in winter (UTC+10).
        Assert.Equal(new DateTime(2026, 12, 8, 22, 0, 0, DateTimeKind.Utc), SiteMapServerEndpoints.NextRun(map, new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(new DateTime(2026, 6, 8, 23, 0, 0, DateTimeKind.Utc), SiteMapServerEndpoints.NextRun(map, new DateTime(2026, 6, 8, 12, 0, 0, DateTimeKind.Utc)));

        map.Schedule = SiteMapSchedules.Weekly;
        map.ScheduleDay = (int)DayOfWeek.Monday;
        // From Tuesday 8 December 2026: next Monday is the 14th, 9:00 in Sydney.
        Assert.Equal(new DateTime(2026, 12, 13, 22, 0, 0, DateTimeKind.Utc), SiteMapServerEndpoints.NextRun(map, new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc)));

        map.Schedule = SiteMapSchedules.None;
        Assert.Null(SiteMapServerEndpoints.NextRun(map, DateTime.UtcNow));
    }

    [Fact]
    public void Sites_the_development_crawler_may_visit_on_this_machine_need_no_verifying_but_only_while_it_runs()
    {
        var options = new SiteMapOptions { DevCrawlerAllow = "localhost:5180, 127.0.0.1:5180" };
        Assert.False(options.IsDevSite(new Uri("http://localhost:5180/try/shop/"))); // configured, but no dev crawler: production
        options.DevCrawlerRunning = true;
        Assert.True(options.IsDevSite(new Uri("http://localhost:5180/try/shop/")));
        Assert.True(options.IsDevSite(new Uri("http://127.0.0.1:5180/")));
        Assert.False(options.IsDevSite(new Uri("http://localhost:5181/")));
        Assert.False(options.IsDevSite(new Uri("https://pinmeld.online/try/shop/")));
    }

    [Fact]
    public void Crawler_key_file_is_made_once_and_readable_by_the_group_only()
    {
        var folder = Directory.CreateTempSubdirectory("pinmeld-crawler-key");
        try
        {
            var path = Path.Combine(folder.FullName, "key");
            var key = CrawlerKeys.FromFile(path);
            Assert.Equal(64, key.Length);
            Assert.Equal(key, CrawlerKeys.FromFile(path));
            if (!OperatingSystem.IsWindows())
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(path));
            }

            Assert.Single(folder.GetFiles());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Development_crawler_is_found_from_the_server_folder()
    {
        var root = Directory.CreateTempSubdirectory("pinmeld-repo");
        try
        {
            var server = Directory.CreateDirectory(Path.Combine(root.FullName, "server", "src", "Pinmeld.Api"));
            Assert.Null(DevCrawler.FindCrawler(server.FullName));
            var dist = Directory.CreateDirectory(Path.Combine(root.FullName, "client", "apps", "crawler", "dist"));
            File.WriteAllText(Path.Combine(dist.FullName, "crawler.mjs"), "");
            Assert.Equal(Path.Combine(dist.FullName, "crawler.mjs"), DevCrawler.FindCrawler(server.FullName));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}

public sealed record ServerMapDto(List<ServerRunDto> Runs);

using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Tests.Features;

public sealed record SiteFindingDto(string Severity, string Title, string? Detail, string? Link);

public sealed record SiteVersionDto(int Number, int FileCount, long Bytes, string ScanStatus, List<SiteFindingDto> Findings, List<string> ExternalHosts, bool Live);

public sealed record SiteDto(string Url, int? LiveVersion, List<SiteVersionDto> Versions, bool CanUpload, string Description = "");

public sealed record SiteSummaryDto(
    Guid DocId, string OrganizationName, string Title, string Description, string Url, int? LiveVersion, string? ScanStatus, int FileCount,
    int OpenComments, int ResolvedComments);

public sealed record SiteUploadDto(SiteVersionDto? Version, List<SiteFindingDto> Findings);

public sealed record SiteGraphNodeDto(string Id, string Kind, bool Site = false);

public sealed record SiteGraphDto(List<SiteGraphNodeDto> Nodes, List<DocGraphEdgeDto> Edges);

/// <summary>
/// Hosted sites: a built prototype uploaded as a zip, served sandboxed at /sites/{slug}/ for comments, and kept away from
/// Pinmeld's API by its CSP, its sandbox and the server.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class SiteTests(PinmeldApiFactory factory)
{
    /// <summary>A small Vite build with the default base ('/'): absolute /assets/ paths everywhere.</summary>
    private static readonly (string, string)[] ViteBuild =
    [
        ("dist/index.html", "<!doctype html><html><head><title>Proto</title><script type=\"module\" crossorigin src=\"/assets/index-abc.js\"></script>"
            + "<link rel=\"stylesheet\" href=\"/assets/index-abc.css\"></head><body><div id=\"root\"></div></body></html>"),
        ("dist/assets/index-abc.js", "const l=function(e){return\"/\"+e};import(\"/assets/page-def.js\");fetch(\"https://cdn.example.org/data.json\");"),
        ("dist/assets/index-abc.css", "body{background:url(/assets/bg.png)}"),
        ("dist/assets/bg.png", "png"),
    ];

    internal static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                var entry = zip.CreateEntry(name);
                using var writer = entry.Open();
                writer.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return buffer.ToArray();
    }

    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid siteId, byte[] zip)
    {
        using var content = new ByteArrayContent(zip);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        return await client.PostAsync(new Uri($"/api/docs/{siteId}/site", UriKind.Relative), content);
    }

    private static async Task<SiteUploadDto> UploadOkAsync(HttpClient client, Guid siteId, byte[] zip)
    {
        using var response = await UploadAsync(client, siteId, zip);
        return await response.ReadAsync<SiteUploadDto>(HttpStatusCode.Created);
    }

    private static async Task<List<SiteFindingDto>> RefusedAsync(HttpClient client, Guid siteId, byte[] zip)
    {
        using var response = await UploadAsync(client, siteId, zip);
        var body = await response.ReadAsync<SiteUploadDto>(HttpStatusCode.UnprocessableEntity);
        Assert.Null(body.Version);
        return body.Findings;
    }

    private async Task<(HttpClient Admin, Guid OrgId, HttpClient Ana, HttpClient Viewer, Guid SiteId)> SiteAsync()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Commenter");
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var created = await ana.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"Prototype {Guid.NewGuid():N}", kind = "site" });
        return (admin, org.Id, ana, viewer, (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id);
    }

    private static async Task<SiteDto> GetSiteAsync(HttpClient client, Guid siteId)
    {
        using var response = await client.GetAsync(new Uri($"/api/docs/{siteId}/site", UriKind.Relative));
        return await response.ReadAsync<SiteDto>();
    }

    /// <summary>Clicks "continue" on the warning shown before a site, as the warning page does: a form POST from Pinmeld's origin.</summary>
    private static async Task AcceptWarningAsync(HttpClient client, string siteUrl, string? origin = "http://localhost", HttpStatusCode expected = HttpStatusCode.Redirect)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"{siteUrl}{SiteWarning.AcceptPath}", UriKind.Relative))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["return"] = $"{siteUrl}checkout?step=2" }),
        };
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        using var response = await client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.Redirect)
        {
            Assert.Equal($"{siteUrl}checkout?step=2", response.Headers.Location?.OriginalString);
        }
    }

    private static string Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(",", values)
        : response.Content.Headers.TryGetValues(name, out var content) ? string.Join(",", content) : "";

    [Fact]
    public async Task An_uploaded_build_is_served_sandboxed_to_people_who_can_see_it()
    {
        var (admin, _, ana, viewer, siteId) = await SiteAsync();
        await UploadAsync(viewer, siteId, Zip(ViteBuild)).ExpectAsync(HttpStatusCode.Forbidden);

        var upload = await UploadOkAsync(ana, siteId, Zip(ViteBuild));
        Assert.Equal((1, 4, true), (upload.Version!.Number, upload.Version.FileCount, upload.Version.Live));
        Assert.Contains("cdn.example.org", upload.Version.ExternalHosts);
        var site = await GetSiteAsync(viewer, siteId);
        Assert.False(site.CanUpload);
        Assert.Matches("^/sites/[0-9a-f]{32}/$", site.Url);

        // The page: the storage shim first in its head, and its absolute paths pointed at the site's folder.
        await AcceptWarningAsync(viewer, site.Url);
        using (var page = await viewer.GetAsync(new Uri(site.Url, UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
            var html = await page.Content.ReadAsStringAsync();
            Assert.StartsWith("<!doctype html><html><head><script>(function(){", html, StringComparison.Ordinal);
            Assert.Contains($"src=\"{site.Url}assets/index-abc.js\"", html, StringComparison.Ordinal);
            Assert.Contains($"href=\"{site.Url}assets/index-abc.css\"", html, StringComparison.Ordinal);

            var csp = Header(page, "Content-Security-Policy");
            Assert.StartsWith("sandbox allow-scripts ", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("allow-same-origin", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("escape-sandbox", csp, StringComparison.Ordinal);
            Assert.Contains($"default-src http://localhost{site.Url} data: blob:", csp, StringComparison.Ordinal);
            Assert.Contains("https://cdn.example.org", csp, StringComparison.Ordinal);
            // Pinmeld's own origin is only ever allowed with the site's path.
            Assert.DoesNotContain("http://localhost ", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("'self'", csp, StringComparison.Ordinal);
            Assert.Contains("base-uri 'none'", csp, StringComparison.Ordinal);
            Assert.Equal("cross-origin", Header(page, "Cross-Origin-Resource-Policy"));
            Assert.Equal("no-referrer", Header(page, "Referrer-Policy"));
        }

        // Files the page loads go by the site's address alone: its sandboxed requests carry no cookies.
        using var anonymous = factory.CreateClient();
        using (var script = await anonymous.GetAsync(new Uri($"{site.Url}assets/index-abc.js", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, script.StatusCode);
            Assert.Equal("text/javascript", script.Content.Headers.ContentType?.MediaType);
            Assert.Equal("*", Header(script, "Access-Control-Allow-Origin"));
            Assert.False(script.Headers.Contains("Access-Control-Allow-Credentials"));
            var js = await script.Content.ReadAsStringAsync();
            Assert.Contains($"return\"{site.Url}\"+e", js, StringComparison.Ordinal);
            Assert.Contains($"import(\"{site.Url}assets/page-def.js\")", js, StringComparison.Ordinal);
        }

        using (var css = await anonymous.GetAsync(new Uri($"{site.Url}assets/index-abc.css", UriKind.Relative)))
        {
            Assert.Contains($"url({site.Url}assets/bg.png)", await css.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // Pages are only for people who can see the site.
        await anonymous.GetAsync(new Uri(site.Url, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        var elsewhere = await Scenario.CreateOrganizationAsync(admin);
        var (outsider, _) = await Scenario.AddMemberAsync(factory, admin, elsewhere.Id, "Commenter");
        await outsider.GetAsync(new Uri(site.Url, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await outsider.GetAsync(new Uri($"/api/docs/{siteId}/site", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        // Single-page app routes get the entry page; missing files are 404s, sandboxed like everything else here.
        using (var route = await viewer.GetAsync(new Uri($"{site.Url}settings/profile", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, route.StatusCode);
            Assert.Contains("<div id=\"root\">", await route.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var missing = await viewer.GetAsync(new Uri($"{site.Url}assets/nope.js", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            Assert.StartsWith("sandbox ", Header(missing, "Content-Security-Policy"), StringComparison.Ordinal);
        }

        // No trailing slash: sent to the folder, so relative paths resolve inside it.
        using (var bare = await viewer.GetAsync(new Uri(site.Url.TrimEnd('/'), UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.Redirect, bare.StatusCode);
            Assert.Equal(site.Url, bare.Headers.Location?.OriginalString);
        }

        outsider.Dispose();
        admin.Dispose();
        ana.Dispose();
        viewer.Dispose();
    }

    [Fact]
    public async Task A_site_never_serves_a_service_worker_or_its_hidden_files()
    {
        var (admin, _, ana, viewer, siteId) = await SiteAsync();
        await UploadOkAsync(ana, siteId, Zip([.. ViteBuild, ("dist/sw.js", "self.onfetch=()=>{}"), ("dist/.env", "SECRET=1"), ("dist/.git/config", "x")]));
        var site = await GetSiteAsync(viewer, siteId);
        using var anonymous = factory.CreateClient();

        using (var worker = new HttpRequestMessage(HttpMethod.Get, new Uri($"{site.Url}sw.js", UriKind.Relative)))
        {
            worker.Headers.Add("Service-Worker", "script");
            using var response = await anonymous.SendAsync(worker);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        await anonymous.GetAsync(new Uri($"{site.Url}.env", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await anonymous.GetAsync(new Uri($"{site.Url}.git/config", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await anonymous.GetAsync(new Uri($"{site.Url}..%2F..%2Fetc%2Fpasswd", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        admin.Dispose();
        ana.Dispose();
        viewer.Dispose();
    }

    [Fact]
    public async Task Uploads_that_cant_be_a_hosted_site_are_refused_and_say_why()
    {
        var (admin, _, ana, viewer, siteId) = await SiteAsync();

        Assert.Contains("unsafe name", (await RefusedAsync(ana, siteId, Zip(("index.html", "x"), ("../evil.js", "x")))).Single().Title, StringComparison.Ordinal);
        Assert.Contains("unsafe name", (await RefusedAsync(ana, siteId, Zip(("index.html", "x"), ("/etc/evil.js", "x")))).Single().Title, StringComparison.Ordinal);
        Assert.Contains("isn't a zip", (await RefusedAsync(ana, siteId, Encoding.UTF8.GetBytes("not a zip"))).Single().Title, StringComparison.Ordinal);
        Assert.Contains("source code", (await RefusedAsync(ana, siteId, Zip(("package.json", "{}"), ("src/main.tsx", "x"), ("vite.config.ts", "x")))).Single().Title, StringComparison.Ordinal);
        Assert.Contains("no index.html", (await RefusedAsync(ana, siteId, Zip(("about.html", "x")))).Single().Title, StringComparison.Ordinal);
        Assert.Contains("server code", (await RefusedAsync(ana, siteId, Zip(("index.html", "x"), ("server.js", "x")))).Single().Title, StringComparison.Ordinal);
        Assert.Contains("Next.js", (await RefusedAsync(ana, siteId, Zip(("index.html", "x"), (".next/server/app.js", "x")))).Single().Title, StringComparison.Ordinal);

        // A link in the zip (Unix file type 0xA000 in its attributes).
        using (var buffer = new MemoryStream())
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                zip.CreateEntry("index.html").Open().Dispose();
                var link = zip.CreateEntry("secrets");
                link.ExternalAttributes = unchecked((int)0xA1FF0000);
                using var target = link.Open();
                target.Write("/etc/passwd"u8);
            }

            Assert.Contains("link", (await RefusedAsync(ana, siteId, buffer.ToArray())).Single().Title, StringComparison.Ordinal);
        }

        // A zip bomb: a small zip that unpacks past the limit for one file. Bytes are counted as they're read.
        using (var buffer = new MemoryStream())
        {
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                zip.CreateEntry("index.html").Open().Dispose();
                using var big = zip.CreateEntry("big.bin", CompressionLevel.SmallestSize).Open();
                var zeros = new byte[1024 * 1024];
                for (var i = 0; i <= SiteArchive.MaxFileBytes / zeros.Length; i++)
                {
                    big.Write(zeros);
                }
            }

            Assert.True(buffer.Length < 1024 * 1024);
            Assert.Contains("larger than", (await RefusedAsync(ana, siteId, buffer.ToArray())).Single().Title, StringComparison.Ordinal);
        }

        // Nothing was stored or made live.
        var site = await GetSiteAsync(ana, siteId);
        Assert.Equal((null, 0), (site.LiveVersion, site.Versions.Count));
        admin.Dispose();
        ana.Dispose();
        viewer.Dispose();
    }

    [Fact]
    public async Task The_checks_warn_about_what_wont_work_once_hosted()
    {
        var (admin, _, ana, viewer, siteId) = await SiteAsync();
        var upload = await UploadOkAsync(ana, siteId, Zip(
            ("index.html", "<script src=\"app.js\"></script>"),
            ("app.js", "fetch('http://localhost:3000/api/todos');createClient('https://abc.supabase.co');const k='sk-proj-" + new string('a', 40) + "';"),
            (".env.local", "OPENAI_API_KEY=x")));
        Assert.Equal("warnings", upload.Version!.ScanStatus);
        Assert.True(upload.Version.Live);
        var titles = upload.Findings.Where(f => f.Severity == "warning").Select(f => f.Title).ToList();
        Assert.Contains(titles, t => t.Contains("your own computer", StringComparison.Ordinal));
        Assert.Contains(titles, t => t.Contains("Supabase", StringComparison.Ordinal));
        Assert.Contains(titles, t => t.Contains("secret key", StringComparison.Ordinal));
        Assert.Contains(titles, t => t.Contains(".env", StringComparison.Ordinal));
        Assert.Equal(2, upload.Version.FileCount); // the .env file wasn't kept
        admin.Dispose();
        ana.Dispose();
        viewer.Dispose();
    }

    [Fact]
    public async Task A_version_that_uses_a_known_dangerous_host_is_kept_but_never_served()
    {
        var (admin, _, ana, viewer, siteId) = await SiteAsync();
        var first = await UploadOkAsync(ana, siteId, Zip(ViteBuild));
        factory.SiteThreats.Dangerous["phish.example.net"] = "SOCIAL_ENGINEERING";
        var second = await UploadOkAsync(ana, siteId, Zip(("index.html", "<a href=\"https://phish.example.net/login\">Log in</a>")));
        Assert.Equal("blocked", second.Version!.ScanStatus);
        Assert.False(second.Version.Live);
        Assert.Contains(second.Findings, f => f.Severity == "blocked" && f.Title.Contains("phish.example.net", StringComparison.Ordinal));

        // The first version is still the one served, and the blocked one can't be made live.
        var site = await GetSiteAsync(ana, siteId);
        Assert.Equal(first.Version!.Number, site.LiveVersion);
        await AcceptWarningAsync(viewer, site.Url);
        using (var page = await viewer.GetAsync(new Uri(site.Url, UriKind.Relative)))
        {
            Assert.Contains("<div id=\"root\">", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        await ana.PostJsonAsync($"/api/docs/{siteId}/site/versions/{second.Version.Number}/live", new { }).ExpectAsync(HttpStatusCode.Conflict);
        admin.Dispose();
        ana.Dispose();
        viewer.Dispose();
    }

    [Fact]
    public async Task Libraries_with_known_vulnerabilities_are_reported()
    {
        factory.Services.GetRequiredService<RetireDatabase>().Use("""
            { "jquery": { "vulnerabilities": [ { "below": "1.9.0", "severity": "medium", "identifiers": { "summary": "XSS in selector" }, "info": ["https://example.org/advisory"] },
                                               { "atOrAbove": "3.0.0", "below": "3.5.0", "severity": "high", "identifiers": { "summary": "Not this one" } } ],
                          "extractors": { "filecontent": [ "/\\*!? jQuery v(§§version§§)" ], "filename": [ "jquery-(§§version§§)(\\.min)?\\.js" ] } } }
            """);
        var (admin, _, ana, viewer, siteId) = await SiteAsync();
        var upload = await UploadOkAsync(ana, siteId, Zip(("index.html", "x"), ("assets/vendor.js", "/*! jQuery v1.8.3 | (c) jQuery Foundation */")));
        var finding = Assert.Single(upload.Findings, f => f.Title.StartsWith("jquery", StringComparison.Ordinal));
        Assert.Equal(("warning", "jquery 1.8.3 has known vulnerabilities (1, up to medium)."), (finding.Severity, finding.Title));
        Assert.Equal("https://example.org/advisory", finding.Link);
        admin.Dispose();
        ana.Dispose();
        viewer.Dispose();
    }

    [Fact]
    public async Task Only_the_newest_versions_are_kept_and_any_of_them_can_go_live_again()
    {
        var (admin, orgId, ana, viewer, siteId) = await SiteAsync();
        for (var i = 1; i <= 4; i++)
        {
            await UploadOkAsync(ana, siteId, Zip(("index.html", $"<p>v{i}</p>")));
        }

        var site = await GetSiteAsync(ana, siteId);
        Assert.Equal([4, 3, 2], site.Versions.Select(v => v.Number));
        Assert.Equal(4, site.LiveVersion);

        using (var live = await ana.PostJsonAsync($"/api/docs/{siteId}/site/versions/2/live", new { }))
        {
            Assert.Equal(2, (await live.ReadAsync<SiteDto>()).LiveVersion);
        }

        await AcceptWarningAsync(viewer, site.Url);
        using (var page = await viewer.GetAsync(new Uri(site.Url, UriKind.Relative)))
        {
            Assert.EndsWith("<p>v2</p>", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        await viewer.PostJsonAsync($"/api/docs/{siteId}/site/versions/3/live", new { }).ExpectAsync(HttpStatusCode.Forbidden);

        // The files show on the Storage page, three versions' worth.
        using var storage = await admin.GetAsync(new Uri($"/api/orgs/{orgId}/storage", UriKind.Relative));
        using var json = JsonDocument.Parse(await storage.Content.ReadAsStringAsync());
        var sites = json.RootElement.GetProperty("categories").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "sites");
        Assert.Equal(3, sites.GetProperty("count").GetInt32());
        admin.Dispose();
        ana.Dispose();
        viewer.Dispose();
    }

    [Fact]
    public async Task The_graph_links_a_site_to_the_comments_left_on_it()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        using var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"Prototype {Guid.NewGuid():N}", kind = "site" });
        var siteId = (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;
        await UploadOkAsync(admin, siteId, Zip(ViteBuild));
        var site = await GetSiteAsync(admin, siteId);

        using var comment = await admin.PostJsonAsync($"/api/projects/{project.Id}/live/annotations", new
        {
            url = $"https://pinmeld.example{site.Url}", kind = "Pin", body = "The button is off-screen",
            anchor = new { element = new { path = new[] { "h1" }, tag = "h1" } }, geometry = new { kind = "Pin", point = new { x = 0.5, y = 0.5 } }, viewportWidth = 1200,
        });
        var commentId = JsonDocument.Parse(await comment.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetGuid();

        using var graph = await admin.GetAsync(new Uri($"/api/orgs/{org.Id}/docs/graph", UriKind.Relative));
        var body = await graph.ReadAsync<SiteGraphDto>();
        Assert.True(body.Nodes.Single(n => n.Id == $"d:{siteId}").Site);
        Assert.Contains(body.Nodes, n => n.Id == $"c:{commentId}");
        Assert.Contains(new DocGraphEdgeDto($"d:{siteId}", $"c:{commentId}"), body.Edges);
        admin.Dispose();
    }

    [Theory]
    [InlineData(null, "null", null, HttpStatusCode.Forbidden)] // a sandboxed page (a hosted site)
    [InlineData("cross-site", null, null, HttpStatusCode.Forbidden)]
    [InlineData("same-site", null, null, HttpStatusCode.Forbidden)]
    [InlineData("cross-site", null, "navigate", HttpStatusCode.Forbidden)] // a site sending the whole tab to an API address
    [InlineData("cross-site", "chrome-extension://abcdef", null, HttpStatusCode.OK)] // the extension's own requests
    [InlineData("same-origin", "http://localhost", null, HttpStatusCode.OK)] // Pinmeld's own pages
    [InlineData("none", null, "navigate", HttpStatusCode.OK)] // typed in
    [InlineData(null, null, null, HttpStatusCode.OK)] // not a browser
    public async Task The_api_refuses_requests_from_other_sites_and_sandboxed_pages(string? fetchSite, string? origin, string? mode, HttpStatusCode expected)
    {
        using var admin = await factory.SignInAsAdminAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/me", UriKind.Relative));
        if (fetchSite is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", fetchSite);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (mode is not null)
        {
            request.Headers.Add("Sec-Fetch-Mode", mode);
        }

        using var response = await admin.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Requests_with_their_own_token_and_tracker_sign_in_callbacks_get_through()
    {
        Assert.False(SiteIsolation.Refuses(Request("GET", "/api/me", ("Sec-Fetch-Site", "cross-site"), ("Authorization", "Bearer abc"))));
        Assert.False(SiteIsolation.Refuses(Request("GET", "/api/me/tracker-accounts/github/callback", ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "navigate"))));
        Assert.True(SiteIsolation.Refuses(Request("POST", "/api/me/tracker-accounts/github/callback", ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "navigate"))));
        Assert.True(SiteIsolation.Refuses(Request("GET", "/api/me/tracker-accounts/github/callback", ("Sec-Fetch-Site", "cross-site"), ("Sec-Fetch-Mode", "cors"))));
        Assert.False(SiteIsolation.Refuses(Request("GET", "/sites/abc/", ("Origin", "null"))));
        Assert.False(SiteIsolation.Refuses(Request("GET", "/auth/callback/google", ("Sec-Fetch-Site", "cross-site"))));

        // The desktop app's live connections, from its own origin; nothing else it could ask for without a token.
        foreach (var origin in new[] { "pinmeld-app://localhost", "http://pinmeld-app.localhost" })
        {
            Assert.False(SiteIsolation.Refuses(Request("GET", "/api/docs/hub", ("Origin", origin), ("Sec-Fetch-Site", "cross-site"))));
            Assert.False(SiteIsolation.Refuses(Request("GET", "/api/presence/hub", ("Origin", origin), ("Sec-Fetch-Site", "cross-site"))));
            Assert.True(SiteIsolation.Refuses(Request("GET", "/api/me", ("Origin", origin), ("Sec-Fetch-Site", "cross-site"))));
            Assert.True(SiteIsolation.Refuses(Request("POST", "/api/presence/ticket", ("Origin", origin), ("Sec-Fetch-Site", "cross-site"))));
        }

        // A hosted site (opaque origin) or any other site still can't reach the hubs.
        Assert.True(SiteIsolation.Refuses(Request("GET", "/api/docs/hub", ("Origin", "null"))));
        Assert.True(SiteIsolation.Refuses(Request("GET", "/api/docs/hub", ("Origin", "https://evil.example"), ("Sec-Fetch-Site", "cross-site"))));
        Assert.True(SiteIsolation.Refuses(Request("GET", "/api/docs/hub", ("Origin", "pinmeld-app://evil.example"), ("Sec-Fetch-Site", "cross-site"))));
        await Task.CompletedTask;

        static Microsoft.AspNetCore.Http.HttpRequest Request(string method, string path, params (string Name, string Value)[] headers)
        {
            var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
            context.Request.Method = method;
            context.Request.Path = path;
            foreach (var (name, value) in headers)
            {
                context.Request.Headers[name] = value;
            }

            return context.Request;
        }
    }

    [Fact]
    public void A_sites_csp_never_allows_pinmelds_own_host()
    {
        var hosts = SiteChecks.ExternalHosts(
            new Dictionary<string, string>
            {
                ["app.js"] = "fetch('https://pinmeld.example.com/api/me');fetch('https://evil.pinmeld.example.com/x');fetch('https://api.example.org/v1');"
                    + "fetch('http://127.0.0.1:8080/');fetch('https://10.0.0.1/');fetch('https://localhost/');fetch('https://x.localhost/')",
                ["app.js.map"] = "https://from-a-source-map.example.org/",
            },
            ["pinmeld.example.com"]);
        Assert.Equal(["api.example.org"], hosts);

        var csp = SitePolicy.Csp("https://pinmeld.example.com", "0123456789abcdef0123456789abcdef", hosts);
        Assert.DoesNotContain("https://pinmeld.example.com ", csp, StringComparison.Ordinal);
        Assert.DoesNotContain("https://pinmeld.example.com;", csp, StringComparison.Ordinal);
        Assert.Contains("default-src https://pinmeld.example.com/sites/0123456789abcdef0123456789abcdef/ ", csp, StringComparison.Ordinal);
        Assert.Contains("form-action https://pinmeld.example.com/sites/0123456789abcdef0123456789abcdef/ ", csp, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sites_have_a_description_and_are_listed_for_everyone_who_can_see_them()
    {
        var (admin, orgId, ana, viewer, siteId) = await SiteAsync();
        await viewer.PutJsonAsync($"/api/docs/{siteId}/site/description", new { description = "Nope" }).ExpectAsync(HttpStatusCode.Forbidden);
        await ana.PutJsonAsync($"/api/docs/{siteId}/site/description", new { description = new string('x', 2001) }).ExpectAsync(HttpStatusCode.BadRequest);
        using (var described = await ana.PutJsonAsync($"/api/docs/{siteId}/site/description", new { description = "  The new checkout flow, for the design review.  " }))
        {
            Assert.Equal("The new checkout flow, for the design review.", (await described.ReadAsync<SiteDto>()).Description);
        }

        await UploadOkAsync(ana, siteId, Zip(ViteBuild));
        var site = await GetSiteAsync(viewer, siteId);
        var project = await Scenario.CreateProjectAsync(admin, orgId);
        foreach (var page in new[] { "", "checkout" })
        {
            using var comment = await admin.PostJsonAsync($"/api/projects/{project.Id}/live/annotations", new
            {
                url = $"https://pinmeld.example{site.Url}{page}", kind = "Pin", body = "Look here",
                anchor = new { element = new { path = new[] { "h1" }, tag = "h1" } }, geometry = new { kind = "Pin", point = new { x = 0.5, y = 0.5 } }, viewportWidth = 1200,
            });
            Assert.Equal(HttpStatusCode.Created, comment.StatusCode);
        }

        // Members see it, with its description, live version and the comments on all its pages; others don't.
        using (var list = await admin.GetAsync(new Uri("/api/sites", UriKind.Relative)))
        {
            var listed = Assert.Single(await list.ReadAsync<List<SiteSummaryDto>>(), s => s.DocId == siteId);
            Assert.Equal(("The new checkout flow, for the design review.", site.Url, 1, "clean", 4, 2, 0),
                (listed.Description, listed.Url, listed.LiveVersion, listed.ScanStatus, listed.FileCount, listed.OpenComments, listed.ResolvedComments));
        }

        using (var list = await viewer.GetAsync(new Uri("/api/sites", UriKind.Relative)))
        {
            Assert.Contains(await list.ReadAsync<List<SiteSummaryDto>>(), s => s.DocId == siteId);
        }

        var elsewhere = await Scenario.CreateOrganizationAsync(admin);
        var (outsider, _) = await Scenario.AddMemberAsync(factory, admin, elsewhere.Id, "Commenter");
        using (var list = await outsider.GetAsync(new Uri("/api/sites", UriKind.Relative)))
        {
            Assert.DoesNotContain(await list.ReadAsync<List<SiteSummaryDto>>(), s => s.DocId == siteId);
        }

        // The description is searchable, like the rest of the docs.
        using (var search = await viewer.GetAsync(new Uri($"/api/orgs/{orgId}/docs/search?q=checkout", UriKind.Relative)))
        {
            Assert.Contains(siteId.ToString(), await search.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        outsider.Dispose();
        admin.Dispose();
        ana.Dispose();
        viewer.Dispose();
    }

    [Fact]
    public async Task A_warning_comes_before_a_site_until_the_person_accepts_it()
    {
        var (admin, _, ana, viewer, siteId) = await SiteAsync();
        await ana.PutJsonAsync($"/api/docs/{siteId}/site/description", new { description = "Checkout <b>prototype</b>" }).ExpectAsync(HttpStatusCode.OK);
        await UploadOkAsync(ana, siteId, Zip(ViteBuild));
        var site = await GetSiteAsync(viewer, siteId);

        // Any page of the site, however it's reached: the warning, as Pinmeld's own page (no sandbox, no scripts).
        foreach (var page in new[] { site.Url, $"{site.Url}checkout" })
        {
            using var warning = await viewer.GetAsync(new Uri(page, UriKind.Relative));
            Assert.Equal(HttpStatusCode.OK, warning.StatusCode);
            var html = await warning.Content.ReadAsStringAsync();
            Assert.Contains("This site isn't part of Pinmeld.", html, StringComparison.Ordinal);
            Assert.Contains("we can't guarantee it's safe", html, StringComparison.Ordinal);
            Assert.Contains("Checkout &lt;b&gt;prototype&lt;/b&gt;", html, StringComparison.Ordinal); // what people write is never markup
            Assert.DoesNotContain("<div id=\"root\">", html, StringComparison.Ordinal);
            Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
            var csp = Header(warning, "Content-Security-Policy");
            Assert.StartsWith("default-src 'none'", csp, StringComparison.Ordinal);
            Assert.DoesNotContain("sandbox", csp, StringComparison.Ordinal);
            Assert.Equal("", Header(warning, "Access-Control-Allow-Origin"));
        }

        // Only the warning page itself can accept: not a link, another site, or the sandboxed site.
        await AcceptWarningAsync(viewer, site.Url, origin: null, expected: HttpStatusCode.Forbidden);
        await AcceptWarningAsync(viewer, site.Url, origin: "null", expected: HttpStatusCode.Forbidden);
        await AcceptWarningAsync(viewer, site.Url, origin: "https://evil.example", expected: HttpStatusCode.Forbidden);
        using (var outsiderClient = factory.CreateClient())
        {
            await AcceptWarningAsync(outsiderClient, site.Url, expected: HttpStatusCode.NotFound);
        }

        await AcceptWarningAsync(viewer, site.Url);
        using (var page = await viewer.GetAsync(new Uri($"{site.Url}checkout", UriKind.Relative)))
        {
            Assert.Contains("<div id=\"root\">", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // Accepting is per person: Ana hasn't yet. And a new version asks again.
        using (var page = await ana.GetAsync(new Uri(site.Url, UriKind.Relative)))
        {
            Assert.Contains("This site isn't part of Pinmeld.", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        await UploadOkAsync(ana, siteId, Zip(ViteBuild));
        using (var page = await viewer.GetAsync(new Uri(site.Url, UriKind.Relative)))
        {
            Assert.Contains("This site isn't part of Pinmeld.", await page.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        // A redirect back only ever goes inside the site.
        using (var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"{site.Url}{SiteWarning.AcceptPath}", UriKind.Relative)))
        {
            request.Headers.Add("Origin", "http://localhost");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["return"] = "https://evil.example/" });
            using var response = await viewer.SendAsync(request);
            Assert.Equal(site.Url, response.Headers.Location?.OriginalString);
        }

        admin.Dispose();
        ana.Dispose();
        viewer.Dispose();
    }

    /// <summary>
    /// The extension's end-to-end test serves a hostile site with a copy of this policy (client/apps/extension/e2e/hostile-site.ts)
    /// to check, in real browsers, that a site can't reach Pinmeld. If this changes, change that copy too.
    /// </summary>
    [Fact]
    public void The_csp_matches_the_copy_the_browser_tests_use() =>
        Assert.Equal(
            "sandbox allow-scripts allow-forms allow-popups allow-modals allow-downloads; "
            + "default-src http://127.0.0.1:9/sites/0123456789abcdef0123456789abcdef/ data: blob: 'unsafe-inline' 'unsafe-eval' 'wasm-unsafe-eval' "
            + string.Join(" ", SitePolicy.CommonHosts.Select(h => $"https://{h}")) + "; "
            + "form-action http://127.0.0.1:9/sites/0123456789abcdef0123456789abcdef/ " + string.Join(" ", SitePolicy.CommonHosts.Select(h => $"https://{h}"))
            + "; base-uri 'none'; frame-ancestors 'none'",
            SitePolicy.Csp("http://127.0.0.1:9", "0123456789abcdef0123456789abcdef", []));

    [Fact]
    public async Task An_unreachable_library_list_is_tried_again_only_after_an_hour()
    {
        var handler = new CountingHandler();
        using var services = new ServiceCollection().AddLogging().AddHttpClient(RetireDatabase.ClientName).ConfigurePrimaryHttpMessageHandler(() => handler).Services.BuildServiceProvider();
        var clock = new ManualClock();
        using var retire = new RetireDatabase(services.GetRequiredService<IHttpClientFactory>(), Microsoft.Extensions.Options.Options.Create(new SiteOptions { RetireRepositoryUrl = "https://unreachable.example/repo.json" }),
            clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<RetireDatabase>.Instance);

        Assert.Null(await retire.GetAsync(CancellationToken.None));
        Assert.Null(await retire.GetAsync(CancellationToken.None));
        Assert.Equal(1, handler.Calls); // not tried again for every upload
        clock.Now += RetireDatabase.RetryAfter;
        Assert.Null(await retire.GetAsync(CancellationToken.None));
        Assert.Equal(2, handler.Calls);
    }

    private sealed class ManualClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            throw new HttpRequestException("unreachable");
        }
    }

    [Theory]
    [InlineData("assets/index-BrPeYzxq.js", true)]
    [InlineData("assets/index-abc12345.css", true)]
    [InlineData("static/js/main.3f2a1b9c.js", true)]
    [InlineData("_next/static/chunks/app-4f9d2a1be0c3.js", true)]
    [InlineData("assets/app-settings.js", false)]
    [InlineData("assets/bundle-production.js", false)]
    [InlineData("Logo-Final2024.png", false)]
    [InlineData("index.html", false)]
    [InlineData("data.json", false)]
    public void Only_build_output_named_by_its_content_is_cached_for_good(string path, bool hashed) =>
        Assert.Equal(hashed, SiteEndpoints.Hashed(path));

    [Fact]
    public async Task Browsers_keep_a_sites_files_and_ask_the_server_only_about_the_rest()
    {
        var (admin, _, ana, viewer, siteId) = await SiteAsync();
        await UploadOkAsync(ana, siteId, Zip([.. ViteBuild, ("dist/assets/app-Bx7kQ2pd.js", "console.log(1)"), ("dist/logo.png", "png")]));
        var site = await GetSiteAsync(viewer, siteId);
        using var anonymous = factory.CreateClient();

        // Content-named build output: kept for a year, never asked about again.
        using (var hashed = await anonymous.GetAsync(new Uri($"{site.Url}assets/app-Bx7kQ2pd.js", UriKind.Relative)))
        {
            var cache = hashed.Headers.CacheControl!;
            Assert.Equal((true, TimeSpan.FromDays(365)), (cache.Private, cache.MaxAge));
            Assert.Contains(cache.Extensions, e => e.Name == "immutable");
        }

        // Other files: checked each time, and answered without the store while the same version is live.
        string tag;
        using (var logo = await anonymous.GetAsync(new Uri($"{site.Url}logo.png", UriKind.Relative)))
        {
            Assert.Equal("no-cache", Header(logo, "Cache-Control"));
            tag = Header(logo, "ETag");
            Assert.Equal("\"v1\"", tag);
        }

        var store = factory.Services.GetRequiredService<Pinmeld.Api.Features.Media.IMediaStore>();
        await store.DeleteAsync(SiteEndpoints.FileKey(siteId, 1, "logo.png"), CancellationToken.None); // proves the store isn't read
        using (var again = new HttpRequestMessage(HttpMethod.Get, new Uri($"{site.Url}logo.png", UriKind.Relative)))
        {
            again.Headers.TryAddWithoutValidation("If-None-Match", tag);
            using var response = await anonymous.SendAsync(again);
            Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        }

        // Pages are never cached or tagged: a new version, and the warning, always show.
        await AcceptWarningAsync(viewer, site.Url);
        using (var page = await viewer.GetAsync(new Uri(site.Url, UriKind.Relative)))
        {
            Assert.Equal("no-cache", Header(page, "Cache-Control"));
            Assert.Equal("", Header(page, "ETag"));
        }

        // A new version: the old tag no longer matches.
        await UploadOkAsync(ana, siteId, Zip([.. ViteBuild, ("dist/logo.png", "png2")]));
        using (var stale = new HttpRequestMessage(HttpMethod.Get, new Uri($"{site.Url}logo.png", UriKind.Relative)))
        {
            stale.Headers.TryAddWithoutValidation("If-None-Match", tag);
            using var response = await anonymous.SendAsync(stale);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("png2", await response.Content.ReadAsStringAsync());
        }

        admin.Dispose();
        ana.Dispose();
        viewer.Dispose();
    }

    [Theory]
    [InlineData("1.8.3", "1.9.0", -1)]
    [InlineData("1.10.0", "1.9.0", 1)]
    [InlineData("3.5.0", "3.5.0", 0)]
    [InlineData("3.5.0-beta1", "3.5.0", -1)]
    [InlineData("3.5", "3.5.1", -1)]
    public void Versions_compare_like_retire_js(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(SiteScanner.Compare(a, b)));

    [Fact]
    public async Task Sites_follow_their_feature_switch()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        await admin.PutJsonAsync("/api/admin/features", new { sites = false }).ExpectAsync(HttpStatusCode.OK);
        try
        {
            await admin.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"Off {Guid.NewGuid():N}", kind = "site" }).ExpectAsync(HttpStatusCode.NotFound);
            await admin.GetAsync(new Uri("/sites/0123456789abcdef0123456789abcdef/", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        }
        finally
        {
            await admin.PutJsonAsync("/api/admin/features", new { sites = true }).ExpectAsync(HttpStatusCode.OK);
        }
    }
}

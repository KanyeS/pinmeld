using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

/// <summary>A comment's screenshot shown in the issue made from it, from a public address that ends with the comment.</summary>
public sealed partial class IssueTrackerTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 1, 2, 3, 4];

    [Fact]
    public async Task Screenshots_show_in_issues_from_a_public_address_that_stops_working_when_the_comment_goes()
    {
        var (admin, projectId, ana, _, viewer) = await ProjectAsync();
        using var _a = admin;
        using var _b = ana;
        using var _c = viewer;
        const string Repo = "https://api.github.com/repos/acme/shots";
        factory.Outbound.Responders[Repo] = (_, _) => Json(new { has_issues = true, permissions = new { push = true } });
        factory.Outbound.Responders[$"{Repo}/issues"] = (_, _) => Json(new { number = 4, html_url = "https://github.com/acme/shots/issues/4" }, HttpStatusCode.Created);
        using var connected = await admin.PostJsonAsync($"/api/projects/{projectId}/issue-trackers", new { kind = "github", token = "ghp", settings = new { owner = "acme", repo = "shots" } });
        var tracker = await connected.ReadAsync<TrackerDto>(HttpStatusCode.Created);

        var comment = await CommentAsync(ana, projectId, "Hero image is cropped");

        // As a server at a public address: GitHub can only show pictures from one.

        ana.DefaultRequestHeaders.Host = PublicHost;
        using (var content = new ByteArrayContent(Png))
        {
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            await ana.PutAsync(new Uri($"/api/annotations/{comment}/screenshot?width=800&height=400", UriKind.Relative), content).ExpectAsync(HttpStatusCode.NoContent);
        }

        await ana.PostJsonAsync($"/api/annotations/{comment}/issues", new { connectionId = tracker.Id }).ExpectAsync(HttpStatusCode.Created);
        var body = JsonDocument.Parse(factory.Outbound.To($"{Repo}/issues").Single(r => r.Request.Method == HttpMethod.Post).Body).RootElement.GetProperty("body").GetString()!;
        var image = Regex.Match(body, @"!\[Screenshot\]\((http://pinmeld.example(/media/[A-Za-z0-9_-]{43}\.png))\)");
        Assert.True(image.Success, body);

        // Anyone can fetch it (a tracker showing it, say), with no sign-in; it can't be run or indexed.
        using var anyone = factory.CreateClient();
        using (var fetched = await anyone.GetAsync(new Uri(image.Groups[2].Value, UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, fetched.StatusCode);
            Assert.Equal("image/png", fetched.Content.Headers.ContentType!.MediaType);
            Assert.Equal(Png, await fetched.Content.ReadAsByteArrayAsync());
            Assert.Equal("nosniff", fetched.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Contains("sandbox", fetched.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        }

        await anyone.GetAsync(new Uri("/media/not-a-token.png", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await anyone.GetAsync(new Uri($"/media/{new string('A', 43)}.png", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        // The comment deleted: the address stops working.
        using (var deleted = await ana.DeleteAsync(new Uri($"/api/annotations/{comment}?version=1", UriKind.Relative)))
        {
            Assert.True(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync());
        }

        await anyone.GetAsync(new Uri(image.Groups[2].Value, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
    }

    /// <summary>A public address to make requests as, where tests need Pinmeld to be reachable from a tracker's servers.</summary>
    private const string PublicHost = "pinmeld.example";

    [Fact]
    public async Task From_a_local_address_screenshots_are_left_out_of_GitHub_issues_and_the_person_is_told()
    {
        var (admin, projectId, ana, _, viewer) = await ProjectAsync();
        using var _a = admin;
        using var _b = ana;
        using var _c = viewer;
        const string Repo = "https://api.github.com/repos/acme/local-shots";
        factory.Outbound.Responders[Repo] = (_, _) => Json(new { has_issues = true, permissions = new { push = true } });
        factory.Outbound.Responders[$"{Repo}/issues"] = (_, _) => Json(new { number = 5, html_url = "https://github.com/acme/local-shots/issues/5" }, HttpStatusCode.Created);
        using var connected = await admin.PostJsonAsync($"/api/projects/{projectId}/issue-trackers", new { kind = "github", token = "ghp", settings = new { owner = "acme", repo = "local-shots" } });
        var tracker = await connected.ReadAsync<TrackerDto>(HttpStatusCode.Created);
        var comment = await CommentAsync(ana, projectId, "Badge overlaps the price");
        using (var content = new ByteArrayContent(Png))
        {
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            await ana.PutAsync(new Uri($"/api/annotations/{comment}/screenshot?width=800&height=400", UriKind.Relative), content).ExpectAsync(HttpStatusCode.NoContent);
        }

        // The test server is at http://localhost, as a developer's own Pinmeld is.
        using var created = await ana.PostJsonAsync($"/api/annotations/{comment}/issues", new { connectionId = tracker.Id });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var notice = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("notice").GetString();

        var body = JsonDocument.Parse(factory.Outbound.To($"{Repo}/issues").Single(r => r.Request.Method == HttpMethod.Post).Body).RootElement.GetProperty("body").GetString()!;
        Assert.DoesNotContain("/media/", body, StringComparison.Ordinal);
        Assert.DoesNotContain("**Screenshot:**", body, StringComparison.Ordinal);
        Assert.Contains("Badge overlaps the price", body, StringComparison.Ordinal);
        Assert.Equal(
            "The screenshot wasn't added to the GitHub issue: this Pinmeld is at localhost, which GitHub can't load pictures from. That works once Pinmeld runs at a public address.",
            notice);
    }

    [Theory]
    [InlineData("http://localhost:8080", true)]
    [InlineData("http://127.0.0.1:5000", true)]
    [InlineData("http://[::1]:8080", true)]
    [InlineData("http://192.168.1.20", true)]
    [InlineData("http://10.0.0.5", true)]
    [InlineData("http://172.20.0.3:8080", true)]
    [InlineData("http://pinmeld", true)]
    [InlineData("https://pinmeld.local", true)]
    [InlineData("https://dev.pinmeld.localhost", true)]
    [InlineData("https://pinmeld.online", false)]
    [InlineData("https://demo.pinmeld.online", false)]
    [InlineData("http://203.0.113.9", false)]
    [InlineData("http://172.32.0.1", false)]
    public void Local_addresses_are_those_a_trackers_servers_cant_reach(string origin, bool local) =>
        Assert.Equal(local, IssueService.IsLocalAddress(origin));

    [Fact]
    public void Azure_DevOps_gets_images_as_img_tags_and_links_as_links()
    {
        var html = Trackers.HtmlFromText("**Screenshot:**\n![Screenshot](https://ink.test/media/abc.png)\n[View](https://ink.test/c/1)");
        Assert.Contains("<img src=\"https://ink.test/media/abc.png\" alt=\"Screenshot\" />", html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://ink.test/c/1\">View</a>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("!<a", html, StringComparison.Ordinal);
    }
}

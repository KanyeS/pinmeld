using System.Net;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record SiteMapCheckDoneDto(DocActorDto By, DateTime At);

public sealed record SiteMapCheckDto(Guid Id, string Route, string Selector, string Kind, string? Label, string Text, int Position, SiteMapCheckDoneDto? Done);

public sealed record SiteMapChecksDto(string StartUrl, bool ResetEachRun, bool CanEdit, Guid? RunId, List<SiteMapCheckDto> Checks);

/// <summary>Checklists kept on a site map's elements, ticked by hand per run or for good.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class SiteMapCheckTests(PinmeldApiFactory factory)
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

    private static async Task<Guid> RunAsync(HttpClient client, Guid mapId)
    {
        using var started = await client.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs", new { startUrl = Site + "/" });
        var run = await started.ReadAsync<SiteMapRunDto>(HttpStatusCode.Created);
        await client.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{run.Id}/finish", new { status = "done" }).ExpectAsync(HttpStatusCode.OK);
        return run.Id;
    }

    private static async Task<SiteMapChecksDto> ChecksAsync(HttpClient client, Guid mapId, Guid? runId = null)
    {
        using var response = await client.GetAsync(new Uri($"/api/docs/{mapId}/sitemap/checks{(runId is null ? "" : $"?runId={runId}")}", UriKind.Relative));
        return await response.ReadAsync<SiteMapChecksDto>();
    }

    private static async Task<List<SiteMapCheckDto>> AddAsync(HttpClient client, Guid mapId, params string[] texts)
    {
        using var response = await client.PostJsonAsync($"/api/docs/{mapId}/sitemap/checks",
            new { route = "/checkout", selector = "#email", kind = "field", label = "Email (email)", texts });
        return await response.ReadAsync<List<SiteMapCheckDto>>(HttpStatusCode.Created);
    }

    private static Task TickAsync(HttpClient client, Guid mapId, Guid checkId, bool done, Guid? runId = null, HttpStatusCode expected = HttpStatusCode.OK) =>
        client.PutJsonAsync($"/api/docs/{mapId}/sitemap/checks/{checkId}/done", new { done, runId }).ExpectAsync(expected);

    [Fact]
    public async Task Items_are_added_to_an_element_in_order_and_ticks_reset_with_each_run()
    {
        var (ana, viewer, mapId) = await MapAsync();
        var first = await RunAsync(ana, mapId);
        var added = await AddAsync(ana, mapId, "Has a visible label", "The error is read out");
        Assert.Equal([0, 1], added.Select(c => c.Position));
        Assert.All(added, c => Assert.Equal("field", c.Kind));

        await TickAsync(ana, mapId, added[0].Id, true);
        var checks = await ChecksAsync(viewer, mapId);
        Assert.True(checks.ResetEachRun);
        Assert.False(checks.CanEdit);
        Assert.Equal(first, checks.RunId);
        Assert.Equal(Site + "/", checks.StartUrl);
        Assert.NotNull(checks.Checks.Single(c => c.Id == added[0].Id).Done);
        Assert.Null(checks.Checks.Single(c => c.Id == added[1].Id).Done);

        // A new run starts with nothing ticked; the old run keeps its tick.
        var second = await RunAsync(ana, mapId);
        Assert.All((await ChecksAsync(ana, mapId)).Checks, c => Assert.Null(c.Done));
        Assert.Equal(second, (await ChecksAsync(ana, mapId)).RunId);
        Assert.NotNull((await ChecksAsync(ana, mapId, first)).Checks.Single(c => c.Id == added[0].Id).Done);

        await TickAsync(ana, mapId, added[0].Id, false, first);
        Assert.Null((await ChecksAsync(ana, mapId, first)).Checks.Single(c => c.Id == added[0].Id).Done);
    }

    [Fact]
    public async Task Ticks_can_be_kept_for_good()
    {
        var (ana, _, mapId) = await MapAsync();
        await RunAsync(ana, mapId);
        var check = (await AddAsync(ana, mapId, "Can be reached with Tab"))[0];

        using (var set = await ana.PutJsonAsync($"/api/docs/{mapId}/sitemap/check-settings", new { resetEachRun = false }))
        {
            var settings = await set.ReadAsync<SiteMapChecksDto>();
            Assert.False(settings.ResetEachRun);
            Assert.Null(settings.RunId);
        }

        await TickAsync(ana, mapId, check.Id, true);
        await RunAsync(ana, mapId);
        Assert.NotNull((await ChecksAsync(ana, mapId)).Checks.Single().Done);
    }

    [Fact]
    public async Task Viewers_only_look_and_items_can_be_changed_and_removed()
    {
        var (ana, viewer, mapId) = await MapAsync();
        await RunAsync(ana, mapId);
        var check = (await AddAsync(ana, mapId, "Has a visible label"))[0];

        await viewer.PostJsonAsync($"/api/docs/{mapId}/sitemap/checks", new { route = "/", selector = "h1", texts = new[] { "x" } })
            .ExpectAsync(HttpStatusCode.Forbidden);
        await TickAsync(viewer, mapId, check.Id, true, expected: HttpStatusCode.Forbidden);

        using (var changed = await ana.PatchJsonAsync($"/api/docs/{mapId}/sitemap/checks/{check.Id}", new { text = "Label says what to type" }))
        {
            Assert.Equal("Label says what to type", (await changed.ReadAsync<SiteMapCheckDto>()).Text);
        }

        await ana.DeleteAsync(new Uri($"/api/docs/{mapId}/sitemap/checks/{check.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NoContent);
        Assert.Empty((await ChecksAsync(ana, mapId)).Checks);
    }

    [Fact]
    public async Task Bad_items_are_refused()
    {
        var (ana, _, mapId) = await MapAsync();
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/checks", new { route = "/", selector = "", texts = new[] { "x" } })
            .ExpectAsync(HttpStatusCode.BadRequest);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/checks", new { route = "/", selector = "h1", texts = Array.Empty<string>() })
            .ExpectAsync(HttpStatusCode.BadRequest);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/checks", new { route = "/", selector = "h1", kind = "spaceship", texts = new[] { "x" } })
            .ExpectAsync(HttpStatusCode.BadRequest);
        await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/checks", new { route = "/", selector = "h1", texts = Enumerable.Repeat("x", 41).ToArray() })
            .ExpectAsync(HttpStatusCode.BadRequest);

        // A page's own checklist is on body.
        using var page = await ana.PostJsonAsync($"/api/docs/{mapId}/sitemap/checks", new { route = "/", selector = "body", texts = new[] { "Zooms to 400% without losing content" } });
        Assert.Equal("page", (await page.ReadAsync<List<SiteMapCheckDto>>(HttpStatusCode.Created)).Single().Kind);
    }

    [Fact]
    public async Task Ticks_wait_for_a_run_when_they_reset_each_run()
    {
        var (ana, _, mapId) = await MapAsync();
        var check = (await AddAsync(ana, mapId, "Has a visible label"))[0];
        await TickAsync(ana, mapId, check.Id, true, expected: HttpStatusCode.Conflict);
    }
}

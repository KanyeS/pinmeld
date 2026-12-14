using System.Net;
using System.Text.Json;
using Pinmeld.Tests.Features;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Mcp;

/// <summary>
/// Site maps through MCP: an assistant reads what a run found (and what changed since the run before) and one page in full,
/// as anyone who can see the map; only the organisation's Admins and Owners can have it run on the server's crawler.
/// </summary>
public sealed partial class McpTests
{
    private const string MapSite = "https://shop.example.com";

    private static object MapPage(string path, int depth, int status = 200, params object[] links) => new
    {
        url = MapSite + path, route = path.StartsWith("/product/", StringComparison.Ordinal) ? "/product/:slug" : path, status, title = path, depth, links,
    };

    private static object MapLink(string path, params string[] opens) => new
    {
        url = MapSite + path, route = path.StartsWith("/product/", StringComparison.Ordinal) ? "/product/:slug" : path, text = path, opens = opens.Select(o => MapSite + o).ToArray(),
    };

    private static async Task MapRunAsync(HttpClient client, Guid mapId, params object[] pages)
    {
        using var started = await client.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs", new { startUrl = MapSite + "/" });
        var runId = (await started.ReadAsync<SiteMapRunDto>(HttpStatusCode.Created)).Id;
        await client.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{runId}/pages", new { pages }).ExpectAsync(HttpStatusCode.OK);
        await client.PostJsonAsync($"/api/docs/{mapId}/sitemap/runs/{runId}/finish", new { status = "done" }).ExpectAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task An_assistant_reads_a_site_maps_run_and_its_pages_and_only_Admins_have_it_run()
    {
        var (admin, orgId, commenter) = await MemberAsync("Commenter");
        using var created = await admin.PostJsonAsync($"/api/orgs/{orgId}/docs", new { title = "Shop map", kind = "sitemap" });
        var mapId = (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;

        // Before: the basket works and there's no search. After: search came, the basket broke.
        await MapRunAsync(admin, mapId,
            MapPage("/", 0, 200, MapLink("/basket"), MapLink("/product/boot")),
            MapPage("/basket", 1),
            MapPage("/product/boot", 1));
        await MapRunAsync(admin, mapId,
            MapPage("/", 0, 200, MapLink("/basket"), MapLink("/product/boot", "/product/boot?colour=red"), MapLink("/search")),
            MapPage("/basket", 1, 500),
            MapPage("/product/boot", 1),
            MapPage("/search", 1));

        await using var asCommenter = await ConnectAsync((await SignInAppAsync(commenter)).AccessToken);
        using var map = JsonDocument.Parse(Text(await asCommenter.CallToolAsync("read_site_map", new Dictionary<string, object?> { ["mapId"] = mapId })));
        var root = map.RootElement;
        Assert.Equal(2, root.GetProperty("runs").GetArrayLength());
        var runId = root.GetProperty("run").GetProperty("id").GetGuid();
        Assert.Equal(root.GetProperty("runs")[0].GetProperty("id").GetGuid(), runId); // the latest
        var routes = root.GetProperty("routes").EnumerateArray().Select(r => r.GetProperty("route").GetString()).ToList();
        Assert.Equal(["/", "/basket", "/product/:slug", "/search"], routes);
        Assert.Contains("/search", root.GetProperty("routes")[0].GetProperty("linksTo").EnumerateArray().Select(l => l.GetString()));
        Assert.Contains(root.GetProperty("findings").EnumerateArray(), f => f.GetProperty("kind").GetString() == "broken" && f.GetProperty("url").GetString() == MapSite + "/basket");

        var changes = root.GetProperty("changes");
        Assert.Equal(["/search"], changes.GetProperty("routesAdded").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(MapSite + "/basket", changes.GetProperty("newlyBroken")[0].GetProperty("url").GetString());
        Assert.Contains(changes.GetProperty("newFindings").EnumerateArray(), f => f.GetProperty("kind").GetString() == "broken");

        // One page in full, even asked for at an address with a query, with the addresses links reached it at.
        using var page = JsonDocument.Parse(Text(await asCommenter.CallToolAsync("read_site_map_page", new Dictionary<string, object?>
        {
            ["mapId"] = mapId, ["runId"] = runId, ["url"] = MapSite + "/product/boot?colour=red",
        })));
        Assert.Equal(MapSite + "/product/boot", page.RootElement.GetProperty("url").GetString());
        Assert.Equal([MapSite + "/product/boot?colour=red"], page.RootElement.GetProperty("foundAt").EnumerateArray().Select(a => a.GetString()));
        var missing = await asCommenter.CallToolAsync("read_site_map_page", new Dictionary<string, object?> { ["mapId"] = mapId, ["runId"] = runId, ["url"] = MapSite + "/nowhere" });
        Assert.True(missing.IsError);

        // Running is for Admins and Owners.
        var refused = await asCommenter.CallToolAsync("run_site_map", new Dictionary<string, object?> { ["mapId"] = mapId });
        Assert.True(refused.IsError);
        Assert.Contains("Admins and Owners", Text(refused), StringComparison.Ordinal);

        await using var asAdmin = await ConnectAsync((await SignInAppAsync(admin)).AccessToken);
        using var queued = JsonDocument.Parse(Text(await asAdmin.CallToolAsync("run_site_map", new Dictionary<string, object?> { ["mapId"] = mapId, ["maxPages"] = 20 })));
        Assert.Equal("queued", queued.RootElement.GetProperty("status").GetString());
        Assert.Equal(20, queued.RootElement.GetProperty("maxPages").GetInt32());
        var again = await asAdmin.CallToolAsync("run_site_map", new Dictionary<string, object?> { ["mapId"] = mapId });
        Assert.True(again.IsError); // one run at a time

        admin.Dispose();
        commenter.Dispose();
    }

    [Fact]
    public async Task An_assistant_goes_through_a_site_maps_checklists_and_Viewers_only_read_them()
    {
        var (admin, orgId, viewer) = await MemberAsync("Viewer");
        using var created = await admin.PostJsonAsync($"/api/orgs/{orgId}/docs", new { title = "Shop map", kind = "sitemap" });
        var mapId = (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;
        await MapRunAsync(admin, mapId, new
        {
            url = MapSite + "/sign-in", route = "/sign-in", status = 200, title = "Sign in", depth = 0,
            skeleton = new
            {
                w = 1280, h = 800, issues = Array.Empty<string>(),
                blocks = new object[]
                {
                    new { k = "form", r = new[] { 0, 0, 400, 300 }, s = "form#sign-in" },
                    new { k = "field", r = new[] { 10, 10, 300, 40 }, t = "Email (email)", s = "input#email" },
                    new { k = "link", r = new[] { 10, 260, 100, 20 }, t = "Forgot it?", s = "form#sign-in > a" },
                },
            },
        });

        await using var asAdmin = await ConnectAsync((await SignInAppAsync(admin)).AccessToken);
        using (var empty = JsonDocument.Parse(Text(await asAdmin.CallToolAsync("read_site_map_checklists", new Dictionary<string, object?> { ["mapId"] = mapId }))))
        {
            Assert.Equal(0, empty.RootElement.GetProperty("total").GetInt32());
        }

        // Every element, to choose one: links have selectors too.
        Guid runId;
        using (var map = JsonDocument.Parse(Text(await asAdmin.CallToolAsync("read_site_map", new Dictionary<string, object?> { ["mapId"] = mapId }))))
        {
            runId = map.RootElement.GetProperty("run").GetProperty("id").GetGuid();
        }
        using (var page = JsonDocument.Parse(Text(await asAdmin.CallToolAsync("read_site_map_page", new Dictionary<string, object?>
        {
            ["mapId"] = mapId, ["runId"] = runId, ["url"] = MapSite + "/sign-in", ["allElements"] = true,
        }))))
        {
            var selectors = page.RootElement.GetProperty("structure").GetProperty("elements").EnumerateArray().Select(e => e.GetProperty("selector").GetString());
            Assert.Equal(["form#sign-in", "input#email", "form#sign-in > a"], selectors);
        }

        using var added = JsonDocument.Parse(Text(await asAdmin.CallToolAsync("add_site_map_checks", new Dictionary<string, object?>
        {
            ["mapId"] = mapId, ["route"] = "/sign-in", ["selector"] = "input#email", ["kind"] = "field", ["label"] = "Email (email)",
            ["texts"] = new[] { "The error is read out", "Autocomplete fills it in" },
        })));
        var first = added.RootElement.GetProperty("added")[0].GetProperty("id").GetGuid();
        var second = added.RootElement.GetProperty("added")[1].GetProperty("id").GetGuid();

        using (var ticked = JsonDocument.Parse(Text(await asAdmin.CallToolAsync("update_site_map_check", new Dictionary<string, object?>
        {
            ["mapId"] = mapId, ["checkId"] = first, ["done"] = true,
        }))))
        {
            Assert.True(ticked.RootElement.GetProperty("ticked").GetBoolean());
        }

        await asAdmin.CallToolAsync("update_site_map_check", new Dictionary<string, object?> { ["mapId"] = mapId, ["checkId"] = second, ["text"] = "Autocomplete fills in the email" });

        // What's still open, with a page to open it on.
        using (var open = JsonDocument.Parse(Text(await asAdmin.CallToolAsync("read_site_map_checklists", new Dictionary<string, object?>
        {
            ["mapId"] = mapId, ["openOnly"] = true,
        }))))
        {
            var element = Assert.Single(open.RootElement.GetProperty("elements").EnumerateArray());
            Assert.Equal(MapSite + "/sign-in", element.GetProperty("page").GetString());
            Assert.Equal("input#email", element.GetProperty("selector").GetString());
            Assert.Equal(1, element.GetProperty("ticked").GetInt32());
            Assert.Equal("Autocomplete fills in the email", Assert.Single(element.GetProperty("items").EnumerateArray()).GetProperty("text").GetString());
        }

        // The page shows its checklists too.
        using (var page = JsonDocument.Parse(Text(await asAdmin.CallToolAsync("read_site_map_page", new Dictionary<string, object?>
        {
            ["mapId"] = mapId, ["runId"] = runId, ["url"] = MapSite + "/sign-in",
        }))))
        {
            var list = Assert.Single(page.RootElement.GetProperty("checklists").EnumerateArray());
            Assert.True(list.GetProperty("onThisPage").GetBoolean());
            Assert.Equal(2, list.GetProperty("items").GetArrayLength());
        }

        // Viewers read them but don't change them.
        await using var asViewer = await ConnectAsync((await SignInAppAsync(viewer)).AccessToken);
        using (var read = JsonDocument.Parse(Text(await asViewer.CallToolAsync("read_site_map_checklists", new Dictionary<string, object?> { ["mapId"] = mapId }))))
        {
            Assert.False(read.RootElement.GetProperty("canEdit").GetBoolean());
            Assert.Equal(2, read.RootElement.GetProperty("total").GetInt32());
        }

        Assert.True((await asViewer.CallToolAsync("update_site_map_check", new Dictionary<string, object?> { ["mapId"] = mapId, ["checkId"] = second, ["done"] = true })).IsError);

        var removed = await asAdmin.CallToolAsync("remove_site_map_check", new Dictionary<string, object?> { ["mapId"] = mapId, ["checkId"] = second });
        Assert.NotEqual(true, removed.IsError);
        Assert.True((await asAdmin.CallToolAsync("update_site_map_check", new Dictionary<string, object?> { ["mapId"] = mapId, ["checkId"] = first })).IsError);

        admin.Dispose();
        viewer.Dispose();
    }
}

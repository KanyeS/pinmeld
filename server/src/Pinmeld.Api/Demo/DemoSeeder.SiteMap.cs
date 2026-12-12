using System.Text.Json;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Domain.Docs;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Demo;

/// <summary>
/// The sample site map: the practice shop on pinmeld.online (/try/shop/), as the server's crawler mapped it
/// (Demo/Samples/sitemap-shop.json, a real crawl of the site's build). Visitors can't map sites in the demo, so this shows
/// what a run finds: routes and slugs, links with a query, a broken link, accessibility problems, and the account pages
/// behind the shop's practice sign-in (the map signs in with the practice account's form and one-time code). An earlier
/// run, from before the shop had search and while its basket was broken, gives the Changes tab something to compare.
/// The map's verification token is fixed, and published in the site's /.well-known/pinmeld.txt
/// (client/apps/site/public/.well-known/pinmeld.txt), so it survives the daily reset and the server can run it for real.
/// </summary>
internal sealed partial class DemoSeeder
{
    public const string ShopMapTitle = "Practice shop site map";
    private const string ShopStart = "https://pinmeld.online/try/shop/";

    /// <summary>Published at https://pinmeld.online/.well-known/pinmeld.txt: change both together.</summary>
    public const string ShopVerifyToken = "9e7a3ca8337eb73e850cc98eb0f53ab6";

    private sealed record SampleRun(List<string> Groups, List<SiteMapPageRequest> Pages);

    private async Task AddShopMapAsync(DateTime now, CancellationToken ct)
    {
        await using var json = OpenSample("sitemap-shop.json");
        var sample = await JsonSerializer.DeserializeAsync<SampleRun>(json, JsonSerializerOptions.Web, ct)
            ?? throw new InvalidOperationException("The demo's sample site map is empty.");
        var doc = AddDoc(DemoPolicy.ProductId, "", ShopMapTitle, now, "", DocKinds.SiteMap, icon: "map", color: "#ea580c");
        // Categories and help topics are only three pages each, too few to tell they're slugs: the map's rules say so.
        SiteMapRouteRule[] rules = [new("/try/shop/category", true), new("/try/shop/help", true)];
        db.SiteMaps.Add(new SiteMap
        {
            DocId = doc.Id, OrganizationId = DemoPolicy.OrganizationId, StartUrl = ShopStart,
            RouteRules = JsonSerializer.Serialize(rules, JsonSerializerOptions.Web),
            VerifyToken = ShopVerifyToken,
            // The shop's practice account (its details are on its sign-in page, and in client/apps/site/src/shop/catalog.ts).
            LoginKind = SiteMapLoginKinds.Form,
            LoginUrl = ShopStart + "account/sign-in/",
            LoginUsername = "practice@pinmeld.online",
            LoginPassword = siteMapSecrets.Protect("trailhead-practice"),
            LoginTotp = siteMapSecrets.Protect("TRAILHEAD234PRAC"),
        });
        await db.SaveChangesAsync(ct);

        await AddShopRunAsync(doc.Id, Earlier(sample.Pages), sample.Groups, now.AddDays(-2), ct);
        await AddShopRunAsync(doc.Id, sample.Pages, sample.Groups, now.AddHours(-3), ct);
    }

    /// <summary>The shop two days before: no search page yet, and the basket answering with a server error.</summary>
    private static List<SiteMapPageRequest> Earlier(List<SiteMapPageRequest> pages)
    {
        static bool IsSearch(string url) => url.Contains("/try/shop/search/", StringComparison.Ordinal);
        return
        [
            .. pages.Where(p => !IsSearch(p.Url)).Select(p => p.Url.EndsWith("/try/shop/basket/", StringComparison.Ordinal)
                ? p with { Status = 500, Title = "Server error", Links = [], Clickables = [], Skeleton = null, Axe = null, Timing = null }
                : p with { Links = p.Links?.Where(l => !IsSearch(l.Url)).ToList() }),
        ];
    }

    /// <summary>A finished run of the shop, stored as the crawler's would be, dated <paramref name="startedAt"/>.</summary>
    private async Task AddShopRunAsync(Guid docId, List<SiteMapPageRequest> pages, List<string> groups, DateTime startedAt, CancellationToken ct)
    {
        var run = new SiteMapRun
        {
            DocId = docId, StartUrl = ShopStart, MaxPages = 200, StartedByUserId = Team, StartedAt = startedAt, OnServer = true, ClaimedAt = startedAt,
        };
        db.SiteMapRuns.Add(run);
        await db.SaveChangesAsync(ct);

        foreach (var batch in pages.Chunk(SiteMapEndpoints.MaxPagesPerBatch))
        {
            if (await SiteMapEndpoints.StorePagesAsync(run, new SiteMapPagesRequest(batch, groups), db, clock, ct) is not null)
            {
                throw new InvalidOperationException("The demo's sample site map has pages the server refuses.");
            }
        }

        if (await SiteMapEndpoints.FinishRunAsync(run, new FinishSiteMapRunRequest(SiteMapRunStatuses.Done, Groups: groups), Team, db, indexer, clock, ct) is not null)
        {
            throw new InvalidOperationException("The demo's sample site map run couldn't be finished.");
        }

        // Dated as if it ran then, over a couple of minutes.
        var finishedAt = startedAt.AddMinutes(2);
        await db.SiteMapRuns.Where(r => r.Id == run.Id).ExecuteUpdateAsync(u => u.SetProperty(r => r.FinishedAt, finishedAt), ct);
        await db.SiteMapPages.Where(p => p.RunId == run.Id).ExecuteUpdateAsync(u => u.SetProperty(p => p.CrawledAt, startedAt.AddMinutes(1)), ct);
    }
}

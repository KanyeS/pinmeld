using Pinmeld.Api.Access;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.SiteMaps;

/// <param name="Selectors">
/// CSS selectors of buttons that close the site's own pop-ups (a consent box's Accept, a newsletter box's close), replacing
/// the map's list. Before reading each page, the crawl clicks the first visible match of each.
/// </param>
public sealed record SetSiteMapDismissRequest(IReadOnlyList<string> Selectors);

/// <summary>
/// A site's pop-ups that come up on every page: the map names the button that closes each, and both crawls (the extension's
/// and the server's) click it before reading the page, so the pop-up isn't read, checked and counted on every page.
/// </summary>
internal static class SiteMapPopups
{
    public static void Map(RouteGroupBuilder maps) =>
        maps.MapPut("/dismiss", SetAsync).Produces<SetSiteMapDismissRequest>()
            .WithSummary("Set the pop-up buttons the map's runs click before reading each page (Commenter and above)");

    private static async Task<IResult> SetAsync(
        Guid docId, SetSiteMapDismissRequest request, AccessService access, PinmeldDbContext db, Demo.DemoPolicy demo, HttpContext http, CancellationToken ct)
    {
        var (_, denied) = await SiteMapEndpoints.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (demo.Enabled && await Demo.DemoCaller.LimitedUserAsync(http, db, ct) is not null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "The demo's maps can't be changed.");
        }

        var list = (request.Selectors ?? []).Select(s => (s ?? "").Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (list.Count > SiteMap.MaxDismissSelectors || list.Any(s => s.Length > SiteMap.MaxDismissSelectorLength))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: $"A map clicks at most {SiteMap.MaxDismissSelectors} pop-up buttons, each selector at most {SiteMap.MaxDismissSelectorLength} characters.");
        }

        var map = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        map.DismissSelectors = System.Text.Json.JsonSerializer.Serialize(list);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new SetSiteMapDismissRequest(list));
    }
}

using System.Text.Json;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.DataSources.Adapters;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.DataSources;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.DataSources;

public sealed record SearchQueryRow(string Query, double? Clicks, double? Impressions, double? Ctr, double? Position);

/// <param name="Source">The data source the numbers came from.</param>
/// <param name="Ctr">Click-through rate, in percent.</param>
/// <param name="Queries">The searches it was clicked from most.</param>
public sealed record SiteMapSearchResponse(
    string Source, DateTime From, DateTime To, double? Clicks, double? Impressions, double? Ctr, double? Position, IReadOnlyList<SearchQueryRow> Queries);

/// <summary>
/// Google search numbers for a site map's page: from a Google source shared with the map's space whose Search Console
/// property covers the page. Asked through <see cref="MetricQueryService"/>, so answers are kept and counted like charts'.
/// </summary>
internal static class SiteMapSearchEndpoints
{
    public static IEndpointRouteBuilder MapSiteMapSearchEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/docs/{docId:guid}/sitemap/search", SearchAsync).WithTags("Site maps").RequireAuthorization()
            .Produces<SiteMapSearchResponse>()
            .WithSummary("A page's Google search numbers over the last 28 days (?url=), from a Search Console property shared with the map's space; 404 without one");
        return app;
    }

    private static async Task<IResult> SearchAsync(
        Guid docId, string? url, AccessService access, PinmeldDbContext db, MetricQueryService queries, FeatureSwitches features, CancellationToken ct)
    {
        if (!await features.IsEnabledAsync(Feature.DataSources, ct))
        {
            return TypedResults.NotFound();
        }

        var (_, denied) = await SiteMapEndpoints.MapAsync(docId, Permission.View, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var page) || page.Scheme is not ("http" or "https"))
        {
            return DataSourceEndpoints.Invalid("url", "Give the page's address.");
        }

        var doc = await db.Docs.AsNoTracking().Where(d => d.Id == docId).Select(d => new { d.OrganizationId, d.ProjectId }).SingleAsync(ct);
        var sources = await db.DataSources.AsNoTracking()
            .Where(s => s.OrganizationId == doc.OrganizationId && s.Kind == DataSourceKinds.Google
                && db.DataSourceShares.Any(x => x.DataSourceId == s.Id && x.ProjectId == doc.ProjectId))
            .OrderBy(s => s.CreatedAt).ToListAsync(ct);
        var source = sources.FirstOrDefault(s =>
            JsonSerializer.Deserialize<Dictionary<string, string>>(s.SettingsJson)?.GetValueOrDefault("searchConsoleSite") is { Length: > 0 } site
            && GoogleAdapter.Covers(site, page));
        if (source is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "No Search Console property shared with this space covers this site.");
        }

        var range = TimeRange.Last("28d", queries.Now)!;
        var filter = new { dimension = "page", match = "exact", value = page.AbsoluteUri };
        string[] metrics = ["clicks", "impressions", "ctr", "position"];
        try
        {
            var totals = await queries.QueryAsync(source, JsonSerializer.SerializeToElement(new { api = "searchconsole", metrics, over = "total", filter }), range, ct);
            var top = await queries.QueryAsync(source,
                JsonSerializer.SerializeToElement(new { api = "searchconsole", metrics, over = "total", breakdown = "query", filter, limit = 10 }), range, ct);
            var row = totals.Result.Rows.Count > 0 ? totals.Result.Rows[0] : [null, null, null, null];
            return TypedResults.Ok(new SiteMapSearchResponse(source.Name, range.From, range.To,
                Num(row[0]), Num(row[1]), Num(row[2]), Num(row[3]),
                [.. top.Result.Rows.Select(r => new SearchQueryRow(r[0] as string ?? "", Num(r[1]), Num(r[2]), Num(r[3]), Num(r[4])))]));
        }
        catch (DataSourceException ex)
        {
            return DataSourceEndpoints.SourceFailed(ex);
        }
    }

    private static double? Num(object? value) => value as double?;
}

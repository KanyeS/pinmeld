using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Demo;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.DataSources;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.DataSources;

/// <summary>
/// The data sources a person can make charts from, and what's in them.
/// </summary>
internal static class UsableDataSources
{
    internal static async Task<IResult> ListAsync(Guid orgId, Guid? projectId, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), projectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var sources = await db.DataSources.AsNoTracking()
            .Where(s => s.OrganizationId == orgId && db.DataSourceShares.Any(x => x.DataSourceId == s.Id && x.ProjectId == projectId))
            .OrderBy(s => s.Name).ToListAsync(ct);
        return TypedResults.Ok(sources.Where(s => queries.Adapter(s.Kind) is not null).Select(s =>
        {
            var adapter = queries.Adapter(s.Kind)!;
            return new UsableDataSourceResponse(s.Id, s.Kind, adapter.DisplayName, s.Name, adapter.RawQueryNeedsAdmin);
        }).ToList());
    }

    internal static async Task<IResult> CatalogAsync(
        Guid orgId, Guid id, Guid? projectId, string? search, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (await FindAsync(db, orgId, projectId, id, ct) is not { } source)
        {
            return TypedResults.NotFound();
        }

        try
        {
            var catalog = await queries.DescribeAsync(source, search, ct);
            return TypedResults.Ok(new CatalogResponse(catalog.Entries, catalog.Truncated));
        }
        catch (DataSourceException ex)
        {
            return SourceFailed(ex);
        }
    }

    /* ------------------------------------------------------------------ shared */

    /// <summary>A source of the organisation that's shared with the space, or null.</summary>
    public static Task<DataSource?> FindAsync(PinmeldDbContext db, Guid orgId, Guid? projectId, Guid sourceId, CancellationToken ct) =>
        db.DataSources.AsNoTracking().SingleOrDefaultAsync(
            s => s.Id == sourceId && s.OrganizationId == orgId && db.DataSourceShares.Any(x => x.DataSourceId == s.Id && x.ProjectId == projectId), ct);

    public static IResult SourceFailed(DataSourceException ex) =>
        TypedResults.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: ex.Message);
}

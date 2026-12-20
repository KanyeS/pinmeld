using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Demo;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.DataSources;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.DataSources;

/// <summary>
/// Reading charts, and running their queries.
/// </summary>
internal static class MetricQueries
{
    /// <summary>The most marks a chart shows; the latest are kept.</summary>
    private const int MaxMarkers = 200;

    internal static async Task<IResult> ListAsync(Guid orgId, Guid? projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), projectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var rows = await (from m in db.Metrics.AsNoTracking()
                          join s in db.DataSources.AsNoTracking() on m.DataSourceId equals s.Id
                          where m.OrganizationId == orgId && m.ProjectId == projectId
                          orderby m.Name
                          select new { Metric = m, Source = s }).ToListAsync(ct);
        var canEdit = check.Role.Grants(Permission.Comment);
        return TypedResults.Ok(rows.Select(r => ToResponse(r.Metric, r.Source, canEdit)).ToList());
    }

    internal static async Task<IResult> PreviewAsync(
        Guid orgId, PreviewMetricRequest request, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (await UsableDataSources.FindAsync(db, orgId, request.ProjectId, request.DataSourceId, ct) is not { } source)
        {
            return DataSourceEndpoints.Invalid("dataSourceId", "Choose a data source shared with this space.");
        }

        if (await RawQueryRefusedAsync(source, request.Query, orgId, access, queries, ct) is { } refused)
        {
            return refused;
        }

        return await RunAsync(source, request.Query, request.Range, request.From, request.To, "7d", queries, ct);
    }

    internal static async Task<IResult> GetAsync(Guid id, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var found = await FindAsync(id, Permission.View, access, db, ct);
        return found.Metric is { } metric ? TypedResults.Ok(ToResponse(metric, found.Source!, found.CanEdit)) : found.Denied!;
    }

    internal static async Task<IResult> QueryAsync(Guid id, RangeRequest request, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var found = await FindAsync(id, Permission.View, access, db, ct);
        if (found.Metric is not { } metric)
        {
            return found.Denied!;
        }

        if (!await SharedAsync(db, metric, ct))
        {
            return NotShared();
        }

        if (Range(request.Range, request.From, request.To, metric.DefaultRange, queries.Now) is not { } range)
        {
            return BadRange();
        }

        try
        {
            return TypedResults.Ok(ToResponse(await RunMetricAsync(db, metric, found.Source!, range, queries, ct)));
        }
        catch (DataSourceException ex)
        {
            return UsableDataSources.SourceFailed(ex);
        }
    }

    /// <summary>A saved metric's numbers, with the marks of its marker layer (releases, deploys) if it has one.</summary>
    internal static async Task<QueryOutcome> RunMetricAsync(
        PinmeldDbContext db, Metric metric, DataSource source, TimeRange range, MetricQueryService queries, CancellationToken ct)
    {
        var outcome = await queries.QueryAsync(source, JsonDocument.Parse(metric.QueryJson).RootElement, range, ct);
        var markers = await MarkersAsync(db, metric, range, queries, ct);
        if (markers.Count == 0)
        {
            return outcome;
        }

        var all = outcome.Result.Markers.Concat(markers).DistinctBy(m => (m.Time, m.Label)).OrderBy(m => m.Time).TakeLast(MaxMarkers).ToList();
        return outcome with { Result = outcome.Result with { Markers = all } };
    }

    /// <summary>
    /// The marks from the source a metric's view names as its marker layer (<c>{"markers":{"dataSourceId":…,"query":{…}}}</c>),
    /// if it's shared with the metric's space. A layer that fails leaves the chart without marks rather than failing it.
    /// </summary>
    private static async Task<IReadOnlyList<ResultMarker>> MarkersAsync(PinmeldDbContext db, Metric metric, TimeRange range, MetricQueryService queries, CancellationToken ct)
    {
        using var view = JsonDocument.Parse(metric.ViewJson);
        if (!view.RootElement.TryGetProperty("markers", out var layer) || layer.ValueKind != JsonValueKind.Object
            || !layer.TryGetProperty("dataSourceId", out var idValue) || !idValue.TryGetGuid(out var sourceId)
            || !layer.TryGetProperty("query", out var query))
        {
            return [];
        }

        var source = await db.DataSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sourceId && s.OrganizationId == metric.OrganizationId, ct);
        if (source is null || !await db.DataSourceShares.AnyAsync(s => s.DataSourceId == sourceId && s.ProjectId == metric.ProjectId, ct))
        {
            return [];
        }

        try
        {
            return (await queries.QueryAsync(source, query.Clone(), range, ct)).Result.Markers;
        }
        catch (DataSourceException)
        {
            return [];
        }
    }

    /* ------------------------------------------------------------------ shared */

    internal sealed record Found(Metric? Metric, DataSource? Source, bool CanEdit, IResult? Denied);

    /// <summary>The metric and its source, if the caller has <paramref name="permission"/> in its space.</summary>
    internal static async Task<Found> FindAsync(Guid id, Permission permission, AccessService access, PinmeldDbContext db, CancellationToken ct, bool tracked = false)
    {
        var metric = await (tracked ? db.Metrics : db.Metrics.AsNoTracking()).SingleOrDefaultAsync(m => m.Id == id, ct);
        if (metric is null)
        {
            return new Found(null, null, false, TypedResults.NotFound());
        }

        var check = await access.CheckSpaceAsync(metric.OrganizationId.AsOrganization(), metric.ProjectId.AsProduct(), permission, ct);
        if (!check.IsAllowed)
        {
            return new Found(null, null, false, check.Denied);
        }

        var source = await db.DataSources.AsNoTracking().SingleAsync(s => s.Id == metric.DataSourceId, ct);
        return new Found(metric, source, check.Role.Grants(Permission.Comment), null);
    }

    internal static Task<bool> SharedAsync(PinmeldDbContext db, Metric metric, CancellationToken ct) =>
        db.DataSourceShares.AnyAsync(s => s.DataSourceId == metric.DataSourceId && s.ProjectId == metric.ProjectId, ct);

    internal static IResult NotShared() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Its data source isn't shared with this space any more. An organisation Admin can share it again.");

    internal static IResult BadRange() =>
        DataSourceEndpoints.Invalid("range", $"Choose a range like {string.Join(", ", TimeRange.Named)}, or from and to at most {TimeRange.Longest.Days} days apart.");

    internal static TimeRange? Range(string? name, DateTime? from, DateTime? to, string fallback, DateTime now) =>
        from is { } f && to is { } t ? TimeRange.Between(f, t) : TimeRange.Last(name ?? fallback, now);

    private static async Task<IResult> RunAsync(
        DataSource source, JsonElement query, string? name, DateTime? from, DateTime? to, string fallback, MetricQueryService queries, CancellationToken ct)
    {
        if (Range(name, from, to, fallback, queries.Now) is not { } range)
        {
            return BadRange();
        }

        try
        {
            return TypedResults.Ok(ToResponse(await queries.QueryAsync(source, query, range, ct)));
        }
        catch (DataSourceException ex)
        {
            return UsableDataSources.SourceFailed(ex);
        }
    }

    /// <summary>Hand-written queries for kinds where they could do more than read (SQL, DAX) are for organisation Admins only.</summary>
    /// <summary>A 403 if the query is one only organisation Admins write (SQL, DAX, or Grafana reaching such a source) and you aren't one.</summary>
    internal static async Task<IResult?> RawQueryRefusedAsync(
        DataSource source, JsonElement query, Guid orgId, AccessService access, MetricQueryService queries, CancellationToken ct)
    {
        bool needsAdmin;
        try
        {
            needsAdmin = await queries.NeedsAdminAsync(source, query, ct);
        }
        catch (DataSourceException ex)
        {
            return UsableDataSources.SourceFailed(ex);
        }

        if (!needsAdmin)
        {
            return null;
        }

        var admin = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        return admin.IsAllowed ? null : TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only organisation Admins write queries for this data source.");
    }

    internal static QueryResultResponse ToResponse(QueryOutcome o) => new(
        [.. o.Result.Columns.Select(c => new ResultColumnResponse(c.Name, c.Type, c.Unit))], o.Result.Rows, o.Result.Markers, o.Result.Truncated,
        o.Range.From, o.Range.To, (int)o.Range.Step.TotalSeconds, o.FetchedAt);

    internal static MetricResponse ToResponse(Metric m, DataSource s, bool canEdit) => new(
        m.Id, m.OrganizationId, m.ProjectId, m.DataSourceId, s.Name, s.Kind, m.Name, m.Description,
        JsonDocument.Parse(m.QueryJson).RootElement.Clone(), JsonDocument.Parse(m.ViewJson).RootElement.Clone(), m.DefaultRange, canEdit, m.UpdatedAt);

    internal static MetricSnapshotResponse ToResponse(MetricSnapshot s, QueryResultResponse result) => new(
        s.Id, s.MetricId, s.Name, JsonDocument.Parse(s.ViewJson).RootElement.Clone(), result, s.TakenAt);
}

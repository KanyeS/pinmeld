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

/// <param name="Query">The query in the data source kind's own shape, e.g. <c>{"promql":"..."}</c>.</param>
/// <param name="View">How it's drawn: <c>{"chart":"line|area|bar|stat|table","unit":"ms"}</c>.</param>
/// <param name="CanEdit">Whether you can change or delete it.</param>
public sealed record MetricResponse(
    Guid Id, Guid OrganizationId, Guid? ProjectId, Guid DataSourceId, string DataSourceName, string DataSourceKind, string Name, string? Description,
    JsonElement Query, JsonElement View, string DefaultRange, bool CanEdit, DateTime UpdatedAt);

/// <param name="ProjectId">The product whose space it goes in; none for the General space.</param>
public sealed record CreateMetricRequest(Guid? ProjectId, Guid DataSourceId, string Name, string? Description, JsonElement Query, JsonElement? View, string? DefaultRange);

public sealed record UpdateMetricRequest(string? Name, string? Description, JsonElement? Query, JsonElement? View, string? DefaultRange);

/// <summary>Which time to show: a named range ending now (<c>7d</c>), or from and to. Neither: the metric's own default.</summary>
public sealed record RangeRequest(string? Range, DateTime? From, DateTime? To);

public sealed record PreviewMetricRequest(Guid? ProjectId, Guid DataSourceId, JsonElement Query, string? Range, DateTime? From, DateTime? To);

public sealed record ResultColumnResponse(string Name, ColumnType Type, string? Unit);

/// <param name="Rows">Cells in column order: numbers (times in Unix milliseconds), strings or null.</param>
/// <param name="StepSeconds">The spacing between points the source was asked for.</param>
public sealed record QueryResultResponse(
    IReadOnlyList<ResultColumnResponse> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows, IReadOnlyList<ResultMarker> Markers, bool Truncated,
    DateTime From, DateTime To, int StepSeconds, DateTime FetchedAt);

public sealed record MetricSnapshotResponse(Guid Id, Guid? MetricId, string Name, JsonElement View, QueryResultResponse Result, DateTime TakenAt);

/// <summary>
/// Metrics: saved queries on data sources, in a doc space like docs and boards. The space's people (Viewers and up) see
/// their numbers; Commenters and up, who edit its docs, make and change them. Snapshots freeze a result for good.
/// </summary>
internal static class MetricEndpoints
{
    public static IEndpointRouteBuilder MapMetricEndpoints(this IEndpointRouteBuilder app)
    {
        var org = app.MapGroup("/api/orgs/{orgId:guid}/metrics").WithTags("Data sources").RequireAuthorization();
        org.MapGet("/", MetricQueries.ListAsync).Produces<List<MetricResponse>>().WithSummary("A doc space's metrics: ?projectId= (none for General)");
        org.MapPost("/", MetricChanges.CreateAsync).Produces<MetricResponse>(StatusCodes.Status201Created).WithSummary("Save a query on a data source as a metric");
        org.MapPost("/preview", MetricQueries.PreviewAsync).Produces<QueryResultResponse>().WithSummary("Run a query that isn't saved yet");

        var one = app.MapGroup("/api/metrics/{id:guid}").WithTags("Data sources").RequireAuthorization();
        one.MapGet("/", MetricQueries.GetAsync).Produces<MetricResponse>();
        one.MapPatch("/", MetricChanges.UpdateAsync).Produces<MetricResponse>();
        one.MapDelete("/", MetricChanges.DeleteAsync).Produces(StatusCodes.Status204NoContent);
        one.MapPost("/query", MetricQueries.QueryAsync).Produces<QueryResultResponse>().WithSummary("The metric's numbers over a time range");
        one.MapPost("/snapshots", MetricSnapshots.TakeAsync).Produces<MetricSnapshotResponse>(StatusCodes.Status201Created).WithSummary("Freeze the metric's numbers now, for good");

        app.MapGet("/api/metric-snapshots/{id:guid}", MetricSnapshots.GetAsync).WithTags("Data sources").RequireAuthorization().Produces<MetricSnapshotResponse>();
        return app;
    }
}

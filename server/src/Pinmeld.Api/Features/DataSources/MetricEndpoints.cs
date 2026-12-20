using System.Text.Json;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Demo;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.DataSources;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
    /// <summary>The most marks a chart shows; the latest are kept.</summary>
    private const int MaxMarkers = 200;

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapMetricEndpoints(this IEndpointRouteBuilder app)
    {
        var org = app.MapGroup("/api/orgs/{orgId:guid}/metrics").WithTags("Data sources").RequireAuthorization();
        org.MapGet("/", ListAsync).Produces<List<MetricResponse>>().WithSummary("A doc space's metrics: ?projectId= (none for General)");
        org.MapPost("/", CreateAsync).Produces<MetricResponse>(StatusCodes.Status201Created).WithSummary("Save a query on a data source as a metric");
        org.MapPost("/preview", PreviewAsync).Produces<QueryResultResponse>().WithSummary("Run a query that isn't saved yet");

        var one = app.MapGroup("/api/metrics/{id:guid}").WithTags("Data sources").RequireAuthorization();
        one.MapGet("/", GetAsync).Produces<MetricResponse>();
        one.MapPatch("/", UpdateAsync).Produces<MetricResponse>();
        one.MapDelete("/", DeleteAsync).Produces(StatusCodes.Status204NoContent);
        one.MapPost("/query", QueryAsync).Produces<QueryResultResponse>().WithSummary("The metric's numbers over a time range");
        one.MapPost("/snapshots", SnapshotAsync).Produces<MetricSnapshotResponse>(StatusCodes.Status201Created).WithSummary("Freeze the metric's numbers now, for good");

        app.MapGet("/api/metric-snapshots/{id:guid}", GetSnapshotAsync).WithTags("Data sources").RequireAuthorization().Produces<MetricSnapshotResponse>();
        return app;
    }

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

    private static async Task<IResult> CreateAsync(
        Guid orgId, CreateMetricRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, MetricQueryService queries,
        DemoPolicy demo, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (await DataSourceEndpoints.UsableSourceAsync(db, orgId, request.ProjectId, request.DataSourceId, ct) is not { } source)
        {
            return DataSourceEndpoints.Invalid("dataSourceId", "Choose a data source shared with this space.");
        }

        var name = (request.Name ?? "").Trim();
        if (demo.Enabled)
        {
            demo.CheckText(name);
            demo.CheckText(request.Description);
        }

        if (await ProblemAsync(orgId, request.ProjectId, null, name, request.Description, request.Query, request.View, request.DefaultRange, source, access, db, queries, ct) is { } problem)
        {
            return problem;
        }

        var now = queries.Now;
        var metric = new Metric
        {
            OrganizationId = orgId,
            ProjectId = request.ProjectId,
            DataSourceId = source.Id,
            Name = name,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            QueryJson = request.Query.GetRawText(),
            ViewJson = request.View is { ValueKind: JsonValueKind.Object } view ? view.GetRawText() : "{}",
            DefaultRange = request.DefaultRange ?? "7d",
            CreatedByUserId = currentUser.Id!.Value,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Metrics.Add(metric);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/metrics/{metric.Id}", ToResponse(metric, source, true));
    }

    private static async Task<IResult> PreviewAsync(
        Guid orgId, PreviewMetricRequest request, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (await DataSourceEndpoints.UsableSourceAsync(db, orgId, request.ProjectId, request.DataSourceId, ct) is not { } source)
        {
            return DataSourceEndpoints.Invalid("dataSourceId", "Choose a data source shared with this space.");
        }

        if (await RawQueryRefusedAsync(source, request.Query, orgId, access, queries, ct) is { } refused)
        {
            return refused;
        }

        return await RunAsync(source, request.Query, request.Range, request.From, request.To, "7d", queries, ct);
    }

    private static async Task<IResult> GetAsync(Guid id, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var found = await FindAsync(id, Permission.View, access, db, ct);
        return found.Metric is { } metric ? TypedResults.Ok(ToResponse(metric, found.Source!, found.CanEdit)) : found.Denied!;
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, UpdateMetricRequest request, AccessService access, PinmeldDbContext db, MetricQueryService queries, DemoPolicy demo, CancellationToken ct)
    {
        var found = await FindAsync(id, Permission.Comment, access, db, ct, tracked: true);
        if (found.Metric is not { } metric)
        {
            return found.Denied!;
        }

        var name = request.Name?.Trim() ?? metric.Name;
        if (demo.Enabled)
        {
            demo.CheckText(name, metric.Name);
            demo.CheckText(request.Description, metric.Description);
        }

        var query = request.Query ?? JsonDocument.Parse(metric.QueryJson).RootElement;
        if (await ProblemAsync(metric.OrganizationId, metric.ProjectId, metric.Id, name, request.Description, query, request.View, request.DefaultRange,
            found.Source!, access, db, queries, ct, queryChanged: request.Query is not null) is { } problem)
        {
            return problem;
        }

        metric.Name = name;
        if (request.Description is not null)
        {
            metric.Description = request.Description.Trim().Length == 0 ? null : request.Description.Trim();
        }

        if (request.Query is { } q)
        {
            metric.QueryJson = q.GetRawText();
        }

        if (request.View is { ValueKind: JsonValueKind.Object } view)
        {
            metric.ViewJson = view.GetRawText();
        }

        if (request.DefaultRange is { } range)
        {
            metric.DefaultRange = range;
        }

        metric.UpdatedAt = queries.Now;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToResponse(metric, found.Source!, true));
    }

    private static async Task<IResult> DeleteAsync(Guid id, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var found = await FindAsync(id, Permission.Comment, access, db, ct);
        if (found.Metric is null)
        {
            return found.Denied!;
        }

        await db.Metrics.Where(m => m.Id == id).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> QueryAsync(Guid id, RangeRequest request, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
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
            return DataSourceEndpoints.SourceFailed(ex);
        }
    }

    /// <summary>A saved metric's numbers, with the marks of its marker layer (releases, deploys) if it has one.</summary>
    private static async Task<QueryOutcome> RunMetricAsync(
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

    private static async Task<IResult> SnapshotAsync(
        Guid id, RangeRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var found = await FindAsync(id, Permission.Comment, access, db, ct);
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

        QueryOutcome outcome;
        try
        {
            outcome = await RunMetricAsync(db, metric, found.Source!, range, queries, ct);
        }
        catch (DataSourceException ex)
        {
            return DataSourceEndpoints.SourceFailed(ex);
        }

        var result = ToResponse(outcome);
        var snapshot = new MetricSnapshot
        {
            OrganizationId = metric.OrganizationId,
            ProjectId = metric.ProjectId,
            MetricId = metric.Id,
            Name = metric.Name,
            ViewJson = metric.ViewJson,
            From = range.From,
            To = range.To,
            ResultJson = JsonSerializer.Serialize(result, Json),
            TakenByUserId = currentUser.Id!.Value,
            TakenAt = queries.Now,
        };
        db.MetricSnapshots.Add(snapshot);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/metric-snapshots/{snapshot.Id}", ToResponse(snapshot, result));
    }

    /// <summary>
    /// A frozen chart, for people who can see its space; or, given <paramref name="docId"/>, for anyone who can read that doc
    /// (from another organisation it's shared with, say) when the doc is in the chart's space and shows it.
    /// </summary>
    private static async Task<IResult> GetSnapshotAsync(
        Guid id, Guid? docId, AccessService access, PinmeldDbContext db, DocText text, CancellationToken ct)
    {
        var snapshot = await db.MetricSnapshots.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
        if (snapshot is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckSpaceAsync(snapshot.OrganizationId.AsOrganization(), snapshot.ProjectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed && !(docId is { } doc && await ShownInDocAsync(snapshot, doc, access, db, text, ct)))
        {
            return check.Denied!;
        }

        return TypedResults.Ok(ToResponse(snapshot, JsonSerializer.Deserialize<QueryResultResponse>(snapshot.ResultJson, Json)!));
    }

    private static async Task<bool> ShownInDocAsync(MetricSnapshot snapshot, Guid docId, AccessService access, PinmeldDbContext db, DocText text, CancellationToken ct)
    {
        if (!(await access.CheckDocAsync(docId.AsDoc(), Permission.View, ct)).IsAllowed)
        {
            return false;
        }

        var doc = await db.Docs.AsNoTracking().SingleAsync(d => d.Id == docId, ct);
        if (doc.OrganizationId != snapshot.OrganizationId || doc.ProjectId != snapshot.ProjectId)
        {
            return false;
        }

        var markdown = await text.ReadAsync(doc.Id, ct) ?? doc.Content;
        return DocMarkdown.SnapshotIds(markdown).Contains(snapshot.Id);
    }

    /// <summary>
    /// The frozen charts a doc shows that guests may see with it: those in the doc's own space. Live charts never reach guests.
    /// </summary>
    internal static async Task<List<MetricSnapshotResponse>> SnapshotsInAsync(PinmeldDbContext db, Doc doc, string markdown, CancellationToken ct)
    {
        var ids = DocMarkdown.SnapshotIds(markdown).Take(50).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var found = await db.MetricSnapshots.AsNoTracking()
            .Where(s => ids.Contains(s.Id) && s.OrganizationId == doc.OrganizationId && s.ProjectId == doc.ProjectId).ToListAsync(ct);
        return [.. found.Select(s => ToResponse(s, JsonSerializer.Deserialize<QueryResultResponse>(s.ResultJson, Json)!))];
    }

    /* ------------------------------------------------------------------ shared */

    private sealed record Found(Metric? Metric, DataSource? Source, bool CanEdit, IResult? Denied);

    /// <summary>The metric and its source, if the caller has <paramref name="permission"/> in its space.</summary>
    private static async Task<Found> FindAsync(Guid id, Permission permission, AccessService access, PinmeldDbContext db, CancellationToken ct, bool tracked = false)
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

    private static Task<bool> SharedAsync(PinmeldDbContext db, Metric metric, CancellationToken ct) =>
        db.DataSourceShares.AnyAsync(s => s.DataSourceId == metric.DataSourceId && s.ProjectId == metric.ProjectId, ct);

    private static IResult NotShared() =>
        TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Its data source isn't shared with this space any more. An organisation Admin can share it again.");

    private static IResult BadRange() =>
        DataSourceEndpoints.Invalid("range", $"Choose a range like {string.Join(", ", TimeRange.Named)}, or from and to at most {TimeRange.Longest.Days} days apart.");

    private static TimeRange? Range(string? name, DateTime? from, DateTime? to, string fallback, DateTime now) =>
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
            return DataSourceEndpoints.SourceFailed(ex);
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
            return DataSourceEndpoints.SourceFailed(ex);
        }

        if (!needsAdmin)
        {
            return null;
        }

        var admin = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        return admin.IsAllowed ? null : TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only organisation Admins write queries for this data source.");
    }

    private static async Task<IResult?> ProblemAsync(
        Guid orgId, Guid? projectId, Guid? metricId, string name, string? description, JsonElement query, JsonElement? view, string? range,
        DataSource source, AccessService access, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct, bool queryChanged = true)
    {
        if (name.Length is 0 or > Metric.MaxNameLength)
        {
            return DataSourceEndpoints.Invalid("name", $"Give it a name of up to {Metric.MaxNameLength} characters.");
        }

        if (name.Contains('[') || name.Contains(']') || name.Contains('|') || name.Contains('@'))
        {
            return DataSourceEndpoints.Invalid("name", "A name can't have [ ] | or @ in it: docs link to metrics by name.");
        }

        if (description?.Length > 500)
        {
            return DataSourceEndpoints.Invalid("description", "Keep the description to 500 characters.");
        }

        if (range is not null && TimeRange.Parse(range) is null)
        {
            return BadRange();
        }

        if (view is { } v && v.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined) || (view?.GetRawText().Length ?? 0) > 4000)
        {
            return DataSourceEndpoints.Invalid("view", "The view is an object of display settings.");
        }

        var names = await db.Metrics.Where(m => m.OrganizationId == orgId && m.ProjectId == projectId && m.Id != metricId).Select(m => m.Name).ToListAsync(ct);
        if (names.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return DataSourceEndpoints.Invalid("name", "This space already has a metric with that name.");
        }

        if (!queryChanged)
        {
            return null;
        }

        if (query.GetRawText().Length > 20_000)
        {
            return DataSourceEndpoints.Invalid("query", "The query is too long.");
        }

        if (queries.Adapter(source.Kind)?.ValidateQuery(query) is { } problem)
        {
            return DataSourceEndpoints.Invalid("query", problem);
        }

        return await RawQueryRefusedAsync(source, query, orgId, access, queries, ct);
    }

    internal static QueryResultResponse ToResponse(QueryOutcome o) => new(
        [.. o.Result.Columns.Select(c => new ResultColumnResponse(c.Name, c.Type, c.Unit))], o.Result.Rows, o.Result.Markers, o.Result.Truncated,
        o.Range.From, o.Range.To, (int)o.Range.Step.TotalSeconds, o.FetchedAt);

    private static MetricResponse ToResponse(Metric m, DataSource s, bool canEdit) => new(
        m.Id, m.OrganizationId, m.ProjectId, m.DataSourceId, s.Name, s.Kind, m.Name, m.Description,
        JsonDocument.Parse(m.QueryJson).RootElement.Clone(), JsonDocument.Parse(m.ViewJson).RootElement.Clone(), m.DefaultRange, canEdit, m.UpdatedAt);

    private static MetricSnapshotResponse ToResponse(MetricSnapshot s, QueryResultResponse result) => new(
        s.Id, s.MetricId, s.Name, JsonDocument.Parse(s.ViewJson).RootElement.Clone(), result, s.TakenAt);
}

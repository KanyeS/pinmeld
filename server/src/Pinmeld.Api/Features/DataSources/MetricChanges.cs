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
/// Creating, changing and deleting charts.
/// </summary>
internal static class MetricChanges
{
    internal static async Task<IResult> CreateAsync(
        Guid orgId, CreateMetricRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, MetricQueryService queries,
        DemoPolicy demo, CancellationToken ct)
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
        return TypedResults.Created($"/api/metrics/{metric.Id}", MetricQueries.ToResponse(metric, source, true));
    }

    internal static async Task<IResult> UpdateAsync(
        Guid id, UpdateMetricRequest request, AccessService access, PinmeldDbContext db, MetricQueryService queries, DemoPolicy demo, CancellationToken ct)
    {
        var found = await MetricQueries.FindAsync(id, Permission.Comment, access, db, ct, tracked: true);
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
        return TypedResults.Ok(MetricQueries.ToResponse(metric, found.Source!, true));
    }

    internal static async Task<IResult> DeleteAsync(Guid id, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var found = await MetricQueries.FindAsync(id, Permission.Comment, access, db, ct);
        if (found.Metric is null)
        {
            return found.Denied!;
        }

        await db.Metrics.Where(m => m.Id == id).ExecuteDeleteAsync(ct);
        return TypedResults.NoContent();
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
            return MetricQueries.BadRange();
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

        return await MetricQueries.RawQueryRefusedAsync(source, query, orgId, access, queries, ct);
    }
}

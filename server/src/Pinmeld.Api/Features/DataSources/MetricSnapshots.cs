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
/// Charts as they were at a moment, kept in docs.
/// </summary>
internal static class MetricSnapshots
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static async Task<IResult> TakeAsync(
        Guid id, RangeRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, MetricQueryService queries, CancellationToken ct)
    {
        var found = await MetricQueries.FindAsync(id, Permission.Comment, access, db, ct);
        if (found.Metric is not { } metric)
        {
            return found.Denied!;
        }

        if (!await MetricQueries.SharedAsync(db, metric, ct))
        {
            return MetricQueries.NotShared();
        }

        if (MetricQueries.Range(request.Range, request.From, request.To, metric.DefaultRange, queries.Now) is not { } range)
        {
            return MetricQueries.BadRange();
        }

        QueryOutcome outcome;
        try
        {
            outcome = await MetricQueries.RunMetricAsync(db, metric, found.Source!, range, queries, ct);
        }
        catch (DataSourceException ex)
        {
            return UsableDataSources.SourceFailed(ex);
        }

        var result = MetricQueries.ToResponse(outcome);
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
        return TypedResults.Created($"/api/metric-snapshots/{snapshot.Id}", MetricQueries.ToResponse(snapshot, result));
    }

    /// <summary>
    /// A frozen chart, for people who can see its space; or, given <paramref name="docId"/>, for anyone who can read that doc
    /// (from another organisation it's shared with, say) when the doc is in the chart's space and shows it.
    /// </summary>
    internal static async Task<IResult> GetAsync(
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

        return TypedResults.Ok(MetricQueries.ToResponse(snapshot, JsonSerializer.Deserialize<QueryResultResponse>(snapshot.ResultJson, Json)!));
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
    internal static async Task<List<MetricSnapshotResponse>> InDocAsync(PinmeldDbContext db, Doc doc, string markdown, CancellationToken ct)
    {
        var ids = DocMarkdown.SnapshotIds(markdown).Take(50).ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var found = await db.MetricSnapshots.AsNoTracking()
            .Where(s => ids.Contains(s.Id) && s.OrganizationId == doc.OrganizationId && s.ProjectId == doc.ProjectId).ToListAsync(ct);
        return [.. found.Select(s => MetricQueries.ToResponse(s, JsonSerializer.Deserialize<QueryResultResponse>(s.ResultJson, Json)!))];
    }
}

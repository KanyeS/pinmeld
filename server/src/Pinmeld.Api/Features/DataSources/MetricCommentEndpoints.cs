using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Demo;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.DataSources;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.DataSources;

/// <param name="Series">The line it's on; none for the moment as a whole.</param>
/// <param name="ParentId">The comment it answers; none for the first of a thread.</param>
/// <param name="CanEdit">Whether the caller wrote it (and so can change its text).</param>
/// <param name="CanDelete">Whether the caller can delete it: who wrote it, or an organisation Admin.</param>
public sealed record MetricCommentResponse(
    Guid Id, DateTime Time, string? Series, Guid? ParentId, string Text, DocActor Author, DateTime CreatedAt, DateTime? UpdatedAt, DateTime? ResolvedAt,
    bool CanEdit, bool CanDelete);

/// <param name="ParentId">To answer a comment; the reply is on its point.</param>
public sealed record CreateMetricCommentRequest(DateTime Time, string? Series, string Text, Guid? ParentId);

/// <param name="Resolved">For a thread's first comment: resolve the thread, or open it again.</param>
public sealed record UpdateMetricCommentRequest(string? Text, bool? Resolved);

/// <summary>
/// Comments on points of a metric's chart: a moment and the line it's on. Everyone who can see the metric sees them, on
/// every chart of it; those who can comment in its space write them. Guests reading a frozen chart don't.
/// </summary>
internal static class MetricCommentEndpoints
{
    private const int MostThreads = 500;

    public static IEndpointRouteBuilder MapMetricCommentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/metrics/{id:guid}/comments").WithTags("Data sources").RequireAuthorization();
        group.MapGet("/", ListAsync).Produces<List<MetricCommentResponse>>().WithSummary("Comments on the metric's chart, with their replies: ?from=&to= for the threads in a range");
        group.MapPost("/", CreateAsync).Produces<MetricCommentResponse>(StatusCodes.Status201Created).WithSummary("Comment on a point of the chart, or answer a comment");

        var one = app.MapGroup("/api/metric-comments/{id:guid}").WithTags("Data sources").RequireAuthorization();
        one.MapPatch("/", UpdateAsync).Produces<MetricCommentResponse>().WithSummary("Change your comment's text, or resolve its thread");
        one.MapDelete("/", DeleteAsync).Produces(StatusCodes.Status204NoContent).WithSummary("Delete a comment (and, for a thread's first, its replies)");
        return app;
    }

    private static async Task<IResult> ListAsync(
        Guid id, DateTime? from, DateTime? to, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var (metric, denied) = await MetricAsync(id, Permission.View, access, db, ct);
        if (metric is null)
        {
            return denied!;
        }

        var roots = db.MetricComments.AsNoTracking().Where(c => c.MetricId == id && c.ParentId == null);
        if (from is { } f)
        {
            var start = f.ToUniversalTime();
            roots = roots.Where(c => c.Time >= start);
        }

        if (to is { } t)
        {
            var end = t.ToUniversalTime();
            roots = roots.Where(c => c.Time <= end);
        }

        var threads = await roots.OrderByDescending(c => c.Time).Take(MostThreads).ToListAsync(ct);
        var ids = threads.Select(c => c.Id).ToList();
        var replies = await db.MetricComments.AsNoTracking().Where(c => c.ParentId != null && ids.Contains(c.ParentId.Value)).ToListAsync(ct);
        var all = threads.Concat(replies).OrderBy(c => c.CreatedAt).ToList();
        return TypedResults.Ok(await ResponsesAsync(all, metric, access, currentUser, db, ct));
    }

    private static async Task<IResult> CreateAsync(
        Guid id, CreateMetricCommentRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, MetricQueryService queries,
        DemoPolicy demo, CancellationToken ct)
    {
        var (metric, denied) = await MetricAsync(id, Permission.Comment, access, db, ct);
        if (metric is null)
        {
            return denied!;
        }

        var text = (request.Text ?? "").Trim();
        if (text.Length is 0 or > MetricComment.MaxTextLength)
        {
            return DataSourceEndpoints.Invalid("text", $"Write a comment of up to {MetricComment.MaxTextLength} characters.");
        }

        if (demo.Enabled)
        {
            demo.CheckText(text);
        }

        var time = request.Time.ToUniversalTime();
        var series = string.IsNullOrWhiteSpace(request.Series) ? null : request.Series.Trim();
        if (request.ParentId is { } parentId)
        {
            var parent = await db.MetricComments.AsNoTracking().SingleOrDefaultAsync(c => c.Id == parentId && c.MetricId == id, ct);
            if (parent is null)
            {
                return DataSourceEndpoints.Invalid("parentId", "That comment isn't on this chart.");
            }

            // Answers go to the thread's first comment, on its point.
            var root = parent.ParentId is { } rootId ? await db.MetricComments.AsNoTracking().SingleAsync(c => c.Id == rootId, ct) : parent;
            (time, series, request) = (root.Time, root.Series, request with { ParentId = root.Id });
        }
        else if (time.Year is < 1970 or > 2200)
        {
            return DataSourceEndpoints.Invalid("time", "Choose a point on the chart.");
        }

        if (series is { Length: > MetricComment.MaxSeriesLength })
        {
            return DataSourceEndpoints.Invalid("series", "That line's name is too long.");
        }

        var comment = new MetricComment
        {
            MetricId = id, Time = time, Series = series, ParentId = request.ParentId, Text = text, CreatedByUserId = currentUser.Id!.Value, CreatedAt = queries.Now,
        };
        db.MetricComments.Add(comment);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/metric-comments/{comment.Id}", (await ResponsesAsync([comment], metric, access, currentUser, db, ct))[0]);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, UpdateMetricCommentRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, MetricQueryService queries,
        DemoPolicy demo, CancellationToken ct)
    {
        var comment = await db.MetricComments.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (comment is null)
        {
            return TypedResults.NotFound();
        }

        var (metric, denied) = await MetricAsync(comment.MetricId, Permission.Comment, access, db, ct);
        if (metric is null)
        {
            return denied!;
        }

        if (request.Text is { } text)
        {
            if (comment.CreatedByUserId != currentUser.Id)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only who wrote a comment can change it.");
            }

            text = text.Trim();
            if (text.Length is 0 or > MetricComment.MaxTextLength)
            {
                return DataSourceEndpoints.Invalid("text", $"Write a comment of up to {MetricComment.MaxTextLength} characters.");
            }

            if (demo.Enabled)
            {
                demo.CheckText(text);
            }

            comment.Text = text;
            comment.UpdatedAt = queries.Now;
        }

        if (request.Resolved is { } resolved)
        {
            if (comment.ParentId is not null)
            {
                return DataSourceEndpoints.Invalid("resolved", "Resolve the thread on its first comment.");
            }

            comment.ResolvedAt = resolved ? comment.ResolvedAt ?? queries.Now : null;
            comment.ResolvedByUserId = resolved ? comment.ResolvedByUserId ?? currentUser.Id : null;
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok((await ResponsesAsync([comment], metric, access, currentUser, db, ct))[0]);
    }

    private static async Task<IResult> DeleteAsync(Guid id, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var comment = await db.MetricComments.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (comment is null)
        {
            return TypedResults.NotFound();
        }

        var (metric, denied) = await MetricAsync(comment.MetricId, Permission.Comment, access, db, ct);
        if (metric is null)
        {
            return denied!;
        }

        if (comment.CreatedByUserId != currentUser.Id && !(await access.CheckOrganizationAsync(metric.OrganizationId.AsOrganization(), Permission.ManageProjects, ct)).IsAllowed)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only who wrote a comment, or an organisation Admin, can delete it.");
        }

        db.MetricComments.Remove(comment);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<(Metric? Metric, IResult? Denied)> MetricAsync(Guid id, Permission permission, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var metric = await db.Metrics.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, ct);
        if (metric is null)
        {
            return (null, TypedResults.NotFound());
        }

        var check = await access.CheckSpaceAsync(metric.OrganizationId.AsOrganization(), metric.ProjectId.AsProduct(), permission, ct);
        return check.IsAllowed ? (metric, null) : (null, check.Denied);
    }

    private static async Task<List<MetricCommentResponse>> ResponsesAsync(
        List<MetricComment> comments, Metric metric, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var userIds = comments.Select(c => c.CreatedByUserId).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new DocActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        var me = currentUser.Id;
        var admin = comments.Any(c => c.CreatedByUserId != me)
            && (await access.CheckOrganizationAsync(metric.OrganizationId.AsOrganization(), Permission.ManageProjects, ct)).IsAllowed;
        var canComment = (await access.CheckSpaceAsync(metric.OrganizationId.AsOrganization(), metric.ProjectId.AsProduct(), Permission.Comment, ct)).IsAllowed;
        return [.. comments.Select(c => new MetricCommentResponse(
            c.Id, DateTime.SpecifyKind(c.Time, DateTimeKind.Utc), c.Series, c.ParentId, c.Text,
            people.GetValueOrDefault(c.CreatedByUserId) ?? new DocActor(c.CreatedByUserId, "Someone"),
            c.CreatedAt, c.UpdatedAt, c.ResolvedAt, canComment && c.CreatedByUserId == me, canComment && (c.CreatedByUserId == me || admin)))];
    }
}

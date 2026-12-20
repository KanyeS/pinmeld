using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Me;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Issues;
using Pinmeld.Domain.Projects;
using Pinmeld.Domain.Users;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Live;

/// <summary>
/// Comments on live pages, by the page's address.
/// </summary>
internal static class LiveComments
{
    internal static async Task<IResult> ListAsync(string? url, CurrentUser currentUser, PinmeldDbContext db, Issues.IssueSyncService sync, CancellationToken ct)
    {
        if (await AccessService.VisibleProjectsAsync(currentUser, db, ct) is not { } visible)
        {
            return TypedResults.Unauthorized();
        }

        // The page with and without its query and #hash: at most four keys.
        var keys = LivePageUrl.Candidates(url);
        if (keys.Count == 0)
        {
            return InvalidUrl();
        }

        var ids = visible.Select(v => v.Project.Id).ToList();
        var annotations = await db.Annotations.AsNoTracking().WithoutHidden(await AccessService.HiddenFeaturesAsync(currentUser, db, visible, ct))
            .Where(a => ids.Contains(a.ProjectId) && keys.Contains(a.PageUrl) && a.DeletedAt == null)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct);
        if (annotations.Count == 0)
        {
            return TypedResults.Ok(Array.Empty<LivePageAnnotationsResponse>());
        }

        // The page is open: its comments' issues are checked soon, so what's shown keeps up.
        await sync.WantForCommentsAsync(db, [.. annotations.Select(a => a.Id)], ct);
        var authors = await CommentQueries.AuthorsAsync(db, annotations.Select(a => a.AuthorUserId), ct);
        var userId = currentUser.Id!.Value;
        var roles = visible.ToDictionary(v => v.Project.Id, v => v.Role);
        var responses = (await CommentQueries.EnrichAsync(
                db, [.. annotations.Select(a => CommentQueries.ToResponse(a, authors, roles[a.ProjectId], userId))], p => roles[p], userId, ct))
            .ToDictionary(r => r.Id);
        return TypedResults.Ok(annotations
            .GroupBy(a => (a.ProjectId, a.PageUrl))
            .Select(g => new LivePageAnnotationsResponse(g.Key.ProjectId, g.Key.PageUrl, g.Select(a => responses[a.Id]).ToList()))
            .ToList());
    }

    internal static async Task<IResult> CreateAsync(
        Guid projectId, CreateLiveAnnotationRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, Docs.DocIndexer indexer,
        Notifications.NotificationService notifications, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == projectId, ct);
        if (project.IsArchived)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This project is archived.");
        }

        if (LivePageUrl.Normalize(request.Url, request.IncludeQuery, request.IncludeHash) is not { } key)
        {
            return InvalidUrl();
        }

        var hidden = await access.GetHiddenFeaturesAsync(project.OrganizationId.AsOrganization(), ct);
        if (request.FeatureId is { } featureId && hidden.Contains(featureId))
        {
            return TypedResults.NotFound();
        }

        var target = new CommentActions.AnnotationTarget(projectId, project.OrganizationId, key, request.FeatureId, hidden);
        return await CommentActions.CreateCoreAsync(
            target, request.Kind!.Value, request.Body, request.Color, request.Anchor, request.Geometry, request.ViewportWidth, check.Role, currentUser, db, indexer, notifications, clock, ct);
    }

    private static IResult InvalidUrl() => TypedResults.ValidationProblem(
        new Dictionary<string, string[]> { ["url"] = ["Must be the address of a web page (http or https)."] });
}

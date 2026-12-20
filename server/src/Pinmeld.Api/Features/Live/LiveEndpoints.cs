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

/// <summary>A project the caller can use on live pages. Viewers see comments; Commenters and above can add them.</summary>
/// <param name="InVault">Whether it's a product in the person's own vault: comments there are only ever theirs.</param>
public sealed record LiveProjectResponse(Guid Id, string Name, Guid OrganizationId, string OrganizationName, Role MyRole, bool CanComment, bool InVault = false);

/// <summary>One project's annotations on a live page stored under one key (<see cref="PageUrl"/>), e.g. <c>/watch</c> or <c>/watch?v=…</c>.</summary>
public sealed record LivePageAnnotationsResponse(Guid ProjectId, string PageUrl, IReadOnlyList<AnnotationResponse> Annotations);

/// <summary>A page with comments in one project: how many are open and resolved, and the issues made from them.</summary>
public sealed record LivePageSummaryResponse(
    string PageUrl, int OpenCount, int ResolvedCount, DateTime LastActivityAt,
    Guid ProjectId, string? ProjectName, string? OrganizationName, int IssueCount, int OpenIssueCount, Guid OrganizationId);

/// <summary>
/// Live mode: annotations on real pages, on any site, shown by the browser extension.
/// <list type="bullet">
/// <item><c>/api/live/origins</c>: the sites (origins only) that have comments the caller can see. The extension checks this
/// list locally, so it only sends the server a page's full address on sites that have comments, or when the user opens the panel.</item>
/// <item><c>/api/live/annotations?url=</c>: a page's comments across every project the caller can view.</item>
/// <item>A comment's key is the page URL with or without its query and #hash, as the commenter chose (see <see cref="LivePageUrl"/>).
/// A page shows the comments stored under any of its keys.</item>
/// </list>
/// Editing, resolving, deleting and history use the shared <c>/api/annotations/{id}</c> endpoints.
/// </summary>
internal static class LiveEndpoints
{
    public static IEndpointRouteBuilder MapLiveEndpoints(this IEndpointRouteBuilder app)
    {
        var live = app.MapGroup("/api/live").WithTags("Live").RequireAuthorization();
        live.MapGet("/origins", LiveProjects.OriginsAsync).Produces<List<string>>().WithSummary("Sites (scheme://host[:port]) with live comments the caller can see");
        live.MapGet("/projects", LiveProjects.ProjectsAsync).Produces<List<LiveProjectResponse>>().WithSummary("Projects the caller can use on live pages, with their role");
        live.MapPost("/vault", LiveProjects.VaultProjectAsync).Produces<LiveProjectResponse>()
            .WithSummary("A product in your vault for live comments only you see: opens the vault and makes the product the first time");
        live.MapGet("/pages", LivePages.AllAsync).Produces<List<LivePageSummaryResponse>>().WithSummary("Every page with comments in every project the caller can view, most recently active first");
        LivePullRequests.Map(live);
        live.MapGet("/annotations", LiveComments.ListAsync).WithChangeStamp(ChangeAreas.Comments).Produces<List<LivePageAnnotationsResponse>>().WithSummary("Comments on one live page across the caller's projects: ?url=<the page's address>");

        var byProject = app.MapGroup("/api/projects/{projectId:guid}/live").WithTags("Live").RequireAuthorization();
        byProject.MapPost("/annotations", LiveComments.CreateAsync).Produces<AnnotationResponse>(StatusCodes.Status201Created);
        byProject.MapGet("/pages", LivePages.InProjectAsync).Produces<List<LivePageSummaryResponse>>().WithSummary("Live pages with comments, most recently active first");

        return app;
    }
}

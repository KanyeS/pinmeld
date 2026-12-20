using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Issues;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Issues;

/// <param name="TokenHint">The shared token's last four characters (the token itself is never returned); null without one.</param>
/// <param name="PersonalAccounts">People act as their own connected accounts here; the shared token is only a fallback.</param>
public sealed record TrackerConnectionResponse(
    Guid Id, [property: AllowedValues(TrackerKinds.GitHub, TrackerKinds.Jira, TrackerKinds.Linear, TrackerKinds.AzureDevOps, TrackerKinds.GitLab, TrackerKinds.Forgejo)] string Kind, string Name, TrackerSettings Settings, bool CloseIssueOnResolve, string? TokenHint, DateTime? LastErrorAt, string? LastError,
    bool PostRepliesToIssue, bool PersonalAccounts);

/// <summary>What Commenters need to pick a tracker, and who they'd act as in it.</summary>
/// <param name="PostsAs"><c>you</c>: your own connected account (<paramref name="Login"/>); <c>shared</c>: the project's shared
/// account; <c>connect</c>: neither, so connect your account first.</param>
/// <param name="Personal">A place of your own you created issues in before, not one of the project's trackers; only you see it.</param>
public sealed record TrackerChoiceResponse(
    Guid Id, [property: AllowedValues(TrackerKinds.GitHub, TrackerKinds.Jira, TrackerKinds.Linear, TrackerKinds.AzureDevOps, TrackerKinds.GitLab, TrackerKinds.Forgejo)] string Kind, string Name,
    [property: AllowedValues("you", "shared", "connect")] string PostsAs, string? Login, bool PullRequests = false, bool Personal = false);

/// <param name="Token">The shared account's token. Optional where people can connect their own accounts (GitHub, when the server allows it).</param>
public sealed record CreateTrackerRequest(string Kind, string? Name, string? Token, TrackerSettings Settings, bool CloseIssueOnResolve = true, bool PostRepliesToIssue = false);

/// <param name="RemoveToken">Remove the shared token, so everyone acts as their own account.</param>
public sealed record UpdateTrackerRequest(string? Name, string? Token, TrackerSettings? Settings, bool? CloseIssueOnResolve, bool? PostRepliesToIssue, bool? RemoveToken = null);

/// <param name="Parent">Create the issue under this one (its address, number or key): a sub-task in Jira, a child work item in Azure DevOps.</param>
/// <param name="Type">Jira and Azure DevOps: the issue type, from <c>/issue-trackers/{id}/issue-types</c>; the tracker's own when empty.</param>
public sealed record CreateIssueRequest(Guid ConnectionId, string? Title, [property: StringLength(2000)] string? Parent = null, [property: StringLength(200)] string? Type = null);

/// <summary>
/// An issue made as your own account in a place you chose (from <c>/api/me/tracker-accounts/{kind}/places</c>), where the
/// project has no tracker connected for it. It's kept for you alone: your issues there stay in sync, and nobody else is offered it.
/// </summary>
/// <param name="Name">How the place is shown, as the places list gave it.</param>
/// <param name="Type">Jira and Azure DevOps: the issue type; the project's Bug, Issue or Task (else its first) when empty.</param>
public sealed record CreatePersonalIssueRequest(
    [property: AllowedValues(TrackerKinds.GitHub, TrackerKinds.Jira, TrackerKinds.Linear, TrackerKinds.AzureDevOps, TrackerKinds.GitLab, TrackerKinds.Forgejo)] string Kind,
    TrackerSettings Settings, [property: StringLength(100)] string? Name = null, [property: StringLength(300)] string? Title = null,
    [property: StringLength(2000)] string? Parent = null, [property: StringLength(200)] string? Type = null);

/// <summary>
/// Which types issues can be created as, for a tracker's settings before they're saved. <see cref="Token"/>: a shared token
/// being entered; else <see cref="ConnectionId"/>'s saved one, else your own connected account.
/// </summary>
public sealed record IssueTypesRequest(string Kind, TrackerSettings Settings, string? Token = null, Guid? ConnectionId = null);

/// <param name="Types">Empty for trackers without issue types (GitHub, GitLab, Forgejo, Linear).</param>
/// <param name="Suggested">The one to pick: the current type if the project has it, else Bug, Issue or Task, else the first.</param>
public sealed record IssueTypesResponse(List<string> Types, string? Suggested);

/// <param name="Reference">The issue's address or number (<c>#12</c>, <c>ABC-12</c>, <c>ENG-5</c>), or a search result's url.</param>
/// <param name="AddComment">Post the comment, with its replies, page and details, on the issue.</param>
/// <param name="PullRequest">Link a pull request (GitLab: merge request) instead of an issue: GitHub, GitLab, Forgejo, Azure DevOps.
/// <see cref="AddComment"/> then lists the comment in the summary Pinmeld keeps on the pull request.</param>
public sealed record LinkIssueRequest(Guid ConnectionId, [property: Required, StringLength(2000)] string? Reference, bool AddComment = true, bool PullRequest = false);

/// <summary>
/// Issue trackers: project Admins connect GitHub, GitLab, Forgejo or Gitea (such as Codeberg), Jira Cloud, Linear or
/// Azure DevOps (as many as they like); Commenters and above create
/// issues from comments. Tokens are encrypted and never returned. Connections are checked against the tracker when saved.
/// </summary>
internal static class IssueEndpoints
{
    public static IEndpointRouteBuilder MapIssueEndpoints(this IEndpointRouteBuilder app)
    {
        var trackers = app.MapGroup("/api/projects/{projectId:guid}/issue-trackers").WithTags("Issues").RequireAuthorization();
        trackers.MapGet("/", IssueTrackers.ListAsync).Produces<List<TrackerConnectionResponse>>().WithSummary("The project's issue tracker connections (project Admins)");
        trackers.MapGet("/choices", IssueActions.ChoicesAsync).Produces<List<TrackerChoiceResponse>>().WithSummary("Trackers a Commenter can create issues in");
        trackers.MapPost("/", IssueTrackers.CreateAsync).Produces<TrackerConnectionResponse>(StatusCodes.Status201Created).WithSummary("Connect an issue tracker (checked before saving)");
        trackers.MapPatch("/{id:guid}", IssueTrackers.UpdateAsync).Produces<TrackerConnectionResponse>();
        trackers.MapDelete("/{id:guid}", IssueTrackers.DeleteAsync).Produces(StatusCodes.Status204NoContent);
        trackers.MapPost("/issue-types", IssueTrackers.IssueTypesAsync).Produces<IssueTypesResponse>()
            .WithSummary("The types issues can be created as, for a tracker's settings (project Admins)");
        trackers.MapGet("/{id:guid}/issue-types", IssueActions.TrackerIssueTypesAsync).Produces<IssueTypesResponse>()
            .WithSummary("The types you can create issues as in a connected tracker (Commenters and above)");
        trackers.MapPost("/{id:guid}/test", IssueTrackers.TestAsync).Produces<TestResultResponse>().WithSummary("Check the connection still works");
        trackers.MapGet("/{id:guid}/search", IssueActions.SearchIssuesAsync).Produces<List<FoundIssue>>()
            .WithSummary("Open issues matching a title, or the issue an address or number points to (Commenters)");

        app.MapPost("/api/annotations/{annotationId:guid}/issues", IssueActions.CreateIssueAsync).Produces<IssueResponse>(StatusCodes.Status201Created).WithTags("Issues").RequireAuthorization()
            .WithSummary("Create an issue from a comment, with its replies, page and page details");
        app.MapPost("/api/annotations/{annotationId:guid}/issues/personal", IssueActions.CreatePersonalIssueAsync).Produces<IssueResponse>(StatusCodes.Status201Created).WithTags("Issues").RequireAuthorization()
            .WithSummary("Create an issue from a comment as your own account, in a repository, project or team you choose that the project hasn't connected");
        app.MapPost("/api/annotations/{annotationId:guid}/issues/link", IssueActions.LinkIssueAsync).Produces<IssueResponse>(StatusCodes.Status201Created).WithTags("Issues").RequireAuthorization()
            .WithSummary("Link an issue that already exists to a comment, optionally adding the comment to it");
        return app;
    }
}

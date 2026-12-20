using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Pinmeld.Api.Access;
using Pinmeld.Api.Activity;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Diagrams;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Features.Me;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Features.Projects;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Notifications;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Mcp;

/// <summary>Issue trackers, for an assistant: making issues from comments, and linking ones that exist.</summary>
[McpServerToolType]
internal static class IssueTools
{
    [McpServerTool(Name = "list_issue_trackers", ReadOnly = true), Description("The issue trackers (GitHub, GitLab, Forgejo/Gitea, Jira, Linear, Azure DevOps) connected to a project, to create issues in.")]
    public static async Task<string> ListIssueTrackers(
        [Description("Project id")] Guid projectId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, TrackerAccounts accounts, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<List<TrackerChoiceResponse>>(await IssueActions.ChoicesAsync(projectId, access, currentUser, db, accounts, ct)));

    [McpServerTool(Name = "create_issue_from_comment", OpenWorld = true),
     Description("Create an issue in a connected tracker from a comment, with its replies, page and page details. Closing the issue later resolves the comment.")]
    public static async Task<string> CreateIssueFromComment(
        [Description("Comment id")] Guid commentId, [Description("Tracker id, from list_issue_trackers")] Guid trackerId,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct,
        [Description("Issue title; defaults to the comment's first line")] string? title = null,
        [Description("Jira and Azure DevOps: create it under this issue (its key, number or address), as a sub-task or child work item")] string? parent = null,
        [Description("Jira and Azure DevOps: the issue type, from list_issue_types; the tracker's own when empty")] string? type = null) =>
        ToolResults.ToJson(ToolResults.Value<IssueResponse>(
            await IssueActions.CreateIssueAsync(commentId, new CreateIssueRequest(trackerId, title, parent, type), access, currentUser, db, issues, ct)));

    [McpServerTool(Name = "list_issue_types", ReadOnly = true, OpenWorld = true),
     Description("The issue types you can create issues as in a connected Jira or Azure DevOps tracker (empty for the others), and the one to suggest.")]
    public static async Task<string> ListIssueTypes(
        [Description("Project id")] Guid projectId, [Description("Tracker id, from list_issue_trackers")] Guid trackerId,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<IssueTypesResponse>(await IssueActions.TrackerIssueTypesAsync(projectId, trackerId, access, currentUser, db, issues, ct)));

    [McpServerTool(Name = "search_issues", ReadOnly = true, OpenWorld = true),
     Description("Search a connected tracker's open issues by title, to link one to a comment instead of creating a duplicate. An issue's address, number or key finds that issue.")]
    public static async Task<string> SearchIssues(
        [Description("Project id")] Guid projectId, [Description("Tracker id, from list_issue_trackers")] Guid trackerId,
        [Description("Words in the title, or the issue's address, number (#12) or key (ABC-12)")] string query,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct,
        [Description("Search pull requests (GitLab: merge requests) instead of issues: GitHub, GitLab, Forgejo, Azure DevOps")] bool pullRequests = false) =>
        ToolResults.ToJson(ToolResults.Value<List<FoundIssue>>(await IssueActions.SearchIssuesAsync(projectId, trackerId, query, access, currentUser, db, issues, ct, pullRequests)));

    [McpServerTool(Name = "link_issue_to_comment", OpenWorld = true),
     Description("Link an issue that already exists to a comment. By default also posts the comment (with its replies, page and details) on the issue. The issue's comments then show in the comment's thread, and closing it resolves the comment.")]
    public static async Task<string> LinkIssueToComment(
        [Description("Comment id")] Guid commentId, [Description("Tracker id, from list_issue_trackers")] Guid trackerId,
        [Description("The issue's address, number (#12) or key (ABC-12)")] string issue,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct,
        [Description("Post the comment on the issue (default true)")] bool addComment = true) =>
        ToolResults.ToJson(ToolResults.Value<IssueResponse>(
            await IssueActions.LinkIssueAsync(commentId, new LinkIssueRequest(trackerId, issue, addComment), access, currentUser, db, issues, ct)));

    [McpServerTool(Name = "link_pull_request_to_comment", OpenWorld = true),
     Description("Link a pull request (GitLab: merge request) to a comment: GitHub, GitLab, Forgejo, Azure DevOps. Merging it resolves the comment. By default the comment is listed in the summary Pinmeld keeps on the pull request.")]
    public static async Task<string> LinkPullRequestToComment(
        [Description("Comment id")] Guid commentId, [Description("Tracker id, from list_issue_trackers")] Guid trackerId,
        [Description("The pull request's address or number (#12, !12)")] string pullRequest,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct,
        [Description("List the comment in the pull request's Pinmeld summary (default true)")] bool inSummary = true) =>
        ToolResults.ToJson(ToolResults.Value<IssueResponse>(
            await IssueActions.LinkIssueAsync(commentId, new LinkIssueRequest(trackerId, pullRequest, inSummary, PullRequest: true), access, currentUser, db, issues, ct)));

    /// <summary>Tools that work on issue trackers: hidden and refused while they're turned off.</summary>
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal) { "list_issue_trackers", "create_issue_from_comment", "search_issues", "link_issue_to_comment" };
}

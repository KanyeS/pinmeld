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

/// <summary>Comments on live pages, for an assistant: reading them, replying, and resolving them.</summary>
[McpServerToolType]
internal static class CommentTools
{
    [McpServerTool(Name = "set_comment_feature", Idempotent = true, OpenWorld = false), Description("Put a comment in one of its product's features (list_features), or in none.")]
    public static async Task<string> SetCommentFeature(
        [Description("Comment id")] Guid commentId, AccessService access, PinmeldDbContext db, CancellationToken ct,
        [Description("Feature id; omit for none")] Guid? featureId = null)
    {
        ToolResults.Value<object>(await ProductFeatures.SetCommentFeatureAsync(commentId, new SetCommentFeatureRequest(featureId), access, db, ct));
        return ToolResults.ToJson(new { CommentId = commentId, FeatureId = featureId });
    }

    [McpServerTool(Name = "list_comments", ReadOnly = true), Description("The comments on a web page, across the person's projects, with replies and the docs they link.")]
    public static async Task<string> ListComments(
        [Description("The page's address, e.g. https://example.com/pricing")] string url, CurrentUser currentUser, PinmeldDbContext db, Issues.IssueSyncService sync,
        CancellationToken ct)
    {
        var pages = ToolResults.Value<List<LivePageAnnotationsResponse>>(await LiveComments.ListAsync(url, currentUser, db, sync, ct));
        return ToolResults.ToJson(pages.Select(p => new { p.ProjectId, p.PageUrl, Comments = p.Annotations.Select(Summary) }));
    }

    [McpServerTool(Name = "get_comment", ReadOnly = true), Description("One page comment: its text, page, project, replies, and the docs that link it.")]
    public static async Task<string> GetComment([Description("Comment id")] Guid commentId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<AnnotationDetailResponse>(await CommentQueries.GetAsync(commentId, access, currentUser, db, ct)));

    [McpServerTool(Name = "list_open_comments", ReadOnly = true), Description(
        "Open (unresolved) comments in a project, newest first, optionally on one page, with replies, the page details captured with each " +
        "(browser, window size, element selector, console errors, failed requests) and whether it has a screenshot. Use this to find what to fix.")]
    public static async Task<string> ListOpenComments(
        [Description("Project id")] Guid projectId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct,
        [Description("Only comments on this page address (optional)")] string? url = null)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            ToolResults.Ok(check.Denied!);
        }

        var query = db.Annotations.AsNoTracking().WithoutHidden(await access.GetHiddenFeaturesAsync(check.OrganizationId.AsOrganization(), ct))
            .Where(a => a.ProjectId == projectId && a.DeletedAt == null && a.Status == AnnotationStatus.Open);
        if (url is not null)
        {
            var keys = Domain.Projects.LivePageUrl.Candidates(url);
            query = query.Where(a => keys.Contains(a.PageUrl));
        }

        var annotations = await query.OrderByDescending(a => a.CreatedAt).Take(100).ToListAsync(ct);
        var userId = currentUser.Id!.Value;
        var authors = await CommentQueries.AuthorsAsync(db, annotations.Select(a => a.AuthorUserId), ct);
        var responses = await CommentQueries.EnrichAsync(db, [.. annotations.Select(a => CommentQueries.ToResponse(a, authors, check.Role, userId))], _ => check.Role, userId, ct);
        return ToolResults.ToJson(responses.Select(Summary));
    }

    [McpServerTool(Name = "get_comment_screenshot", ReadOnly = true), Description("The screenshot taken when a comment was made, around the commented element, as an image.")]
    public static async Task<IEnumerable<ContentBlock>> GetCommentScreenshot(
        [Description("Comment id")] Guid commentId, AccessService access, PinmeldDbContext db, FeatureSwitches features, CancellationToken ct)
    {
        if (!await features.IsEnabledAsync(Feature.BugContext, ct))
        {
            throw new McpException("Bug context (screenshots) is turned off on this server.");
        }

        var owner = await db.Annotations.Where(a => a.Id == commentId && a.DeletedAt == null).Select(a => new { a.ProjectId, a.FeatureId }).SingleOrDefaultAsync(ct);
        var check = owner is null ? AccessResult.NotFound() : await access.CheckCommentAsync(owner.ProjectId.AsProduct(), owner.FeatureId.AsFeature(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            ToolResults.Ok(check.Denied!);
        }

        var screenshot = await db.AnnotationScreenshots.AsNoTracking().SingleOrDefaultAsync(s => s.AnnotationId == commentId, ct)
            ?? throw new McpException("This comment has no screenshot.");
        return [ImageContentBlock.FromBytes(screenshot.Bytes, screenshot.ContentType)];
    }

    [McpServerTool(Name = "reply_to_comment", OpenWorld = true),
     Description("Reply in a comment's thread, as the signed-in person. [[Doc title]] links a doc. Where a project's tracker is set to, the reply is also posted on the comment's linked issues.")]
    public static async Task<string> ReplyToComment(
        [Description("Comment id")] Guid commentId, [Description("The reply")] string body,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, NotificationService notifications, IssueService issues, TimeProvider clock, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<ReplyResponse>(
            await CommentActions.CreateReplyAsync(commentId, new CreateReplyRequest(body), access, currentUser, db, indexer, notifications, issues, clock, ct)));

    [McpServerTool(Name = "set_comment_status", Idempotent = true, OpenWorld = false), Description("Resolve a comment, or reopen it.")]
    public static async Task<string> SetCommentStatus(
        [Description("Comment id")] Guid commentId, [Description("true to resolve, false to reopen")] bool resolved,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, NotificationService notifications, IssueService issues, TimeProvider clock, CancellationToken ct)
    {
        var version = await VersionOfCommentAsync(db, commentId, ct);
        var request = new UpdateAnnotationRequest(version, null, null, resolved ? AnnotationStatus.Resolved : AnnotationStatus.Open, null, null, null);
        return ToolResults.ToJson(Summary(ToolResults.Value<AnnotationResponse>(await CommentActions.UpdateAsync(commentId, request, access, currentUser, db, indexer, notifications, issues, clock, ct))));
    }

    [McpServerTool(Name = "edit_comment", OpenWorld = false), Description("Change a comment's text. Only its author, or a project Admin, can.")]
    public static async Task<string> EditComment(
        [Description("Comment id")] Guid commentId, [Description("The new text")] string body,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, NotificationService notifications, IssueService issues, TimeProvider clock, CancellationToken ct)
    {
        var version = await VersionOfCommentAsync(db, commentId, ct);
        var request = new UpdateAnnotationRequest(version, body, null, null, null, null, null);
        return ToolResults.ToJson(Summary(ToolResults.Value<AnnotationResponse>(await CommentActions.UpdateAsync(commentId, request, access, currentUser, db, indexer, notifications, issues, clock, ct))));
    }

    [McpServerTool(Name = "delete_reply", Destructive = true, OpenWorld = false), Description("Delete a reply. Only its author, or a project Admin, can.")]
    public static async Task<string> DeleteReply(
        [Description("Reply id")] Guid replyId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, CancellationToken ct)
    {
        ToolResults.Ok(await CommentActions.DeleteReplyAsync(replyId, null, access, currentUser, db, indexer, clock, ct));
        return "Deleted.";
    }

    private static object Summary(AnnotationResponse a)
    {
        // <@id> mentions as @Name, so assistants read names.
        var names = (a.People ?? []).ToDictionary(p => p.Id, p => p.DisplayName);
        a = a with { Body = Mentions.ToNames(a.Body, names), Replies = a.Replies?.Select(r => r with { Body = Mentions.ToNames(r.Body, names) }).ToList() };
        return SummaryOf(a);
    }

    private static object SummaryOf(AnnotationResponse a) => new
    {
        a.Id, a.ProjectId, a.PageUrl, a.Kind, a.Status, a.Body, Author = a.Author.DisplayName, AuthorFullName = a.Author.FullName, AuthorRole = a.Author.Role,
        Via = a.Via.Length > 0 ? a.Via : null, a.CreatedAt, a.CanEdit,
        Replies = a.Replies?.Select(r => new { r.Id, Author = r.Author.DisplayName, AuthorFullName = r.Author.FullName, r.Body, r.CreatedAt, r.CanDelete }),
        DocLinks = a.DocLinks, MentionedIn = a.MentionedIn,
        a.HasScreenshot,
        Issues = a.Issues?.Select(i => new { Tracker = Domain.Issues.TrackerKinds.Name(i.Kind), i.Key, i.Url, i.State }),
        IssueComments = a.IssueComments?.Select(c => new { Issue = $"{Domain.Issues.TrackerKinds.Name(c.Kind)} {c.IssueKey}", Author = c.AuthorName, c.Body, c.CreatedAt }),
        Context = a.Context is { } c ? new
        {
            c.Browser, c.Os, Viewport = $"{c.ViewportWidth}×{c.ViewportHeight} @{c.DevicePixelRatio}x", c.Zoom, c.Selector, c.ElementHtml,
            ConsoleErrors = c.Console, FailedRequests = c.Network,
        } : null,
    };

    private static async Task<int> VersionOfCommentAsync(PinmeldDbContext db, Guid commentId, CancellationToken ct) =>
        await db.Annotations.Where(a => a.Id == commentId && a.DeletedAt == null).Select(a => (int?)a.Version).SingleOrDefaultAsync(ct)
            ?? throw new McpException("Not found, or you don't have access to it.");
}

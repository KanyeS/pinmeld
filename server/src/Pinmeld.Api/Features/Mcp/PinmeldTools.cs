using System.ComponentModel;
using Pinmeld.Api.Access;
using Pinmeld.Api.Activity;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Diagrams;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Features.Me;
using Pinmeld.Api.Features.Projects;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Notifications;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Pinmeld.Api.Features.Mcp;

/// <summary>
/// What an MCP client (such as Claude) can do in Pinmeld, as the person who signed it in. Every tool goes through the same
/// handlers and access checks as the app, so it can do exactly what that person's role allows.
/// </summary>
[McpServerToolType]
internal static class PinmeldTools
{
    public const string Instructions = """
        Pinmeld is a team's comments on live web pages plus an organisation knowledge base of markdown docs.
        - People belong to organisations; organisations have projects; page comments belong to a project and a page URL.
        - Comments have threads of replies and can be resolved. Comments and docs link each other: [[Doc title]] in a
          comment or doc links a doc; [[comment:<id>]] in a doc links a comment. #tags tag docs.
        - Docs live in folders per organisation and are co-edited live; your edits appear to anyone who has the doc open.
          Each organisation has spaces: General (everyone in it) and one per product (only people with access to that product).
          Docs, boards, kanbans and sites go in General unless you pass productId; put product-specific work in its product's
          space. [[Title]] links prefer a doc in the same space, then General, then other products.
        - Work with docs as with files in a repo. A doc's path is Folder/Sub/Title (no .md). glob_docs finds docs by path pattern
          (Specs/**, **/*checkout*); grep_docs searches their text by regular expression, giving paths and line numbers;
          read_doc and edit_doc take a path instead of docId; read_doc reads long docs a range of lines at a time (offset,
          limit); edit_doc makes several exact replacements in one go (edits). Docs are also resources
          (pinmeld://<organisation>/<space>/<path>.md) that the person can attach. search_docs is the app's word search.
        - A doc titled CLAUDE (or AGENTS) at the top of a space holds the team's instructions for AI assistants there, like a
          repo's CLAUDE.md. Those the person can see are at the end of these instructions; follow them.
        - Products have features (list_features): named parts with the page addresses that belong to them. Comments and
          docs in a product can be in one of its features; put product docs in the feature they're about (featureId).
        - Boards (kind "board" in list_docs) live among the docs: canvases of cards (docs, notes, links, columns) with arrows.
          Read them with read_board and change them with edit_board, not read_doc/edit_doc.
        - Kanbans (kind "kanban") live among the docs too: Jira-style columns of tasks with keys like WEB-12, assignees, due
          dates, tags, sub-tasks and links between tasks. Read one with read_kanban; add and change tasks with create_task and
          update_task; list_tasks finds tasks across kanbans (by default, the person's own open ones). Docs link a task with
          [[task:WEB-12]].
        - Docs draw ```mermaid code blocks as diagrams (Mermaid 12, ELK layout, in the app's colours). In flowcharts, animate an
          arrow by giving it an id and setting animate: `A e1@--> B` then `e1@{ animate: true }` (or `animation: slow`); people
          can also do it with a button. Flowcharts (box by box, along the flow) and sequence diagrams (one message at a
          time) play step by step in the doc, over and over, so write them in the order the story goes. create_doc, edit_doc and read_doc say
          which diagrams can't be drawn and on which doc line (diagramProblems): fix those before you finish (the check reads
          diagrams without drawing them, so it can miss a rare problem only drawing shows). To see a diagram as people do,
          open the doc's url (read_doc and create_doc give it; ?diagram=2 goes to its second diagram) in a browser you can
          take screenshots in, such as the Pinmeld review plugin's (open_page, then screenshot with selector
          [data-diagram="2"]). People download a diagram as PNG, animated GIF or SVG with the buttons on it in the doc. For
          things people will rearrange (brainstorms, maps of work), make a board instead of a diagram.
        - Docs embed more than text: ![[Doc]] and ![[Board]], live charts ![[metric:Name]], database tables ![[table:Source/schema.table]]
          and diagrams ![[schema:Source]], ![[figma:…]] frames, RSS/Atom feeds ![[feed:https://…]], countdowns ![[countdown:2027-01-31 17:00 UTC]]
          and videos that play in the doc ![[video:https://…]] (YouTube, Vimeo, a video file; get_doc_video_upload_url adds one of your own); also > [!note] callouts,
          - [ ] task lists, $maths$, footnotes and ==highlights==. doc_syntax (or the resource pinmeld://help/doc-syntax.md) has
          the details: read it before using these. list_charts gives a space's chart and table names with their embed text;
          never guess them.
        - Docs can hold logic, worked out when read (like Liquid; no loops that can run forever): a header of values at the very
          top (`---`, `plan: pro` lines, `---`), `{{ seats * 8 }}` in text, `{% if plan == "pro" %}`/`{% elif … %}`/`{% else %}`/
          `{% endif %}` and `{% for t in list limit: 5 %}`…`{% else %}`…`{% endfor %}` on lines of their own, and ```json
          data=name blocks. docs("#tag"), tasks("Kanban") and board("Board") list Pinmeld data as the reader sees it, with
          where, sort_by, map, join, len and more. read_doc gives the text as written, not what it comes to.
        - Hosted sites (kind "site") live among the docs too: built prototypes (static files) uploaded as a zip and served
          sandboxed, so people comment on them with the extension like any page. To publish one: create_site (or reuse one from
          list_sites, so the address and its comments stay), get_site_upload_url, then from the person's terminal build it, zip
          the build folder's contents and run the curl command it gives. Report what the checks found and the site's address.
        - Site maps (kind "sitemap") live among the docs too: runs that follow a site's links (from the extension, or on the
          server's crawler) and check each page for broken links and accessibility problems. read_site_map gives a run's routes,
          findings and what changed since the run before; read_site_map_page gives one page with the CSS selectors of the
          elements at fault (or every element, with allElements). run_site_map runs one again on the server (organisation
          Admins and Owners only). People keep checklists on a map's elements, for what a crawl can't check (keyboard use,
          error messages, focus): read_site_map_checklists lists them with their ticks, add_site_map_checks starts or extends
          one, update_site_map_check ticks an item (only once you've tried it and seen it pass) or rewords it. To go through a
          checklist, open the element's page in a browser, try each item, tick what passes, and comment on the element for
          what fails.
        - Products can link Figma files: frames chosen as designs for page addresses. page_designs gives a page's designs and
          read_figma_frame a frame's picture, to compare a build with its design; list_figma_designs lists a product's frames.
          import_figma_site builds a hosted site from a Figma prototype (a page per frame, with its links), to comment on.
        - A person may have a vault (isVault in whoami; open_vault makes it): an organisation only they are ever in, for private
          notes and drafts. Its docs, boards and kanbans work like any organisation's, and [[Title]], [[task:KEY]], ![[Title]]
          (shows a doc inside another), search_docs and list_tasks with reach also reach what they can see in their organisations
          when nothing in the vault matches (list_docs lists those docs under elsewhere). Nothing in a vault is shared or
          invited into. move_doc_to_organization moves a vault doc into an organisation, never the other way: it returns a
          warning first; show it to the person and only move it once they say so. Don't put an organisation's material in the
          vault, or vault notes in an organisation, unless they ask.
        - You act as the signed-in person: you can do what their role allows (Viewers read; Commenters and above reply,
          resolve and edit docs). Start with whoami to see their organisations.
        """;

    /* ------------------------------------------------------------------ who and where */

    [McpServerTool(Name = "whoami", ReadOnly = true), Description("The signed-in person and the organisations they belong to, with their role in each.")]
    public static async Task<string> WhoAmI(CurrentUser currentUser, PinmeldDbContext db, FeatureSwitches features, Demo.DemoPolicy demo, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<MeResponse>(await MeEndpoints.MeAsync(currentUser, db, features, demo, ct)));

    [McpServerTool(Name = "list_projects", ReadOnly = true), Description("Products (projects) in an organisation. Page comments belong to them. myRole is null for products the person can't open yet; they can ask for access in Pinmeld.")]
    public static async Task<string> ListProjects(
        [Description("Organisation id (from whoami)")] Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await ProjectEndpoints.ListAsync(orgId, false, access, db, ct)));

    [McpServerTool(Name = "list_features", ReadOnly = true), Description(
        "A product's features: named parts of it (Checkout in Shop), each with the page addresses that belong to it (urlPatterns, * for any " +
        "characters) and its open comments and docs. New comments go in the feature whose patterns match their page.")]
    public static async Task<string> ListFeatures([Description("Product (project) id")] Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await ProductFeatureEndpoints.ListAsync(projectId, access, db, ct)));

    [McpServerTool(Name = "set_comment_feature", Idempotent = true, OpenWorld = false), Description("Put a comment in one of its product's features (list_features), or in none.")]
    public static async Task<string> SetCommentFeature(
        [Description("Comment id")] Guid commentId, AccessService access, PinmeldDbContext db, CancellationToken ct,
        [Description("Feature id; omit for none")] Guid? featureId = null)
    {
        ToolResults.Value<object>(await ProductFeatureEndpoints.SetCommentFeatureAsync(commentId, new SetCommentFeatureRequest(featureId), access, db, ct));
        return ToolResults.ToJson(new { CommentId = commentId, FeatureId = featureId });
    }

    [McpServerTool(Name = "list_pages", ReadOnly = true), Description("Web pages in a project that have comments, with open and resolved counts, most recently active first.")]
    public static async Task<string> ListPages([Description("Project id")] Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await LiveEndpoints.PagesAsync(projectId, access, db, ct)));

    /* ------------------------------------------------------------------ comments */

    [McpServerTool(Name = "list_comments", ReadOnly = true), Description("The comments on a web page, across the person's projects, with replies and the docs they link.")]
    public static async Task<string> ListComments(
        [Description("The page's address, e.g. https://example.com/pricing")] string url, CurrentUser currentUser, PinmeldDbContext db, Issues.IssueSyncService sync,
        CancellationToken ct)
    {
        var pages = ToolResults.Value<List<LivePageAnnotationsResponse>>(await LiveEndpoints.ListAsync(url, currentUser, db, sync, ct));
        return ToolResults.ToJson(pages.Select(p => new { p.ProjectId, p.PageUrl, Comments = p.Annotations.Select(Summary) }));
    }

    [McpServerTool(Name = "get_comment", ReadOnly = true), Description("One page comment: its text, page, project, replies, and the docs that link it.")]
    public static async Task<string> GetComment([Description("Comment id")] Guid commentId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<AnnotationDetailResponse>(await AnnotationEndpoints.GetAsync(commentId, access, currentUser, db, ct)));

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
        var authors = await AnnotationEndpoints.AuthorsAsync(db, annotations.Select(a => a.AuthorUserId), ct);
        var responses = await AnnotationEndpoints.EnrichAsync(db, [.. annotations.Select(a => AnnotationEndpoints.ToResponse(a, authors, check.Role, userId))], _ => check.Role, userId, ct);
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
            await AnnotationEndpoints.CreateReplyAsync(commentId, new CreateReplyRequest(body), access, currentUser, db, indexer, notifications, issues, clock, ct)));

    [McpServerTool(Name = "set_comment_status", Idempotent = true, OpenWorld = false), Description("Resolve a comment, or reopen it.")]
    public static async Task<string> SetCommentStatus(
        [Description("Comment id")] Guid commentId, [Description("true to resolve, false to reopen")] bool resolved,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, NotificationService notifications, IssueService issues, TimeProvider clock, CancellationToken ct)
    {
        var version = await VersionOfCommentAsync(db, commentId, ct);
        var request = new UpdateAnnotationRequest(version, null, null, resolved ? AnnotationStatus.Resolved : AnnotationStatus.Open, null, null, null);
        return ToolResults.ToJson(Summary(ToolResults.Value<AnnotationResponse>(await AnnotationEndpoints.UpdateAsync(commentId, request, access, currentUser, db, indexer, notifications, issues, clock, ct))));
    }

    [McpServerTool(Name = "edit_comment", OpenWorld = false), Description("Change a comment's text. Only its author, or a project Admin, can.")]
    public static async Task<string> EditComment(
        [Description("Comment id")] Guid commentId, [Description("The new text")] string body,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, NotificationService notifications, IssueService issues, TimeProvider clock, CancellationToken ct)
    {
        var version = await VersionOfCommentAsync(db, commentId, ct);
        var request = new UpdateAnnotationRequest(version, body, null, null, null, null, null);
        return ToolResults.ToJson(Summary(ToolResults.Value<AnnotationResponse>(await AnnotationEndpoints.UpdateAsync(commentId, request, access, currentUser, db, indexer, notifications, issues, clock, ct))));
    }

    [McpServerTool(Name = "delete_reply", Destructive = true, OpenWorld = false), Description("Delete a reply. Only its author, or a project Admin, can.")]
    public static async Task<string> DeleteReply(
        [Description("Reply id")] Guid replyId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, CancellationToken ct)
    {
        ToolResults.Ok(await AnnotationEndpoints.DeleteReplyAsync(replyId, null, access, currentUser, db, indexer, clock, ct));
        return "Deleted.";
    }

    /* ------------------------------------------------------------------ issue trackers */

    [McpServerTool(Name = "list_issue_trackers", ReadOnly = true), Description("The issue trackers (GitHub, GitLab, Forgejo/Gitea, Jira, Linear, Azure DevOps) connected to a project, to create issues in.")]
    public static async Task<string> ListIssueTrackers(
        [Description("Project id")] Guid projectId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, TrackerAccounts accounts, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<List<TrackerChoiceResponse>>(await IssueEndpoints.ChoicesAsync(projectId, access, currentUser, db, accounts, ct)));

    [McpServerTool(Name = "create_issue_from_comment", OpenWorld = true),
     Description("Create an issue in a connected tracker from a comment, with its replies, page and page details. Closing the issue later resolves the comment.")]
    public static async Task<string> CreateIssueFromComment(
        [Description("Comment id")] Guid commentId, [Description("Tracker id, from list_issue_trackers")] Guid trackerId,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct,
        [Description("Issue title; defaults to the comment's first line")] string? title = null,
        [Description("Jira and Azure DevOps: create it under this issue (its key, number or address), as a sub-task or child work item")] string? parent = null,
        [Description("Jira and Azure DevOps: the issue type, from list_issue_types; the tracker's own when empty")] string? type = null) =>
        ToolResults.ToJson(ToolResults.Value<IssueResponse>(
            await IssueEndpoints.CreateIssueAsync(commentId, new CreateIssueRequest(trackerId, title, parent, type), access, currentUser, db, issues, ct)));

    [McpServerTool(Name = "list_issue_types", ReadOnly = true, OpenWorld = true),
     Description("The issue types you can create issues as in a connected Jira or Azure DevOps tracker (empty for the others), and the one to suggest.")]
    public static async Task<string> ListIssueTypes(
        [Description("Project id")] Guid projectId, [Description("Tracker id, from list_issue_trackers")] Guid trackerId,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<IssueTypesResponse>(await IssueEndpoints.TrackerIssueTypesAsync(projectId, trackerId, access, currentUser, db, issues, ct)));

    [McpServerTool(Name = "search_issues", ReadOnly = true, OpenWorld = true),
     Description("Search a connected tracker's open issues by title, to link one to a comment instead of creating a duplicate. An issue's address, number or key finds that issue.")]
    public static async Task<string> SearchIssues(
        [Description("Project id")] Guid projectId, [Description("Tracker id, from list_issue_trackers")] Guid trackerId,
        [Description("Words in the title, or the issue's address, number (#12) or key (ABC-12)")] string query,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct,
        [Description("Search pull requests (GitLab: merge requests) instead of issues: GitHub, GitLab, Forgejo, Azure DevOps")] bool pullRequests = false) =>
        ToolResults.ToJson(ToolResults.Value<List<FoundIssue>>(await IssueEndpoints.SearchIssuesAsync(projectId, trackerId, query, access, currentUser, db, issues, ct, pullRequests)));

    [McpServerTool(Name = "link_issue_to_comment", OpenWorld = true),
     Description("Link an issue that already exists to a comment. By default also posts the comment (with its replies, page and details) on the issue. The issue's comments then show in the comment's thread, and closing it resolves the comment.")]
    public static async Task<string> LinkIssueToComment(
        [Description("Comment id")] Guid commentId, [Description("Tracker id, from list_issue_trackers")] Guid trackerId,
        [Description("The issue's address, number (#12) or key (ABC-12)")] string issue,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct,
        [Description("Post the comment on the issue (default true)")] bool addComment = true) =>
        ToolResults.ToJson(ToolResults.Value<IssueResponse>(
            await IssueEndpoints.LinkIssueAsync(commentId, new LinkIssueRequest(trackerId, issue, addComment), access, currentUser, db, issues, ct)));

    [McpServerTool(Name = "link_pull_request_to_comment", OpenWorld = true),
     Description("Link a pull request (GitLab: merge request) to a comment: GitHub, GitLab, Forgejo, Azure DevOps. Merging it resolves the comment. By default the comment is listed in the summary Pinmeld keeps on the pull request.")]
    public static async Task<string> LinkPullRequestToComment(
        [Description("Comment id")] Guid commentId, [Description("Tracker id, from list_issue_trackers")] Guid trackerId,
        [Description("The pull request's address or number (#12, !12)")] string pullRequest,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct,
        [Description("List the comment in the pull request's Pinmeld summary (default true)")] bool inSummary = true) =>
        ToolResults.ToJson(ToolResults.Value<IssueResponse>(
            await IssueEndpoints.LinkIssueAsync(commentId, new LinkIssueRequest(trackerId, pullRequest, inSummary, PullRequest: true), access, currentUser, db, issues, ct)));

    /* ------------------------------------------------------------------ docs: reading */

    [McpServerTool(Name = "list_docs", ReadOnly = true), Description(
        "An organisation's docs and folders that the person can see, with each doc's tags. Docs are in spaces: the organisation's General " +
        "space (projectId null) and one per product (spaces lists them, with their folders).")]
    public static async Task<string> ListDocs([Description("Organisation id")] Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<DocTreeResponse>(await DocEndpoints.TreeAsync(orgId, access, db, ct)));

    [McpServerTool(Name = "search_docs", ReadOnly = true), Description("Full-text search of an organisation's docs. Every word must match (as a prefix). Matches are marked **like this** in the snippets.")]
    public static async Task<string> SearchDocs(
        [Description("Organisation id")] Guid orgId, [Description("Words to find")] string query, AccessService access, PinmeldDbContext db, DocIndexer indexer, CancellationToken ct)
    {
        var results = ToolResults.Value<List<DocSearchResultResponse>>(await DocEndpoints.SearchAsync(orgId, query, access, db, indexer, ct));
        return ToolResults.ToJson(results.Select(r => r with { Snippet = r.Snippet.Replace("\u0002", "**", StringComparison.Ordinal).Replace("\u0003", "**", StringComparison.Ordinal) }));
    }

    [McpServerTool(Name = "read_doc", ReadOnly = true), Description(
        "A doc's current markdown (including edits people are making right now), with its path, its address in Pinmeld (url), its tags, " +
        "the docs and comments it links, what links to it, and any of its diagrams that can't be drawn (diagramProblems). Name it by docId " +
        "or by path. Long docs come 2000 lines at a time: offset and limit read a range of lines (lines says which), as grep_docs's line numbers.")]
    public static async Task<string> ReadDoc(
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocText text, DiagramChecker diagrams, DocFiles files,
        IHttpContextAccessor http, CancellationToken ct,
        [Description("Doc id; or give path instead")] Guid? docId = null,
        [Description(PathHelp)] string? path = null, [Description(SpaceHelp)] string? space = null, [Description(OrgIdHelp)] Guid? orgId = null,
        [Description("The first line to read, counted from 1")] int? offset = null,
        [Description("How many lines to read (at most 2000)")] int? limit = null)
    {
        var id = await DocIdAsync(docId, path, space, orgId, files, ct);
        var info = ToolResults.Value<DocResponse>(await DocEndpoints.GetAsync(id, access, currentUser, db, ct));
        var markdown = await text.ReadAsync(id, ct) ?? throw new McpException("Not found, or you don't have access to it.");
        var report = await diagrams.CheckAsync(markdown, ct);

        // Whole when it fits and no range was asked for, so the markdown is exactly what edit_doc changes.
        const int MaxLines = 2000;
        var all = markdown.Split('\n');
        object? range = null;
        if (offset is not null || limit is not null || all.Length > MaxLines)
        {
            var from = Math.Clamp(offset ?? 1, 1, Math.Max(all.Length, 1));
            var count = Math.Clamp(limit ?? MaxLines, 1, MaxLines);
            var to = Math.Min(all.Length, from + count - 1);
            markdown = string.Join('\n', all[(from - 1)..to]);
            range = new { From = from, To = to, Total = all.Length, More = to < all.Length ? $"Lines {to + 1} to {all.Length} aren't shown: read on with offset {to + 1}." : null };
        }

        return ToolResults.ToJson(new
        {
            info.Id, info.OrganizationId, info.Folder, info.Title, Path = info.Folder.Length > 0 ? $"{info.Folder}/{info.Title}" : info.Title,
            Space = info.ProjectName ?? "General", info.Tags, info.UpdatedAt, info.UpdatedBy, info.CanEdit,
            Url = DocUrl(http, info.OrganizationId, info.Id),
            Lines = range,
            Markdown = markdown,
            DiagramProblems = report.Problems.Count > 0 ? report.Problems : null,
            LinksTo = info.Links, LinksToComments = info.CommentLinks,
            LinkedFrom = info.Backlinks.Select(d => new { d.Id, d.Folder, d.Title }),
            LinkedFromComments = info.CommentBacklinks,
        });
    }

    [McpServerTool(Name = "doc_history", ReadOnly = true), Description("Who created, edited, renamed, moved or deleted a doc, and when.")]
    public static async Task<string> DocHistory([Description("Doc id")] Guid docId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await DocEndpoints.HistoryAsync(docId, access, db, ct)));

    [McpServerTool(Name = "list_tags", ReadOnly = true), Description("The #tags used in an organisation's docs, with how many docs have each.")]
    public static async Task<string> ListTags([Description("Organisation id")] Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await DocEndpoints.TagsAsync(orgId, access, db, ct)));

    [McpServerTool(Name = "recent_activity", ReadOnly = true), Description("Recent activity the person can see, newest first: comments and replies, docs, and (for admins) sign-ins and errors.")]
    public static async Task<string> RecentActivity(
        CurrentUser currentUser, PinmeldDbContext db, FeatureSwitches features, CancellationToken ct,
        [Description("Only one kind: comments, docs, signins or errors")] string? kind = null, [Description("How many, at most 100 (default 30)")] int? limit = null) =>
        ToolResults.ToJson(ToolResults.Value<ActivityResponse>(await ActivityEndpoints.ListAsync(kind, null, null, Math.Clamp(limit ?? 30, 1, 100), currentUser, db, features, ct)).Items);

    /* ------------------------------------------------------------------ docs: changing */

    [McpServerTool(Name = "create_doc", OpenWorld = false), Description("Create a doc in an organisation, optionally with markdown. Titles are unique per folder and can't contain [ ] | # / \\ or ^. Says which of its mermaid diagrams can't be drawn, if any (diagramProblems).")]
    public static async Task<string> CreateDoc(
        [Description("Organisation id")] Guid orgId, [Description("Title")] string title,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, DocText text, TimeProvider clock, FeatureSwitches features,
        DiagramChecker diagrams, IHttpContextAccessor http, CancellationToken ct,
        [Description("Folder path, e.g. Research/Interviews; empty for the top level")] string? folder = null, [Description("Markdown to start with")] string? content = null,
        [Description("Product id (from list_projects) whose space it goes in, so only people with access to that product see it; omit for the organisation's General space")] Guid? productId = null,
        [Description("With productId: the feature of that product it's about (from list_features)")] Guid? featureId = null)
    {
        var created = ToolResults.Value<DocSummaryResponse>(await DocEndpoints.CreateAsync(orgId, new CreateDocRequest(folder, title, ProjectId: productId, FeatureId: featureId), access, currentUser, db, indexer, clock, features, ct));
        var url = DocUrl(http, orgId, created.Id);
        if (string.IsNullOrEmpty(content))
        {
            return ToolResults.ToJson(new { created.Id, created.Folder, created.Title, created.Kind, Url = url });
        }

        await text.EditAsync(created.Id, currentUser.Id!.Value, before => [new TextEdit(0, before.Length, content)], ct);
        var report = await diagrams.CheckAsync(content, ct);
        return ToolResults.ToJson(new
        {
            created.Id, created.Folder, created.Title, created.Kind, Url = url,
            DiagramProblems = report.Problems.Count > 0 ? report.Problems : null,
        });
    }

    [McpServerTool(Name = "edit_doc", OpenWorld = false), Description(
        "Change a doc's markdown, named by docId or by path. Modes: replace_text swaps `find` (which must appear exactly once) for `text`; " +
        "append adds `text` at the end on a new line; replace_all replaces the whole doc with `text`. Or, instead of mode, give `edits`: " +
        "several find/text replacements made in order, each `find` appearing exactly once when its turn comes; all are made, or none. " +
        "Read the doc first. People editing it see the change live. The answer says which of the doc's mermaid diagrams can't be drawn, if any.")]
    public static async Task<string> EditDoc(
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocText docText, DiagramChecker diagrams, DocFiles files, CancellationToken ct,
        [Description("Doc id; or give path instead")] Guid? docId = null,
        [Description(PathHelp)] string? path = null, [Description(SpaceHelp)] string? space = null, [Description(OrgIdHelp)] Guid? orgId = null,
        [Description("replace_text, append or replace_all; leave it out when giving edits")] string? mode = null,
        [Description("The new text")] string? text = null,
        [Description("For replace_text: the exact text to replace")] string? find = null,
        [Description("Instead of mode: replacements to make in order, all or none")] IReadOnlyList<DocReplacement>? edits = null)
    {
        Func<string, IReadOnlyList<TextEdit>> plan = edits is { Count: > 0 }
            ? mode is null or "replace_text" ? before => [Minimal(before, ReplaceEach(before, edits))] : throw new McpException("Give either mode or edits, not both.")
            : text is null ? throw new McpException("Give text (with mode), or edits.")
            : mode switch
            {
                "replace_all" => before => [Minimal(before, text)],
                "append" => before => [new TextEdit(before.Length, 0, (before.Length == 0 || before.EndsWith('\n') ? "" : "\n") + text)],
                "replace_text" => before => [ReplaceOnce(before, find, text)],
                _ => throw new McpException("mode must be replace_text, append or replace_all (or give edits)."),
            };
        var id = await DocIdAsync(docId, path, space, orgId, files, ct);
        await RequireEditAsync(id, access, db, ct);
        var kind = await db.Docs.Where(d => d.Id == id).Select(d => d.Kind).FirstOrDefaultAsync(ct);
        if (kind == DocKinds.Board)
        {
            throw new McpException("That's a board, not a doc: change it with edit_board (and read it with read_board).");
        }

        if (kind == DocKinds.Kanban)
        {
            throw new McpException("That's a kanban, not a doc: change its tasks with create_task and update_task (and list them with list_tasks).");
        }

        if (kind == DocKinds.Site)
        {
            throw new McpException("That's a hosted site, not a doc: it has no text to edit. New versions are uploaded in Pinmeld.");
        }

        if (kind == DocKinds.SiteMap)
        {
            throw new McpException("That's a site map, not a doc: it has no text to edit. Read what its runs found with read_site_map and read_site_map_page.");
        }

        var result = await docText.EditAsync(id, currentUser.Id!.Value, plan, ct) ?? throw new McpException("Not found, or you don't have access to it.");
        return $"Saved. The doc is now {result.Length} characters." + DiagramNote(await diagrams.CheckAsync(result, ct));
    }

    /* ------------------------------------------------------------------ boards */

    [McpServerTool(Name = "create_board", OpenWorld = false), Description(
        "Create an empty board in an organisation: a canvas of cards (docs, notes, links, columns) with arrows between them. " +
        "Then add to it with edit_board. Titles are unique per folder, like docs'.")]
    public static async Task<string> CreateBoard(
        [Description("Organisation id")] Guid orgId, [Description("Title")] string title,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, FeatureSwitches features,
        CancellationToken ct, [Description("Folder path, e.g. Research/Interviews; empty for the top level")] string? folder = null,
        [Description("Product id (from list_projects) whose space it goes in, so only people with access to that product see it; omit for the organisation's General space")] Guid? productId = null)
    {
        var created = ToolResults.Value<DocSummaryResponse>(
            await DocEndpoints.CreateAsync(orgId, new CreateDocRequest(folder, title, DocKinds.Board, ProjectId: productId), access, currentUser, db, indexer, clock, features, ct));
        return ToolResults.ToJson(new { created.Id, created.Folder, created.Title, created.Kind });
    }

    [McpServerTool(Name = "read_board", ReadOnly = true), Description(
        "A board's cards and arrows as they are now (including changes people are making right now). Cards have an id, a type " +
        "(doc, note, link, column, image, task), a position and size, and the column they're in (positions inside a column are relative " +
        "to it). Doc cards name their doc; notes have their text. docLinks are arrows the board draws because one doc links another.")]
    public static async Task<string> ReadBoard([Description("Board id")] Guid boardId, AccessService access, BoardEditor boards, CancellationToken ct)
    {
        var check = await access.CheckDocAsync(boardId.AsDoc(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            ToolResults.Ok(check.Denied!);
        }

        var board = await boards.ReadAsync(boardId, check.Access!.Role.Grants(Permission.Comment), ct)
            ?? throw new McpException("That isn't a board, or you don't have access to it. Docs are read with read_doc.");
        return ToolResults.ToJson(board);
    }

    [McpServerTool(Name = "edit_board", OpenWorld = false), Description(
        "Change a board with a list of operations, applied in order as one change (people with it open see it at once; one undo " +
        "reverts it). add_doc puts a doc on it (by id, title or Folder/Title); add_note adds a sticky note; add_link a web page; " +
        "add_column a column, and add_* with column puts the card into one (cards stack top to bottom in it). move, update and " +
        "remove change cards (or an arrow's label, or remove an arrow); connect draws an arrow from one card to another, with an " +
        "optional label. Give new cards a ref to use them in later operations of the same call. Leave out x and y and new cards " +
        "are laid out tidily beside what's there. Read the board first when changing what's on it.")]
    public static async Task<string> EditBoard(
        [Description("Board id")] Guid boardId, [Description("The changes, in order")] IReadOnlyList<BoardOperation> operations,
        AccessService access, PinmeldDbContext db, BoardEditor boards, CancellationToken ct)
    {
        await RequireEditAsync(boardId, access, db, ct);
        try
        {
            var result = await boards.EditAsync(boardId, operations, ct) ?? throw new McpException("Not found, or you don't have access to it.");
            return ToolResults.ToJson(result);
        }
        catch (InvalidOperationException e)
        {
            throw new McpException(e.Message);
        }
    }

    [McpServerTool(Name = "rename_or_move_doc", OpenWorld = false), Description(
        "Rename a doc, move it to another folder, and/or move it to another space: a product's (only people with access to that product see it) " +
        "or the organisation's General space. [[Links]] to it in other docs and in comments are updated. It stays in its organisation: " +
        "to move a doc from the person's vault into an organisation, use move_doc_to_organization.")]
    public static async Task<string> RenameOrMoveDoc(
        [Description("Doc id")] Guid docId,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, DocText docText, TimeProvider clock, CancellationToken ct,
        [Description("New title (omit to keep)")] string? title = null, [Description("New folder path (omit to keep; empty for the top level)")] string? folder = null,
        [Description("Move it to this space: a product id (from list_projects), or \"general\" (omit to keep)")] string? space = null)
    {
        if (!(await access.CheckDocAsync(docId.AsDoc(), Domain.Authorization.Permission.View, ct)).IsAllowed)
        {
            throw new McpException("Not found, or you don't have access to it.");
        }

        if (space is { Length: > 0 })
        {
            Guid? target = space.Equals("general", StringComparison.OrdinalIgnoreCase) ? null
                : Guid.TryParse(space, out var productId) ? productId : throw new McpException("space is a product id, or \"general\".");
            var version = await db.Docs.AsNoTracking().Where(d => d.Id == docId).Select(d => d.Version).SingleAsync(ct);
            ToolResults.Value<DocChangedResponse>(await DocEndpoints.MoveSpaceAsync(docId, new MoveDocSpaceRequest(version, target), access, currentUser, db, indexer, clock, ct));
            if (title is null && folder is null)
            {
                var moved = await db.Docs.AsNoTracking().Where(d => d.Id == docId).Select(d => new { d.Id, d.Folder, d.Title, d.ProjectId }).SingleAsync(ct);
                return ToolResults.ToJson(new { moved.Id, moved.Folder, moved.Title, ProductId = moved.ProjectId, UpdatedLinksIn = 0 });
            }
        }

        var before = await db.Docs.AsNoTracking().Where(d => d.Id == docId && d.DeletedAt == null).Select(d => new { d.Version, d.Folder, d.Title, d.PathKey, d.TitleKey }).SingleOrDefaultAsync(ct)
            ?? throw new McpException("Not found, or you don't have access to it.");
        var changed = ToolResults.Value<DocChangedResponse>(
            await DocEndpoints.UpdateAsync(docId, new UpdateDocRequest(before.Version, title, folder), access, currentUser, db, indexer, docText, clock, ct));

        // Other docs that linked the old name: rewrite their links (comments were rewritten by the update itself).
        var after = changed.Doc;
        foreach (var linking in changed.RelinkDocs)
        {
            await docText.EditAsync(linking, currentUser.Id!.Value, current =>
            {
                var rewritten = DocMarkdown.RewriteLinks(current, link => link.Key!.Contains('/', StringComparison.Ordinal)
                    ? link.Key == before.PathKey ? (after.Folder.Length > 0 ? $"{after.Folder}/{after.Title}" : after.Title) : null
                    : link.Key == before.TitleKey && !string.Equals(before.Title, after.Title, StringComparison.Ordinal) ? after.Title : null);
                return rewritten == current ? [] : [Minimal(current, rewritten)];
            }, ct);
        }

        return ToolResults.ToJson(new { after.Id, after.Folder, after.Title, ProductId = after.ProjectId, UpdatedLinksIn = changed.RelinkDocs.Count });
    }

    [McpServerTool(Name = "open_vault", Idempotent = true, OpenWorld = false), Description(
        "The person's vault: an organisation only they are ever in, for private notes and drafts that can link to and show what they can see in " +
        "their organisations. Made the first time; after that, the same one. Its id works as orgId in every doc tool.")]
    public static async Task<string> OpenVault(CurrentUser currentUser, PinmeldDbContext db, Auditing.AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<MyOrganization>(await MeEndpoints.OpenVaultAsync(currentUser, db, audit, clock, ct)));

    [McpServerTool(Name = "move_doc_to_organization", Destructive = true, OpenWorld = false), Description(
        "Move a doc, board or kanban from the person's vault into one of their organisations (into General, or a product's space), with its " +
        "history, links and tasks. It can't be moved back, and everyone who can see that space will see it and its history. Call it without " +
        "acknowledged first: it moves nothing and returns what would change (warnings) and what stops it (blockers). Show the warnings to " +
        "the person, and call it again with acknowledged true only once they've agreed.")]
    public static async Task<string> MoveDocToOrganization(
        [Description("Doc id (in the vault)")] Guid docId, [Description("The organisation to move it to (from whoami)")] Guid organizationId,
        AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, DocEditBuffer edits, Auditing.AuditLog audit, TimeProvider clock,
        IHttpContextAccessor http, CancellationToken ct,
        [Description("A product id (from list_projects) for its space; omit for General")] Guid? productId = null,
        [Description("True once the person has read the warnings and wants it moved")] bool acknowledged = false)
    {
        var preview = ToolResults.Value<MovePreviewResponse>(await DocMoveEndpoints.PreviewAsync(docId, organizationId, productId, access, db, ct));
        if (!acknowledged || preview.Blockers.Count > 0)
        {
            return ToolResults.ToJson(new
            {
                Moved = false, preview.Title, preview.Destination, preview.Warnings, preview.Blockers,
                Next = preview.Blockers.Count > 0
                    ? "It can't be moved as it is: tell the person what blocks it."
                    : "Nothing has moved. Show these warnings to the person; if they still want it moved, call again with acknowledged: true.",
            });
        }

        var version = await db.Docs.AsNoTracking().Where(d => d.Id == docId).Select(d => d.Version).SingleAsync(ct);
        var moved = ToolResults.Value<DocChangedResponse>(await DocMoveEndpoints.MoveAsync(
            docId, new MoveToOrganizationRequest(organizationId, productId, version, true), access, currentUser, db, indexer, edits, audit, clock, ct));
        return ToolResults.ToJson(new
        {
            Moved = true, moved.Doc.Id, moved.Doc.OrganizationId, moved.Doc.Folder, moved.Doc.Title, Space = moved.Doc.ProjectName ?? "General",
            Url = DocUrl(http, moved.Doc.OrganizationId, moved.Doc.Id),
        });
    }

    [McpServerTool(Name = "delete_doc", Destructive = true, OpenWorld = false), Description("Delete a doc. Links to it show as missing; its history is kept, and it can be restored from Deleted docs in the docs sidebar.")]
    public static async Task<string> DeleteDoc(
        [Description("Doc id")] Guid docId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, DocEditBuffer edits, TimeProvider clock,
        CancellationToken ct)
    {
        var version = await db.Docs.Where(d => d.Id == docId && d.DeletedAt == null).Select(d => (int?)d.Version).SingleOrDefaultAsync(ct)
            ?? throw new McpException("Not found, or you don't have access to it.");
        ToolResults.Ok(await DocEndpoints.DeleteAsync(docId, version, access, currentUser, db, indexer, edits, clock, ct));
        return "Deleted.";
    }

    /* ------------------------------------------------------------------ diagrams */

    /// <summary>The doc's page in the viewer.</summary>
    private static string DocUrl(IHttpContextAccessor http, Guid orgId, Guid docId) =>
        $"{(http.HttpContext is { } context ? McpResource.Origin(context.Request) : "")}/orgs/{orgId}/docs/{docId}";

    /// <summary>What an edit's answer says about the doc's diagrams: the ones that can't be drawn, and where.</summary>
    private static string DiagramNote(DiagramReport report)
    {
        if (report.Problems.Count == 0)
        {
            return "";
        }

        var lines = report.Problems.Select(p => $"- Diagram {p.Diagram}, doc line {p.Line}: {p.Message}");
        return "\nThese diagrams can't be drawn, so readers see an error instead; fix them:\n" + string.Join('\n', lines);
    }

    /* ------------------------------------------------------------------ helpers */

    /// <summary>Tools that work on issue trackers: hidden and refused while they're turned off.</summary>
    public static readonly HashSet<string> IssueTools = new(StringComparer.Ordinal) { "list_issue_trackers", "create_issue_from_comment", "search_issues", "link_issue_to_comment" };

    /// <summary>Tools that work on docs: hidden and refused while docs are turned off.</summary>
    public static readonly HashSet<string> DocTools = new(StringComparer.Ordinal)
    {
        "list_docs", "search_docs", "read_doc", "doc_history", "list_tags", "create_doc", "edit_doc", "rename_or_move_doc", "delete_doc",
        "create_board", "read_board", "edit_board", "render_diagram",
    };

    /// <summary>Tools that work on boards: hidden and refused while boards (or docs) are turned off.</summary>
    public static readonly HashSet<string> BoardTools = new(StringComparer.Ordinal) { "create_board", "read_board", "edit_board" };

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

    /// <summary>Editing a doc's text needs Commenter or above in its organisation, or in one it's shared with for editing, as in the app.</summary>
    private static async Task RequireEditAsync(Guid docId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            ToolResults.Ok(check.Denied!);
        }
    }

    private const string PathHelp = "Instead of docId: the doc's path, Folder/Sub/Title (as glob_docs and grep_docs give it), or its title alone if that's unique";
    private const string SpaceHelp = "With path: its space (a product's name or id, or general), when the same path is in more than one";
    private const string OrgIdHelp = "With path: the organisation id (from whoami; their vault is one too); needed only if the person is in more than one organisation";

    /// <summary>The doc a tool names, by id or by path.</summary>
    private static async Task<Guid> DocIdAsync(Guid? docId, string? path, string? space, Guid? orgId, DocFiles files, CancellationToken ct) =>
        docId ?? (path is { Length: > 0 }
            ? (await files.ResolveAsync(await files.OrganizationAsync(orgId, ct), path, space, ct)).Id
            : throw new McpException("Give docId, or the doc's path."));

    /// <summary>The text after each replacement in turn; throws, naming the one that can't be made, so none are.</summary>
    private static string ReplaceEach(string text, IReadOnlyList<DocReplacement> edits)
    {
        for (var i = 0; i < edits.Count; i++)
        {
            TextEdit edit;
            try
            {
                edit = ReplaceOnce(text, edits[i].Find, edits[i].Text ?? "");
            }
            catch (McpException e)
            {
                throw new McpException($"Edit {i + 1} of {edits.Count}: {e.Message} Nothing was changed.");
            }

            text = string.Concat(text.AsSpan(0, edit.Index), edit.Insert, text.AsSpan(edit.Index + edit.Delete));
        }

        return text;
    }

    private static TextEdit ReplaceOnce(string text, string? find, string replacement)
    {
        if (string.IsNullOrEmpty(find))
        {
            throw new McpException("replace_text needs `find`: the exact text to replace.");
        }

        var first = text.IndexOf(find, StringComparison.Ordinal);
        if (first < 0)
        {
            throw new McpException("`find` isn't in the doc. Read it again: someone may have just changed it.");
        }

        if (text.IndexOf(find, first + 1, StringComparison.Ordinal) >= 0)
        {
            throw new McpException("`find` appears more than once. Include more of the surrounding text so it's unique.");
        }

        return new TextEdit(first, find.Length, replacement);
    }

    /// <summary>
    /// The smallest single edit that turns <paramref name="before"/> into <paramref name="after"/>: only the changed middle is
    /// replaced, so people editing elsewhere in the doc keep their place.
    /// </summary>
    internal static TextEdit Minimal(string before, string after)
    {
        var prefix = 0;
        while (prefix < before.Length && prefix < after.Length && before[prefix] == after[prefix])
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < before.Length - prefix && suffix < after.Length - prefix && before[^(suffix + 1)] == after[^(suffix + 1)])
        {
            suffix++;
        }

        // Don't split a surrogate pair (an emoji) in two.
        if (prefix > 0 && char.IsHighSurrogate(before[prefix - 1]))
        {
            prefix--;
        }

        if (suffix > 0 && char.IsLowSurrogate(before[^suffix]))
        {
            suffix--;
        }

        return new TextEdit(prefix, before.Length - prefix - suffix, after[prefix..^suffix]);
    }
}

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

    [McpServerTool(Name = "whoami", ReadOnly = true), Description("The signed-in person and the organisations they belong to, with their role in each.")]
    public static async Task<string> WhoAmI(CurrentUser currentUser, PinmeldDbContext db, FeatureSwitches features, Demo.DemoPolicy demo, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<MeResponse>(await MyAccount.MeAsync(currentUser, db, features, demo, ct)));

    [McpServerTool(Name = "list_projects", ReadOnly = true), Description("Products (projects) in an organisation. Page comments belong to them. myRole is null for products the person can't open yet; they can ask for access in Pinmeld.")]
    public static async Task<string> ListProjects(
        [Description("Organisation id (from whoami)")] Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await ProjectStore.ListAsync(orgId, false, access, db, ct)));

    [McpServerTool(Name = "list_features", ReadOnly = true), Description(
        "A product's features: named parts of it (Checkout in Shop), each with the page addresses that belong to it (urlPatterns, * for any " +
        "characters) and its open comments and docs. New comments go in the feature whose patterns match their page.")]
    public static async Task<string> ListFeatures([Description("Product (project) id")] Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await ProductFeatures.ListAsync(projectId, access, db, ct)));

    [McpServerTool(Name = "list_pages", ReadOnly = true), Description("Web pages in a project that have comments, with open and resolved counts, most recently active first.")]
    public static async Task<string> ListPages([Description("Project id")] Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await LivePages.InProjectAsync(projectId, access, db, ct)));

    [McpServerTool(Name = "recent_activity", ReadOnly = true), Description("Recent activity the person can see, newest first: comments and replies, docs, and (for admins) sign-ins and errors.")]
    public static async Task<string> RecentActivity(
        CurrentUser currentUser, PinmeldDbContext db, FeatureSwitches features, CancellationToken ct,
        [Description("Only one kind: comments, docs, signins or errors")] string? kind = null, [Description("How many, at most 100 (default 30)")] int? limit = null) =>
        ToolResults.ToJson(ToolResults.Value<ActivityResponse>(await ActivityFeed.ListAsync(kind, null, null, Math.Clamp(limit ?? 30, 1, 100), currentUser, db, features, ct)).Items);

    [McpServerTool(Name = "open_vault", Idempotent = true, OpenWorld = false), Description(
        "The person's vault: an organisation only they are ever in, for private notes and drafts that can link to and show what they can see in " +
        "their organisations. Made the first time; after that, the same one. Its id works as orgId in every doc tool.")]
    public static async Task<string> OpenVault(CurrentUser currentUser, PinmeldDbContext db, Auditing.AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<MyOrganization>(await MyAccount.OpenVaultAsync(currentUser, db, audit, clock, ct)));
}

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

/// <summary>Docs, for an assistant: reading, finding, writing and moving them.</summary>
[McpServerToolType]
internal static class DocTools
{
    [McpServerTool(Name = "list_docs", ReadOnly = true), Description(
        "An organisation's docs and folders that the person can see, with each doc's tags. Docs are in spaces: the organisation's General " +
        "space (projectId null) and one per product (spaces lists them, with their folders).")]
    public static async Task<string> ListDocs([Description("Organisation id")] Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<DocTreeResponse>(await DocQueries.TreeAsync(orgId, access, db, ct)));

    [McpServerTool(Name = "search_docs", ReadOnly = true), Description("Full-text search of an organisation's docs. Every word must match (as a prefix). Matches are marked **like this** in the snippets.")]
    public static async Task<string> SearchDocs(
        [Description("Organisation id")] Guid orgId, [Description("Words to find")] string query, AccessService access, PinmeldDbContext db, DocIndexer indexer, CancellationToken ct)
    {
        var results = ToolResults.Value<List<DocSearchResultResponse>>(await DocQueries.SearchAsync(orgId, query, access, db, indexer, ct));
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
        var info = ToolResults.Value<DocResponse>(await DocQueries.GetAsync(id, access, currentUser, db, ct));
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
        ToolResults.ToJson(ToolResults.Value<object>(await DocQueries.HistoryAsync(docId, access, db, ct)));

    [McpServerTool(Name = "list_tags", ReadOnly = true), Description("The #tags used in an organisation's docs, with how many docs have each.")]
    public static async Task<string> ListTags([Description("Organisation id")] Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct) =>
        ToolResults.ToJson(ToolResults.Value<object>(await DocTags.ListAsync(orgId, access, db, ct)));

    [McpServerTool(Name = "create_doc", OpenWorld = false), Description("Create a doc in an organisation, optionally with markdown. Titles are unique per folder and can't contain [ ] | # / \\ or ^. Says which of its mermaid diagrams can't be drawn, if any (diagramProblems).")]
    public static async Task<string> CreateDoc(
        [Description("Organisation id")] Guid orgId, [Description("Title")] string title,
        DocCreator docs, CurrentUser currentUser, DocText text, DiagramChecker diagrams, IHttpContextAccessor http, CancellationToken ct,
        [Description("Folder path, e.g. Research/Interviews; empty for the top level")] string? folder = null, [Description("Markdown to start with")] string? content = null,
        [Description("Product id (from list_projects) whose space it goes in, so only people with access to that product see it; omit for the organisation's General space")] Guid? productId = null,
        [Description("With productId: the feature of that product it's about (from list_features)")] Guid? featureId = null)
    {
        var created = ToolResults.Value<DocSummaryResponse>(await docs.CreateAsync(orgId, new CreateDocRequest(folder, title, ProjectId: productId, FeatureId: featureId), ct));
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
            ? mode is null or "replace_text" ? before => [TextEdit.Between(before, ReplaceEach(before, edits))] : throw new McpException("Give either mode or edits, not both.")
            : text is null ? throw new McpException("Give text (with mode), or edits.")
            : mode switch
            {
                "replace_all" => before => [TextEdit.Between(before, text)],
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
            ToolResults.Value<DocChangedResponse>(await DocChanges.MoveSpaceAsync(docId, new MoveDocSpaceRequest(version, target), access, currentUser, db, indexer, clock, ct));
            if (title is null && folder is null)
            {
                var moved = await db.Docs.AsNoTracking().Where(d => d.Id == docId).Select(d => new { d.Id, d.Folder, d.Title, d.ProjectId }).SingleAsync(ct);
                return ToolResults.ToJson(new { moved.Id, moved.Folder, moved.Title, ProductId = moved.ProjectId, UpdatedLinksIn = 0 });
            }
        }

        var before = await db.Docs.AsNoTracking().Where(d => d.Id == docId && d.DeletedAt == null).Select(d => new { d.Version, d.Folder, d.Title, d.PathKey, d.TitleKey }).SingleOrDefaultAsync(ct)
            ?? throw new McpException("Not found, or you don't have access to it.");
        var changed = ToolResults.Value<DocChangedResponse>(
            await DocChanges.UpdateAsync(docId, new UpdateDocRequest(before.Version, title, folder), access, currentUser, db, indexer, docText, clock, ct));

        // Other docs that linked the old name: rewrite their links (comments were rewritten by the update itself).
        var after = changed.Doc;
        foreach (var linking in changed.RelinkDocs)
        {
            await docText.EditAsync(linking, currentUser.Id!.Value, current =>
            {
                var rewritten = DocMarkdown.RewriteLinks(current, link => link.Key!.Contains('/', StringComparison.Ordinal)
                    ? link.Key == before.PathKey ? (after.Folder.Length > 0 ? $"{after.Folder}/{after.Title}" : after.Title) : null
                    : link.Key == before.TitleKey && !string.Equals(before.Title, after.Title, StringComparison.Ordinal) ? after.Title : null);
                return rewritten == current ? [] : [TextEdit.Between(current, rewritten)];
            }, ct);
        }

        return ToolResults.ToJson(new { after.Id, after.Folder, after.Title, ProductId = after.ProjectId, UpdatedLinksIn = changed.RelinkDocs.Count });
    }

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
        var preview = ToolResults.Value<MovePreviewResponse>(await DocMover.PreviewAsync(docId, organizationId, productId, access, db, ct));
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
        var moved = ToolResults.Value<DocChangedResponse>(await DocMover.MoveAsync(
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
        ToolResults.Ok(await DocChanges.DeleteAsync(docId, version, access, currentUser, db, indexer, edits, clock, ct));
        return "Deleted.";
    }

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

    /// <summary>Tools that work on docs: hidden and refused while docs are turned off.</summary>
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal)
    {
        "list_docs", "search_docs", "read_doc", "doc_history", "list_tags", "create_doc", "edit_doc", "rename_or_move_doc", "delete_doc",
        "create_board", "read_board", "edit_board", "render_diagram",
    };

    /// <summary>Editing a doc's text needs Commenter or above in its organisation, or in one it's shared with for editing, as in the app.</summary>
    internal static async Task RequireEditAsync(Guid docId, AccessService access, PinmeldDbContext db, CancellationToken ct)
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
}

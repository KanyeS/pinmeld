using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Docs;

/// <param name="DisplayName">The name they chose to be shown as, or their real name.</param>
/// <param name="FullName">Their real name, from their sign-in provider (shown on hover).</param>
public sealed record DocActor(Guid Id, string DisplayName, string? FullName = null);

/// <param name="Icon">A Lucide icon name chosen for the doc, or null for the default.</param>
/// <param name="Color">The icon's colour, <c>#rrggbb</c>, or null for the theme's.</param>
/// <param name="Kind">A markdown doc, a board of cards, or a kanban of tasks.</param>
/// <param name="ProjectId">The product whose space it's in, or null for General.</param>
/// <param name="FeatureId">The feature of that product it's about, or null.</param>
/// <param name="IsLocked">Whether it's locked: only Managers and above in its space can change it.</param>
/// <param name="IsTemplate">Whether it's a template, offered when adding a doc.</param>
public sealed record DocSummaryResponse(
    Guid Id, string Folder, string Title, DateTime UpdatedAt, IReadOnlyList<string> Tags, string? Icon = null, string? Color = null,
    [property: AllowedValues("doc", "board", "kanban", "site", "sitemap")] string Kind = DocKinds.Doc, Guid? ProjectId = null, Guid? FeatureId = null,
    bool IsLocked = false, bool IsTemplate = false);

/// <summary>A product's feature, as a doc space lists it.</summary>
public sealed record DocSpaceFeatureResponse(Guid Id, string Name);

/// <summary>A space the caller can see: General, or a product's.</summary>
/// <param name="ProjectId">The product, or null for General.</param>
/// <param name="Name">The product's name, or "General".</param>
/// <param name="CanEdit">Whether the caller can add, rename, move and delete docs and folders here.</param>
/// <param name="Folders">Its folders, including ones that only exist because a doc is in them, sorted.</param>
/// <param name="Features">For a product: its features, by name, for putting docs in them.</param>
public sealed record DocSpaceResponse(Guid? ProjectId, string Name, bool CanEdit, IReadOnlyList<string> Folders, IReadOnlyList<DocSpaceFeatureResponse>? Features = null);

/// <param name="Folders">General's folders, including ones that only exist because a doc is in them, sorted.</param>
/// <param name="Docs">Every doc the caller can see, in every space; each says its space.</param>
/// <param name="CanEdit">Whether the caller can add docs and folders in General.</param>
/// <param name="Tags">Every #tag in use in the docs the caller can see, with how many have it and its icon and colour.</param>
/// <param name="Shared">Docs other organisations share with this one, by title.</param>
/// <param name="Spaces">General, then each product the caller can see, by name.</param>
/// <param name="Elsewhere">For a vault: the docs its owner can see in their organisations, which its links can point at; null otherwise.</param>
public sealed record DocTreeResponse(
    IReadOnlyList<string> Folders, IReadOnlyList<DocSummaryResponse> Docs, bool CanEdit, IReadOnlyList<DocTagCountResponse>? Tags = null,
    IReadOnlyList<SharedDocResponse>? Shared = null, IReadOnlyList<DocSpaceResponse>? Spaces = null, IReadOnlyList<ElsewhereDocResponse>? Elsewhere = null);

/// <summary>A doc in another organisation that a vault's docs can link to and show.</summary>
/// <param name="ProjectId">The product whose space it's in there, or null for General.</param>
public sealed record ElsewhereDocResponse(
    Guid Id, DocOrganizationResponse Organization, string Folder, string Title, DateTime UpdatedAt,
    [property: AllowedValues("doc", "board", "kanban", "site", "sitemap")] string Kind, Guid? ProjectId, string? Icon = null, string? Color = null);

/// <param name="Organization">For a vault's link to a doc in another organisation: that organisation.</param>
public sealed record DocLinkResponse(string Text, Guid? DocId, string? Title, string? Folder, DocOrganizationResponse? Organization = null);

public sealed record DocCommentLinkResponse(Guid AnnotationId, Guid ProjectId, string ProjectName, string? PageUrl, string Body, [property: AllowedValues("Open", "Resolved")] string Status, DocActor Author);

/// <param name="Backlinks">Docs that link here.</param>
/// <param name="CommentBacklinks">Page comments that link here, in projects the caller can view.</param>
/// <param name="Links">Docs this doc links to, including ones that don't exist yet (<c>DocId</c> null).</param>
/// <param name="CanEdit">Whether the caller can edit the text.</param>
/// <param name="CanManage">Whether the caller can rename, move, delete and share the doc: Commenters and above in its own organisation.</param>
/// <param name="SharedFrom">When the caller has the doc only because it's shared with their organisation: the doc's own organisation.</param>
/// <param name="SharedWith">The organisations it's shared with; only for members of its own organisation.</param>
/// <param name="CommentLinks">Comments this doc links to (ids only; <c>GET /api/annotations/{id}</c> has the details).</param>
/// <param name="ProjectId">The product whose space it's in, or null for General.</param>
/// <param name="ProjectName">That product's name; null for General.</param>
/// <param name="FeatureId">The feature of that product it's about, or null.</param>
/// <param name="FeatureName">That feature's name.</param>
/// <param name="IsLocked">Whether it's locked: only Managers and above in its own space can edit, rename, move, delete or share it.</param>
/// <param name="CanLock">Whether the caller can lock and unlock it (and edit it while it's locked).</param>
/// <param name="IsTemplate">Whether it's a template: offered when adding a doc, and copied into each new one.</param>
public sealed record DocResponse(
    Guid Id, Guid OrganizationId, string Folder, string Title, int Version, DateTime CreatedAt, DateTime UpdatedAt, DocActor? UpdatedBy,
    bool CanEdit, IReadOnlyList<string> Tags, IReadOnlyList<DocSummaryResponse> Backlinks, IReadOnlyList<DocCommentLinkResponse> CommentBacklinks,
    IReadOnlyList<DocLinkResponse> Links, IReadOnlyList<Guid> CommentLinks, IReadOnlyList<Notifications.PersonResponse>? People = null,
    string? Icon = null, string? Color = null, bool CanManage = false, DocOrganizationResponse? SharedFrom = null, IReadOnlyList<DocOrgShareResponse>? SharedWith = null,
    [property: AllowedValues("doc", "board", "kanban", "site", "sitemap")] string Kind = DocKinds.Doc, Guid? ProjectId = null, string? ProjectName = null,
    Guid? FeatureId = null, string? FeatureName = null, bool IsLocked = false, bool CanLock = false, bool IsTemplate = false);

/// <param name="Id">The organisation.</param>
public sealed record DocOrganizationResponse(Guid Id, string Name);

/// <summary>A doc's text, to show it inside another doc.</summary>
/// <param name="Organization">The organisation it's in.</param>
/// <param name="ProjectId">The product whose space it's in, or null for General.</param>
public sealed record DocTextResponse(Guid Id, DocOrganizationResponse Organization, Guid? ProjectId, string Folder, string Title, DateTime UpdatedAt, string Content);

/// <summary>An organisation a doc is shared with.</summary>
/// <param name="CanEdit">Whether its Commenters and above edit the text, or everyone there only reads it.</param>
public sealed record DocOrgShareResponse(Guid OrganizationId, string Name, bool CanEdit, DateTime SharedAt, DocActor SharedBy);

/// <summary>A doc another organisation shares with this one.</summary>
/// <param name="CanEdit">Whether the caller can edit its text.</param>
public sealed record SharedDocResponse(
    Guid Id, string Title, DateTime UpdatedAt, DocOrganizationResponse From, bool CanEdit, string? Icon = null, string? Color = null,
    [property: AllowedValues("doc", "board", "kanban", "site", "sitemap")] string Kind = DocKinds.Doc);

/// <param name="RelinkDocs">After a rename or move: docs whose text links the old name. The client that renamed rewrites those links.</param>
public sealed record DocChangedResponse(DocResponse Doc, IReadOnlyList<Guid> RelinkDocs);

/// <param name="Kind">"doc" (the default), "board", "kanban" or "site".</param>
/// <param name="KeyPrefix">For a kanban: the prefix of its task keys (<c>WEB</c> for <c>WEB-12</c>); made from the title if left out.</param>
/// <param name="ProjectId">The product whose space it goes in; null or left out for General.</param>
/// <param name="FeatureId">With a product: the feature of it the doc is about.</param>
public sealed record CreateDocRequest(string? Folder, string Title, string? Kind = null, string? KeyPrefix = null, Guid? ProjectId = null, Guid? FeatureId = null);

/// <summary>Moves a doc to another space, keeping its folder and title, and/or puts it in a feature of its product.</summary>
/// <param name="ProjectId">The product to move it to, or null for General.</param>
/// <param name="FeatureId">With a product: the feature of it the doc is about; null for none.</param>
public sealed record MoveDocSpaceRequest(int Version, Guid? ProjectId, Guid? FeatureId = null);

public sealed record UpdateDocRequest(int Version, string? Title, string? Folder);

/// <summary>A doc's icon and colour. Both are replaced: null or empty sets the default.</summary>
public sealed record DocAppearanceRequest(string? Icon, string? Color);

/// <summary>Locks or unlocks a doc.</summary>
public sealed record DocLockRequest(bool Locked);

/// <param name="ProjectId">The product whose space the folder is in; null for General.</param>
public sealed record FolderRequest(string Path, Guid? ProjectId = null);

public sealed record DocFolderResponse(string Path);

/// <param name="RelinkDocs">Docs whose text links something in the old folder. The client that moved it rewrites those links.</param>
public sealed record DocFolderMovedResponse(IReadOnlyCollection<Guid> RelinkDocs);

/// <param name="ProjectId">The space the folder is in (null for General).</param>
/// <param name="AcrossSpaces">When true, the folder (with everything in it) moves to <paramref name="ToProjectId"/>'s space.</param>
/// <param name="ToProjectId">With <paramref name="AcrossSpaces"/>: the product to move it to, or null for General.</param>
public sealed record MoveFolderRequest(string From, string To, Guid? ProjectId = null, bool AcrossSpaces = false, Guid? ToProjectId = null);

/// <param name="CopiedFromDocId">For a doc created as a copy: the doc it was copied from (it may since have been deleted).</param>
/// <param name="CopiedFromTitle">That doc's title when it was copied.</param>
/// <param name="FromTemplate">Whether it was made from a template, rather than duplicated.</param>
public sealed record DocRevisionResponse(
    Guid Id, int Version, string Action, DocActor Actor, DateTime OccurredAt, string Folder, string Title,
    Guid? CopiedFromDocId = null, string? CopiedFromTitle = null, bool FromTemplate = false);

/// <param name="State">For a board: its Yjs document at this point, to show and restore the cards as they were.</param>
public sealed record DocRevisionContentResponse(
    Guid Id, int Version, string Action, DocActor Actor, DateTime OccurredAt, string Folder, string Title, string Content, byte[]? State = null);

/// <param name="DeletedBy">Who deleted it.</param>
public sealed record DeletedDocResponse(
    Guid Id, string Folder, string Title, DateTime DeletedAt, DocActor DeletedBy, string? Icon = null, string? Color = null, Guid? ProjectId = null);

/// <param name="Organization">For a vault's search: the organisation a hit is in, when it isn't the vault.</param>
public sealed record DocSearchResultResponse(Guid Id, string Folder, string Title, string Snippet, Guid? ProjectId = null, DocOrganizationResponse? Organization = null);

/// <param name="Icon">The tag's Lucide icon, or null for none.</param>
/// <param name="Color">The tag's colour, <c>#rrggbb</c>, or null for the theme's.</param>
public sealed record DocTagCountResponse(string Tag, int Count, string? Icon = null, string? Color = null);

/// <param name="Board">For a doc node: whether it's a board.</param>
/// <param name="Kanban">For a doc node: whether it's a kanban.</param>
/// <param name="Site">For a doc node: whether it's a hosted site. Comments left on the site are linked to it.</param>
/// <param name="Views">For a doc node: opens in the last week, counting each person once a day (anonymous).</param>
/// <param name="Edits">For a doc node: edits in the last week, counting each person once a day (anonymous).</param>
public sealed record DocGraphNode(
    string Id, [property: AllowedValues("doc", "comment")] string Kind, string Label, Guid? DocId, Guid? AnnotationId, string? Folder, string? Icon = null,
    string? Color = null, bool Board = false, bool Kanban = false, bool Site = false, int Views = 0, int Edits = 0);

public sealed record DocGraphEdge(string Source, string Target);

public sealed record DocGraphResponse(IReadOnlyList<DocGraphNode> Nodes, IReadOnlyList<DocGraphEdge> Edges);

/// <summary>
/// Docs: an organisation's knowledge base of markdown notes, Obsidian-style, in spaces: General (everyone in the organisation)
/// and one per product (people with access to it). Everyone who can see a space reads its docs; Commenters and above there
/// create, rename, move and delete them. The text itself is edited live through the docs hub.
/// </summary>
internal static class DocEndpoints
{
    public static IEndpointRouteBuilder MapDocEndpoints(this IEndpointRouteBuilder app)
    {
        var byOrg = app.MapGroup("/api/orgs/{orgId:guid}/docs").WithTags("Docs").RequireAuthorization();
        byOrg.MapGet("/", DocQueries.TreeAsync).WithChangeStamp(ChangeAreas.Docs).Produces<DocTreeResponse>().WithSummary("Folders and docs, with tags");
        byOrg.MapPost("/", (Guid orgId, CreateDocRequest request, DocCreator docs, CancellationToken ct) => docs.CreateAsync(orgId, request, ct))
            .Produces<DocSummaryResponse>(StatusCodes.Status201Created).WithSummary("Create an empty doc (Commenter and above)");
        byOrg.MapPost("/folders", DocFolders.CreateAsync).Produces<DocFolderResponse>(StatusCodes.Status201Created).WithSummary("Create an empty folder");
        byOrg.MapPatch("/folders", DocFolders.MoveAsync).Produces<DocFolderMovedResponse>().WithSummary("Rename or move a folder, with everything in it, within its space or to another (Commenter and above in both)");
        byOrg.MapDelete("/folders", DocFolders.DeleteAsync).Produces(StatusCodes.Status204NoContent).WithSummary("Delete an empty folder: ?path= (and ?projectId= for a product's space)");
        byOrg.MapGet("/deleted", DocQueries.DeletedAsync).Produces<List<DeletedDocResponse>>().WithSummary("Deleted docs, most recently deleted first, for restoring");
        byOrg.MapGet("/search", DocQueries.SearchAsync).Produces<List<DocSearchResultResponse>>().WithSummary("Full-text search: ?q=");
        byOrg.MapGet("/lookup", DocQueries.LookupAsync).Produces<List<DocSummaryResponse>>()
            .WithSummary("Docs whose title matches ?q=, for link suggestions; a vault's go on to docs in its owner's organisations");
        byOrg.MapGet("/tags", DocTags.ListAsync).Produces<List<DocTagCountResponse>>().WithSummary("Tags with how many docs have each, and each tag's icon and colour");
        byOrg.MapPut("/tags/{tag}", DocTags.SetStyleAsync).Produces<DocTagCountResponse>().WithSummary("Set a #tag's icon and colour (Commenter and above); both empty for the defaults");
        byOrg.MapGet("/graph", DocGraph.GraphAsync).Produces<DocGraphResponse>().WithSummary("Docs and comments as nodes, links as edges");

        // Live co-editing; WebSockets only, signed in with a presence ticket like the presence hub.
        app.MapHub<DocsHub>(Presence.PresenceEndpoints.DocsHubPath, o => o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets);

        var docs = app.MapGroup("/api/docs").WithTags("Docs").RequireAuthorization();
        docs.MapGet("/{docId:guid}", DocQueries.GetAsync).WithChangeStamp(ChangeAreas.Docs).Produces<DocResponse>().WithSummary("A doc's details, links and backlinks (the text comes from the docs hub)");
        docs.MapPost("/{docId:guid}/visit", DocChanges.VisitAsync).Produces<DocActivityResponse>()
            .WithSummary("Count an open of the doc in its activity (each person once a day, anonymously); returns its activity this week");
        docs.MapPatch("/{docId:guid}", DocChanges.UpdateAsync).Produces<DocChangedResponse>().WithSummary("Rename or move a doc");
        docs.MapPut("/{docId:guid}/space", DocChanges.MoveSpaceAsync).Produces<DocChangedResponse>().WithSummary("Move a doc to another space: a product, or General (Commenter and above in both)");
        docs.MapPut("/{docId:guid}/lock", DocChanges.SetLockAsync).Produces<DocResponse>().WithSummary("Lock or unlock a doc (Managers and above in its own space): locked, everyone else only reads it");
        docs.MapPut("/{docId:guid}/appearance", DocChanges.SetAppearanceAsync).Produces<DocResponse>().WithSummary("Set the doc's icon and colour (Commenter and above)");
        docs.MapDelete("/{docId:guid}", DocChanges.DeleteAsync).Produces(StatusCodes.Status204NoContent).WithSummary("Delete a doc: ?version=");
        docs.MapPost("/{docId:guid}/restore", DocChanges.RestoreAsync).Produces<DocSummaryResponse>().WithSummary("Bring back a deleted doc where it was (Commenter and above)");
        docs.MapGet("/{docId:guid}/text", DocQueries.TextAsync).Produces<DocTextResponse>()
            .WithSummary("A doc's current text (live edits included), to show it inside another doc with ![[Title]]");
        docs.MapGet("/{docId:guid}/history", DocQueries.HistoryAsync).Produces<List<DocRevisionResponse>>();
        docs.MapGet("/{docId:guid}/history/{revisionId:guid}", DocQueries.RevisionAsync).Produces<DocRevisionContentResponse>();
        DocOrgShareEndpoints.Map(docs);
        DocCopyEndpoints.Map(docs);
        DocMoveEndpoints.Map(docs);
        return app;
    }
}

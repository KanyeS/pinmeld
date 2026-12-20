using System.ComponentModel.DataAnnotations;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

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
        byOrg.MapGet("/", TreeAsync).WithChangeStamp(ChangeAreas.Docs).Produces<DocTreeResponse>().WithSummary("Folders and docs, with tags");
        byOrg.MapPost("/", CreateAsync).Produces<DocSummaryResponse>(StatusCodes.Status201Created).WithSummary("Create an empty doc (Commenter and above)");
        byOrg.MapPost("/folders", CreateFolderAsync).Produces<DocFolderResponse>(StatusCodes.Status201Created).WithSummary("Create an empty folder");
        byOrg.MapPatch("/folders", MoveFolderAsync).Produces<DocFolderMovedResponse>().WithSummary("Rename or move a folder, with everything in it, within its space or to another (Commenter and above in both)");
        byOrg.MapDelete("/folders", DeleteFolderAsync).Produces(StatusCodes.Status204NoContent).WithSummary("Delete an empty folder: ?path= (and ?projectId= for a product's space)");
        byOrg.MapGet("/deleted", DeletedAsync).Produces<List<DeletedDocResponse>>().WithSummary("Deleted docs, most recently deleted first, for restoring");
        byOrg.MapGet("/search", SearchAsync).Produces<List<DocSearchResultResponse>>().WithSummary("Full-text search: ?q=");
        byOrg.MapGet("/lookup", LookupAsync).Produces<List<DocSummaryResponse>>()
            .WithSummary("Docs whose title matches ?q=, for link suggestions; a vault's go on to docs in its owner's organisations");
        byOrg.MapGet("/tags", TagsAsync).Produces<List<DocTagCountResponse>>().WithSummary("Tags with how many docs have each, and each tag's icon and colour");
        byOrg.MapPut("/tags/{tag}", SetTagStyleAsync).Produces<DocTagCountResponse>().WithSummary("Set a #tag's icon and colour (Commenter and above); both empty for the defaults");
        byOrg.MapGet("/graph", GraphAsync).Produces<DocGraphResponse>().WithSummary("Docs and comments as nodes, links as edges");

        // Live co-editing; WebSockets only, signed in with a presence ticket like the presence hub.
        app.MapHub<DocsHub>(Presence.PresenceEndpoints.DocsHubPath, o => o.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets);

        var docs = app.MapGroup("/api/docs").WithTags("Docs").RequireAuthorization();
        docs.MapGet("/{docId:guid}", GetAsync).WithChangeStamp(ChangeAreas.Docs).Produces<DocResponse>().WithSummary("A doc's details, links and backlinks (the text comes from the docs hub)");
        docs.MapPost("/{docId:guid}/visit", VisitAsync).Produces<DocActivityResponse>()
            .WithSummary("Count an open of the doc in its activity (each person once a day, anonymously); returns its activity this week");
        docs.MapPatch("/{docId:guid}", UpdateAsync).Produces<DocChangedResponse>().WithSummary("Rename or move a doc");
        docs.MapPut("/{docId:guid}/space", MoveSpaceAsync).Produces<DocChangedResponse>().WithSummary("Move a doc to another space: a product, or General (Commenter and above in both)");
        docs.MapPut("/{docId:guid}/lock", SetLockAsync).Produces<DocResponse>().WithSummary("Lock or unlock a doc (Managers and above in its own space): locked, everyone else only reads it");
        docs.MapPut("/{docId:guid}/appearance", SetAppearanceAsync).Produces<DocResponse>().WithSummary("Set the doc's icon and colour (Commenter and above)");
        docs.MapDelete("/{docId:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent).WithSummary("Delete a doc: ?version=");
        docs.MapPost("/{docId:guid}/restore", RestoreAsync).Produces<DocSummaryResponse>().WithSummary("Bring back a deleted doc where it was (Commenter and above)");
        docs.MapGet("/{docId:guid}/text", TextAsync).Produces<DocTextResponse>()
            .WithSummary("A doc's current text (live edits included), to show it inside another doc with ![[Title]]");
        docs.MapGet("/{docId:guid}/history", HistoryAsync).Produces<List<DocRevisionResponse>>();
        docs.MapGet("/{docId:guid}/history/{revisionId:guid}", RevisionAsync).Produces<DocRevisionContentResponse>();
        DocOrgShareEndpoints.Map(docs);
        DocCopyEndpoints.Map(docs);
        DocMoveEndpoints.Map(docs);
        return app;
    }

    /* ------------------------------------------------------------------ the tree */

    internal static async Task<IResult> TreeAsync(Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
        var docs = await scope.Filter(db.Docs.AsNoTracking()).Where(d => d.DeletedAt == null)
            .Select(d => new { d.Id, d.ProjectId, d.FeatureId, d.Folder, d.Title, d.UpdatedAt, d.Icon, d.Color, d.Kind, d.IsLocked, d.IsTemplate }).ToListAsync(ct);
        var ids = docs.Select(d => d.Id).ToHashSet();
        var tags = await TagsByDocAsync(db, orgId, ct);
        var spaces = await SpacesAsync(db, scope, ct);
        return TypedResults.Ok(new DocTreeResponse(
            spaces[0].Folders,
            [.. docs.OrderBy(d => d.Folder, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Title, StringComparer.OrdinalIgnoreCase)
                .Select(d => new DocSummaryResponse(d.Id, d.Folder, d.Title, d.UpdatedAt, tags.GetValueOrDefault(d.Id, []), d.Icon, d.Color, d.Kind, d.ProjectId, d.FeatureId, d.IsLocked, d.IsTemplate))],
            check.Role.Grants(Permission.Comment),
            await TagCountsAsync(db, orgId, ids, ct),
            await DocOrgShareEndpoints.SharedWithAsync(db, orgId, check.Role, ct),
            spaces,
            await ElsewhereAsync(db, orgId, ct)));
    }

    /// <summary>For a vault, the docs its owner can see in their organisations (see <see cref="VaultReach"/>); null for an organisation.</summary>
    private static async Task<List<ElsewhereDocResponse>?> ElsewhereAsync(PinmeldDbContext db, Guid orgId, CancellationToken ct)
    {
        if (!await Vaults.IsVaultAsync(db, orgId, ct))
        {
            return null;
        }

        var docs = await VaultReach.DocsAsync(db, await VaultReach.OrganizationsAsync(db, orgId, ct),
            q => q.Select(d => new { d.Id, d.Folder, d.Title, d.UpdatedAt, d.Kind, d.ProjectId, d.Icon, d.Color }), ct);
        return [.. docs.Select(x => new ElsewhereDocResponse(x.Doc.Id, new DocOrganizationResponse(x.Organization.Id, x.Organization.Name),
            x.Doc.Folder, x.Doc.Title, x.Doc.UpdatedAt, x.Doc.Kind, x.Doc.ProjectId, x.Doc.Icon, x.Doc.Color))];
    }

    /// <summary>General, then each product the caller can see (archived ones only if they hold docs), with their folders.</summary>
    private static async Task<List<DocSpaceResponse>> SpacesAsync(PinmeldDbContext db, DocScope scope, CancellationToken ct)
    {
        var ids = scope.ProjectRoles.Keys.ToList();
        var used = await db.Docs.AsNoTracking().Where(d => d.ProjectId != null && ids.Contains(d.ProjectId.Value) && d.DeletedAt == null)
            .Select(d => d.ProjectId!.Value).Distinct().ToListAsync(ct);
        var products = await db.Projects.AsNoTracking().Where(p => ids.Contains(p.Id) && (!p.IsArchived || used.Contains(p.Id)))
            .Select(p => new { p.Id, p.Name }).ToListAsync(ct);
        var features = (await db.ProductFeatures.AsNoTracking().Where(f => ids.Contains(f.ProjectId)).Select(f => new { f.Id, f.ProjectId, f.Name }).ToListAsync(ct))
            .Where(f => !scope.HiddenFeatures.Contains(f.Id))
            .ToLookup(f => f.ProjectId, f => new DocSpaceFeatureResponse(f.Id, f.Name));
        var spaces = new List<DocSpaceResponse>
        {
            new(null, "General", scope.GeneralRole?.Grants(Permission.Comment) == true, await FoldersAsync(db, scope.OrganizationId, null, ct)),
        };
        foreach (var p in products.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            spaces.Add(new(p.Id, p.Name, scope.ProjectRoles[p.Id].Grants(Permission.Comment), await FoldersAsync(db, scope.OrganizationId, p.Id, ct),
                [.. features[p.Id].OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)]));
        }

        return spaces;
    }

    internal static async Task<IResult> CreateAsync(
        Guid orgId, CreateDocRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock,
        FeatureSwitches features, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (Validate(request.Folder, request.Title, out var folder, out var title) is { } invalid)
        {
            return invalid;
        }

        var kind = string.IsNullOrEmpty(request.Kind) ? DocKinds.Doc : request.Kind;
        if (!DocKinds.IsValid(kind))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = ["A doc's kind is \"doc\", \"board\", \"kanban\", \"site\" or \"sitemap\"."] });
        }

        if (kind == DocKinds.Board && !await features.IsEnabledAsync(Feature.Boards, ct))
        {
            return FeatureSwitchExtensions.TurnedOff(Feature.Boards);
        }

        if (kind == DocKinds.Kanban && !await features.IsEnabledAsync(Feature.Kanban, ct))
        {
            return FeatureSwitchExtensions.TurnedOff(Feature.Kanban);
        }

        if (kind == DocKinds.Site && !await features.IsEnabledAsync(Feature.Sites, ct))
        {
            return FeatureSwitchExtensions.TurnedOff(Feature.Sites);
        }

        if (kind == DocKinds.SiteMap && !await features.IsEnabledAsync(Feature.SiteMaps, ct))
        {
            return FeatureSwitchExtensions.TurnedOff(Feature.SiteMaps);
        }

        var prefix = request.KeyPrefix?.Trim().ToUpperInvariant();
        if (kind == DocKinds.Kanban && prefix is { Length: > 0 } && !KanbanBoard.IsValidPrefix(prefix))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["keyPrefix"] = ["A key prefix is 2 to 10 capital letters or digits, starting with a letter."],
            });
        }

        if (kind == DocKinds.Kanban && prefix is { Length: > 0 } && await db.KanbanBoards.AnyAsync(k => k.OrganizationId == orgId && k.KeyPrefix == prefix, ct))
        {
            return TypedResults.Conflict(new { title = $"Another kanban in this organisation already uses {prefix}." });
        }

        if (await PathTakenAsync(db, orgId, request.ProjectId, DocPaths.Key(folder, title), null, ct))
        {
            return Taken(folder, title);
        }

        if (await FeatureProblemAsync(db, request.ProjectId, request.FeatureId, ct) is { } badFeature)
        {
            return badFeature;
        }

        if (request.FeatureId is { } featureId && (await access.GetHiddenFeaturesAsync(orgId.AsOrganization(), ct)).Contains(featureId))
        {
            return TypedResults.NotFound();
        }

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var doc = new Doc
        {
            OrganizationId = orgId, ProjectId = request.ProjectId, FeatureId = request.FeatureId, Kind = kind, CreatedByUserId = userId, CreatedAt = now, UpdatedByUserId = userId, UpdatedAt = now,
        };
        doc.Place(folder, title);
        if (kind == DocKinds.Kanban)
        {
            doc.State = Kanban.KanbanDoc.InitialState();
            doc.Content = "## To do\n\n## In progress\n\n## Done\n";
        }

        var site = kind == DocKinds.Site ? new HostedSite { DocId = doc.Id, OrganizationId = orgId, Slug = HostedSite.NewSlug() } : null;
        if (site is not null)
        {
            doc.Content = Sites.SiteEndpoints.Summary(site, null);
        }

        var siteMap = kind == DocKinds.SiteMap ? new SiteMap { DocId = doc.Id, OrganizationId = orgId } : null;
        if (siteMap is not null)
        {
            doc.Content = SiteMaps.SiteMapEndpoints.Summary(null);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Docs.Add(doc);
        db.DocRevisions.Add(Revision(doc, DocActions.Created, userId, now));
        if (kind == DocKinds.Kanban)
        {
            db.KanbanBoards.Add(new KanbanBoard
            {
                DocId = doc.Id, OrganizationId = orgId,
                KeyPrefix = prefix is { Length: > 0 } ? prefix : await Kanban.KanbanEndpoints.FreePrefixAsync(db, orgId, KanbanBoard.PrefixFrom(title), ct),
            });
        }

        if (site is not null)
        {
            db.HostedSites.Add(site);
        }

        if (siteMap is not null)
        {
            db.SiteMaps.Add(siteMap);
        }

        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await indexer.RelinkAsync(orgId, [doc.PathKey, doc.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/docs/{doc.Id}", new DocSummaryResponse(doc.Id, doc.Folder, doc.Title, doc.UpdatedAt, [], Kind: doc.Kind, ProjectId: doc.ProjectId, FeatureId: doc.FeatureId));
    }

    /* ------------------------------------------------------------------ one doc */

    internal static async Task<IResult> GetAsync(Guid docId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var doc = await db.Docs.AsNoTracking().SingleOrDefaultAsync(d => d.Id == docId && d.DeletedAt == null, ct);
        if (doc is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckDocAsync(doc.Id.AsDoc(), Permission.View, ct);
        return check.IsAllowed ? TypedResults.Ok(await ResponseAsync(doc, check.Access!, currentUser, db, ct)) : check.Denied!;
    }

    /// <summary>Counts an open of the doc (anyone who can see it), and returns how busy it's been this week.</summary>
    private static async Task<IResult> VisitAsync(Guid docId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocActivity activity, CancellationToken ct)
    {
        if (!await db.Docs.AnyAsync(d => d.Id == docId && d.DeletedAt == null, ct))
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        await activity.ViewedAsync(db, docId, currentUser.Id!.Value, ct);
        return TypedResults.Ok(await activity.OfAsync(db, docId, ct));
    }

    internal static async Task<IResult> UpdateAsync(
        Guid docId, UpdateDocRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, DocText text, TimeProvider clock,
        CancellationToken ct)
    {
        var doc = await db.Docs.SingleOrDefaultAsync(d => d.Id == docId && d.DeletedAt == null, ct);
        if (doc is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckDocHomeAsync(doc.Id.AsDoc(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (request.Version != doc.Version)
        {
            return Conflict("Someone else renamed or moved this doc. Reload to see the change.");
        }

        if (Validate(request.Folder ?? doc.Folder, request.Title ?? doc.Title, out var folder, out var title) is { } invalid)
        {
            return invalid;
        }

        var newKey = DocPaths.Key(folder, title);
        if (newKey != doc.PathKey && await PathTakenAsync(db, doc.OrganizationId, doc.ProjectId, newKey, doc.Id, ct))
        {
            return Taken(folder, title);
        }

        var (oldPathKey, oldTitleKey) = (doc.PathKey, doc.TitleKey);
        var renamed = !string.Equals(title, doc.Title, StringComparison.Ordinal);
        var moved = !string.Equals(folder, doc.Folder, StringComparison.Ordinal);
        if (!renamed && !moved)
        {
            return TypedResults.Ok(new DocChangedResponse(await ResponseAsync(doc, check.Access!, currentUser, db, ct), []));
        }

        // Docs that link the old name, found before the links are resolved again.
        var relink = await db.DocLinks.Where(l => l.TargetDocId == doc.Id && l.SourceDocId != null && l.SourceDocId != doc.Id)
            .Select(l => l.SourceDocId!.Value).Distinct().ToListAsync(ct);

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        doc.Place(folder, title);
        doc.Version++;
        doc.UpdatedAt = now;
        doc.UpdatedByUserId = userId;
        db.DocRevisions.Add(Revision(doc, renamed ? DocActions.Renamed : DocActions.Moved, userId, now));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("Someone else renamed or moved this doc. Reload to see the change.");
        }

        await indexer.IndexDocAsync(doc, ct);
        var move = new DocMove(doc.Id, oldPathKey, oldTitleKey, doc.Folder, doc.Title);
        await RewriteCommentsAsync(db, indexer, [move], userId, now, ct);
        await indexer.RelinkAsync(doc.OrganizationId, [oldPathKey, oldTitleKey, doc.PathKey, doc.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var visible = await RewriteHiddenDocsAsync(db, text, relink, [move], userId, ct);
        return TypedResults.Ok(new DocChangedResponse(await ResponseAsync(doc, check.Access!, currentUser, db, ct), visible));
    }

    /// <summary>
    /// Moves a doc to another space (a product, or General), keeping its folder and title. Needs Commenter in both spaces,
    /// through the doc's own organisation. Links are resolved again: the same [[Title]] can mean another doc from the new space.
    /// </summary>
    internal static async Task<IResult> MoveSpaceAsync(
        Guid docId, MoveDocSpaceRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, CancellationToken ct)
    {
        var doc = await db.Docs.SingleOrDefaultAsync(d => d.Id == docId && d.DeletedAt == null, ct);
        if (doc is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckDocHomeAsync(doc.Id.AsDoc(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (request.Version != doc.Version)
        {
            return Conflict("Someone else renamed or moved this doc. Reload to see the change.");
        }

        if (await FeatureProblemAsync(db, request.ProjectId, request.FeatureId, ct) is { } badFeature)
        {
            return badFeature;
        }

        if (request.FeatureId is { } featureId && (await access.GetHiddenFeaturesAsync(doc.OrganizationId.AsOrganization(), ct)).Contains(featureId))
        {
            return TypedResults.NotFound();
        }

        if (doc.ProjectId == request.ProjectId)
        {
            // Same space: only which feature it's about, a label (no new version).
            if (doc.FeatureId != request.FeatureId)
            {
                await db.Docs.Where(d => d.Id == doc.Id).ExecuteUpdateAsync(u => u.SetProperty(d => d.FeatureId, request.FeatureId), ct);
                doc.FeatureId = request.FeatureId;
            }

            return TypedResults.Ok(new DocChangedResponse(await ResponseAsync(doc, check.Access!, currentUser, db, ct), []));
        }

        var target = await access.CheckSpaceAsync(doc.OrganizationId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!target.IsAllowed)
        {
            return target.Denied!;
        }

        if (await PathTakenAsync(db, doc.OrganizationId, request.ProjectId, doc.PathKey, doc.Id, ct))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
                title: $"There's already a doc called \"{doc.Title}\"{(doc.Folder.Length > 0 ? $" in {doc.Folder}" : "")} there. Rename one of them first.");
        }

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        doc.ProjectId = request.ProjectId;
        doc.FeatureId = request.FeatureId;
        doc.Version++;
        doc.UpdatedAt = now;
        doc.UpdatedByUserId = userId;
        db.DocRevisions.Add(Revision(doc, DocActions.Moved, userId, now));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict("Someone else renamed or moved this doc. Reload to see the change.");
        }

        // Its own links now resolve from the new space first, and links to its path may now mean it (or not).
        await indexer.IndexDocAsync(doc, ct);
        await indexer.RelinkAsync(doc.OrganizationId, [doc.PathKey, doc.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var moved = await access.CheckDocAsync(doc.Id.AsDoc(), Permission.View, ct);
        return TypedResults.Ok(new DocChangedResponse(await ResponseAsync(doc, moved.Access ?? check.Access!, currentUser, db, ct), []));
    }

    /// <summary>
    /// Sets how the doc looks in the graph and lists. It isn't a change to the doc itself: no new version or revision, and
    /// no conflict check, so it never gets in the way of someone renaming the doc at the same time.
    /// </summary>
    internal static async Task<IResult> SetAppearanceAsync(
        Guid docId, DocAppearanceRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var doc = await db.Docs.SingleOrDefaultAsync(d => d.Id == docId && d.DeletedAt == null, ct);
        if (doc is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckDocHomeAsync(doc.Id.AsDoc(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var icon = DocAppearance.NormalizeIcon(request.Icon, out var iconError);
        var color = DocAppearance.NormalizeColor(request.Color, out var colorError);
        if (iconError is not null || colorError is not null)
        {
            return iconError is not null ? Invalid("icon", iconError) : Invalid("color", colorError!);
        }

        // Only these two columns: the doc's text and version are left alone.
        await db.Docs.Where(d => d.Id == doc.Id).ExecuteUpdateAsync(u => u.SetProperty(d => d.Icon, icon).SetProperty(d => d.Color, color), ct);
        doc.Icon = icon;
        doc.Color = color;
        return TypedResults.Ok(await ResponseAsync(doc, check.Access!, currentUser, db, ct));
    }

    internal static async Task<IResult> SetLockAsync(
        Guid docId, DocLockRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocsRegistry registry, IHubContext<DocsHub> hub,
        CancellationToken ct)
    {
        var doc = await db.Docs.SingleOrDefaultAsync(d => d.Id == docId && d.DeletedAt == null, ct);
        if (doc is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckDocHomeAsync(doc.Id.AsDoc(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (!check.Access!.CanLock)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only Managers, Admins and Owners can lock and unlock docs.");
        }

        // Only this column: the doc's text and version are left alone.
        await db.Docs.Where(d => d.Id == doc.Id).ExecuteUpdateAsync(u => u.SetProperty(d => d.IsLocked, request.Locked), ct);
        doc.IsLocked = request.Locked;
        await RefreshEditRightsAsync(doc.Id, db, registry, hub, ct);
        var after = await DocAccess.RoleAsync(db, currentUser.Id!.Value, doc.Id, includeDeleted: false, ct);
        return TypedResults.Ok(await ResponseAsync(doc, after!, currentUser, db, ct));
    }

    /// <summary>Tells everyone with the doc open whether they can still edit it, straight away (rather than at the next revalidation).</summary>
    private static async Task RefreshEditRightsAsync(Guid docId, PinmeldDbContext db, DocsRegistry registry, IHubContext<DocsHub> hub, CancellationToken ct)
    {
        foreach (var connection in registry.All())
        {
            if (!connection.Docs.TryGetValue(docId, out var open))
            {
                continue;
            }

            var role = await DocAccess.RoleAsync(db, connection.Peer.UserId, docId, includeDeleted: false, ct);
            var canEdit = role is not null && role.Role.Grants(Permission.Comment);
            if (canEdit != open.CanEdit)
            {
                open.CanEdit = canEdit;
                await hub.Clients.Client(connection.ConnectionId).SendAsync("access", docId, canEdit, ct);
            }
        }
    }

    internal static async Task<IResult> DeleteAsync(
        Guid docId, int version, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, DocEditBuffer edits, TimeProvider clock,
        CancellationToken ct)
    {
        // Save what was typed just before, so restoring it brings back every word.
        await edits.FlushAsync(ct);
        var doc = await db.Docs.SingleOrDefaultAsync(d => d.Id == docId && d.DeletedAt == null, ct);
        if (doc is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckDocHomeAsync(doc.Id.AsDoc(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (version != doc.Version)
        {
            return Conflict("Someone else changed this doc. Reload and try again.");
        }

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        doc.DeletedAt = now;
        doc.Version++;
        doc.UpdatedAt = now;
        doc.UpdatedByUserId = userId;
        db.DocRevisions.Add(Revision(doc, DocActions.Deleted, userId, now));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await indexer.RelinkAsync(doc.OrganizationId, [doc.PathKey, doc.TitleKey], ct);

        // Its live edits since the last snapshot are kept with it, for a restore.
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Docs that can be restored, newest deletion first.</summary>
    private const int DeletedListLimit = 200;

    internal static async Task<IResult> DeletedAsync(Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
        var rows = await scope.Filter(db.Docs.AsNoTracking()).Where(d => d.DeletedAt != null)
            .OrderByDescending(d => d.DeletedAt).Take(DeletedListLimit)
            .Select(d => new { d.Id, d.ProjectId, d.Folder, d.Title, DeletedAt = d.DeletedAt!.Value, d.UpdatedByUserId, d.Icon, d.Color }).ToListAsync(ct);
        var actors = await ActorsAsync(db, rows.Select(r => r.UpdatedByUserId), ct);
        return TypedResults.Ok(rows.Select(r => new DeletedDocResponse(r.Id, r.Folder, r.Title, r.DeletedAt, actors[r.UpdatedByUserId], r.Icon, r.Color, r.ProjectId)).ToList());
    }

    internal static async Task<IResult> RestoreAsync(
        Guid docId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, CancellationToken ct)
    {
        var doc = await db.Docs.SingleOrDefaultAsync(d => d.Id == docId && d.DeletedAt != null, ct);
        if (doc is null)
        {
            return TypedResults.NotFound();
        }

        // A locked doc comes back only for those who can edit it locked.
        var check = await access.CheckSpaceAsync(doc.OrganizationId.AsOrganization(), doc.ProjectId.AsProduct(), doc.IsLocked ? Permission.ManageAccess : Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (await PathTakenAsync(db, doc.OrganizationId, doc.ProjectId, doc.PathKey, doc.Id, ct))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
                title: (doc.Folder.Length > 0 ? $"There's a doc called \"{doc.Title}\" in {doc.Folder} again." : $"There's a doc called \"{doc.Title}\" again.")
                    + " Rename or move that one, then restore this.");
        }

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        doc.DeletedAt = null;
        doc.Version++;
        doc.UpdatedAt = now;
        doc.UpdatedByUserId = userId;
        db.DocRevisions.Add(Revision(doc, DocActions.Restored, userId, now));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await indexer.RelinkAsync(doc.OrganizationId, [doc.PathKey, doc.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var tags = await db.DocTags.AsNoTracking().Where(t => t.DocId == doc.Id).Select(t => t.Tag).OrderBy(t => t).ToListAsync(ct);
        return TypedResults.Ok(new DocSummaryResponse(doc.Id, doc.Folder, doc.Title, doc.UpdatedAt, tags, doc.Icon, doc.Color, doc.Kind, doc.ProjectId));
    }

    internal static async Task<IResult> HistoryAsync(Guid docId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (await ReadableDocAsync(docId, access, db, ct) is { } denied)
        {
            return denied;
        }

        // Without the text and board state: only the list.
        var rows = await db.DocRevisions.AsNoTracking().Where(r => r.DocId == docId).OrderByDescending(r => r.OccurredAt).Take(200)
            .Select(r => new { r.Id, r.Version, r.Action, r.ActorUserId, r.OccurredAt, r.Folder, r.Title, r.CopiedFromDocId, r.CopiedFromTitle, r.FromTemplate })
            .ToListAsync(ct);
        var actors = await ActorsAsync(db, rows.Select(r => r.ActorUserId), ct);
        return TypedResults.Ok(rows.Select(r => new DocRevisionResponse(
            r.Id, r.Version, r.Action, actors[r.ActorUserId], r.OccurredAt, r.Folder, r.Title, r.CopiedFromDocId, r.CopiedFromTitle, r.FromTemplate)).ToList());
    }

    private static async Task<IResult> RevisionAsync(Guid docId, Guid revisionId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (await ReadableDocAsync(docId, access, db, ct) is { } denied)
        {
            return denied;
        }

        var r = await db.DocRevisions.AsNoTracking().SingleOrDefaultAsync(r => r.DocId == docId && r.Id == revisionId, ct);
        if (r is null)
        {
            return TypedResults.NotFound();
        }

        var actors = await ActorsAsync(db, [r.ActorUserId], ct);
        return TypedResults.Ok(new DocRevisionContentResponse(r.Id, r.Version, r.Action, actors[r.ActorUserId], r.OccurredAt, r.Folder, r.Title, r.Content, r.State));
    }

    /* ------------------------------------------------------------------ folders */

    private static async Task<IResult> CreateFolderAsync(Guid orgId, FolderRequest request, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (DocPaths.NormalizeFolder(request.Path, out var error) is not { Length: > 0 } path)
        {
            return Invalid("path", error ?? "A folder name is required.");
        }

        if (!(await FoldersAsync(db, orgId, request.ProjectId, ct)).Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            db.DocFolders.Add(new DocFolder { OrganizationId = orgId, ProjectId = request.ProjectId, Path = path, PathKey = path.ToLowerInvariant() });
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Created($"/api/orgs/{orgId}/docs", new DocFolderResponse(path));
    }

    /// <summary>Docs loaded at a time when a folder moves.</summary>
    private const int MoveBatchSize = 20;

    private static async Task<IResult> MoveFolderAsync(
        Guid orgId, MoveFolderRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, DocText text, TimeProvider clock,
        CancellationToken ct)
    {
        var space = request.ProjectId;
        var target = request.AcrossSpaces ? request.ToProjectId : space;
        var across = target != space;
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), space.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (across && await access.CheckSpaceAsync(orgId.AsOrganization(), target.AsProduct(), Permission.Comment, ct) is { IsAllowed: false } targetCheck)
        {
            return targetCheck.Denied!;
        }

        if (DocPaths.NormalizeFolder(request.From, out _) is not { Length: > 0 } from)
        {
            return Invalid("from", "Which folder?");
        }

        if (DocPaths.NormalizeFolder(request.To, out var error) is not { Length: > 0 } to)
        {
            return Invalid("to", error ?? "A folder name is required.");
        }

        if (!across && DocPaths.IsWithin(to, from) && !to.Equals(from, StringComparison.OrdinalIgnoreCase))
        {
            return Invalid("to", "A folder can't go inside itself.");
        }

        // Only where each doc in the space is: its text and editing state (up to a few MB a doc) are loaded just for the
        // docs that move, a batch at a time, so a big organisation can't run the server out of memory.
        var all = await db.Docs.AsNoTracking().Where(d => d.OrganizationId == orgId && d.ProjectId == space && d.DeletedAt == null)
            .Select(d => new { d.Id, d.Folder, d.Title, d.PathKey, d.IsLocked }).ToListAsync(ct);
        var moving = all.Where(d => DocPaths.IsWithin(d.Folder, from)).ToList();
        if (moving.Any(d => d.IsLocked) && !check.Role.Grants(Permission.ManageAccess))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden,
                title: "This folder has a locked doc in it. Only Managers, Admins and Owners can move it.");
        }

        var renamedFolder = (string f) => to + f[from.Length..];
        var movingIds = moving.Select(d => d.Id).ToHashSet();
        var there = across
            ? await db.Docs.AsNoTracking().Where(d => d.OrganizationId == orgId && d.ProjectId == target && d.DeletedAt == null).Select(d => new { d.Id, d.Folder, d.Title, d.PathKey, d.IsLocked }).ToListAsync(ct)
            : all;
        foreach (var doc in moving)
        {
            var key = DocPaths.Key(renamedFolder(doc.Folder), doc.Title);
            if (there.Any(o => o.PathKey == key && !movingIds.Contains(o.Id)))
            {
                return Taken(renamedFolder(doc.Folder), doc.Title);
            }
        }

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var keys = new List<string>();
        var moves = new List<DocMove>();
        var relink = new HashSet<Guid>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var batch in moving.Select(d => d.Id).Chunk(MoveBatchSize))
        {
            foreach (var doc in await db.Docs.Where(d => batch.Contains(d.Id)).ToListAsync(ct))
            {
                keys.Add(doc.PathKey);
                relink.UnionWith(await db.DocLinks.Where(l => l.TargetDocId == doc.Id && l.SourceDocId != null && !movingIds.Contains(l.SourceDocId.Value))
                    .Select(l => l.SourceDocId!.Value).ToListAsync(ct));
                var oldPathKey = doc.PathKey;
                doc.Place(renamedFolder(doc.Folder), doc.Title);
                if (across)
                {
                    doc.ProjectId = target;
                    doc.FeatureId = null;
                }

                moves.Add(new DocMove(doc.Id, oldPathKey, doc.TitleKey, doc.Folder, doc.Title));
                doc.Version++;
                doc.UpdatedAt = now;
                doc.UpdatedByUserId = userId;
                keys.Add(doc.PathKey);
                keys.Add(doc.TitleKey);
                db.DocRevisions.Add(Revision(doc, DocActions.Moved, userId, now));
                if (across)
                {
                    // Its own links now resolve from the new space first.
                    await indexer.IndexDocAsync(doc, ct);
                }
            }

            // Saved within the transaction, then let go of.
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        var folderRows = await db.DocFolders.Where(f => f.OrganizationId == orgId && f.ProjectId == space).ToListAsync(ct);
        if (across)
        {
            // Folders' rows belong to a space: the moved ones are made again in the new one (if not there yet).
            var targetRows = await db.DocFolders.Where(f => f.OrganizationId == orgId && f.ProjectId == target).ToListAsync(ct);
            var wanted = folderRows.Where(f => DocPaths.IsWithin(f.Path, from)).Select(f => renamedFolder(f.Path)).Append(to)
                .Distinct(StringComparer.OrdinalIgnoreCase).Where(p => !targetRows.Any(r => string.Equals(r.Path, p, StringComparison.OrdinalIgnoreCase)));
            db.DocFolders.RemoveRange(folderRows.Where(f => DocPaths.IsWithin(f.Path, from)));
            db.DocFolders.AddRange(wanted.Select(p => new DocFolder { OrganizationId = orgId, ProjectId = target, Path = p, PathKey = p.ToLowerInvariant() }));
            folderRows = [];
        }

        foreach (var row in folderRows.Where(f => DocPaths.IsWithin(f.Path, from)))
        {
            row.Path = renamedFolder(row.Path);
            row.PathKey = row.Path.ToLowerInvariant();
        }

        // Keep the folder even if it has no docs.
        if (!across && !folderRows.Any(f => string.Equals(f.Path, to, StringComparison.OrdinalIgnoreCase)))
        {
            db.DocFolders.Add(new DocFolder { OrganizationId = orgId, ProjectId = space, Path = to, PathKey = to.ToLowerInvariant() });
        }

        foreach (var duplicate in folderRows.GroupBy(f => f.PathKey).SelectMany(g => g.Skip(1)))
        {
            db.DocFolders.Remove(duplicate);
        }

        await db.SaveChangesAsync(ct);
        await RewriteCommentsAsync(db, indexer, moves, userId, now, ct);
        await indexer.RelinkAsync(orgId, keys, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new DocFolderMovedResponse(await RewriteHiddenDocsAsync(db, text, [.. relink], moves, userId, ct)));
    }

    private static async Task<IResult> DeleteFolderAsync(Guid orgId, string path, Guid? projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (DocPaths.NormalizeFolder(path, out _) is not { Length: > 0 } folder)
        {
            return Invalid("path", "Which folder?");
        }

        var docFolders = await db.Docs.Where(d => d.OrganizationId == orgId && d.ProjectId == projectId && d.DeletedAt == null).Select(d => d.Folder).Distinct().ToListAsync(ct);
        if (docFolders.Any(f => DocPaths.IsWithin(f, folder)))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Only empty folders can be deleted. Move or delete its docs first.");
        }

        var rows = await db.DocFolders.Where(f => f.OrganizationId == orgId && f.ProjectId == projectId).ToListAsync(ct);
        db.DocFolders.RemoveRange(rows.Where(f => DocPaths.IsWithin(f.Path, folder)));
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /* ------------------------------------------------------------------ finding docs */

    internal static async Task<IResult> SearchAsync(Guid orgId, string? q, AccessService access, PinmeldDbContext db, DocIndexer indexer, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        // More hits than shown: the ones in spaces the caller can't see are dropped after the match.
        var hits = await indexer.SearchAsync(orgId, q ?? "", 120, ct);
        var ids = hits.Select(h => h.DocId).ToList();
        var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
        var docs = await scope.Filter(db.Docs.AsNoTracking()).Where(d => ids.Contains(d.Id) && d.DeletedAt == null).ToDictionaryAsync(d => d.Id, ct);
        var results = hits.Where(h => docs.ContainsKey(h.DocId)).Take(30)
            .Select(h => new DocSearchResultResponse(h.DocId, docs[h.DocId].Folder, docs[h.DocId].Title, h.Snippet, docs[h.DocId].ProjectId)).ToList();

        // A vault's search also finds what its owner can see in their organisations, after the vault's own hits.
        foreach (var org in await VaultReach.OrganizationsAsync(db, orgId, ct))
        {
            if (results.Count >= 50)
            {
                break;
            }

            var theirs = await indexer.SearchAsync(org.Id, q ?? "", 120, ct);
            var theirIds = theirs.Select(h => h.DocId).ToList();
            var found = await org.Scope.Filter(db.Docs.AsNoTracking()).Where(d => theirIds.Contains(d.Id) && d.DeletedAt == null).ToDictionaryAsync(d => d.Id, ct);
            var from = new DocOrganizationResponse(org.Id, org.Name);
            results.AddRange(theirs.Where(h => found.ContainsKey(h.DocId)).Take(50 - results.Count)
                .Select(h => new DocSearchResultResponse(h.DocId, found[h.DocId].Folder, found[h.DocId].Title, h.Snippet, found[h.DocId].ProjectId, from)));
        }

        return TypedResults.Ok(results);
    }

    private static async Task<IResult> LookupAsync(Guid orgId, string? q, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var term = (q ?? "").Trim().ToLowerInvariant();
        var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
        var docs = await scope.Filter(db.Docs.AsNoTracking())
            .Where(d => d.DeletedAt == null && (term.Length == 0 || d.TitleKey.Contains(term)))
            .Select(d => new { d.Id, d.ProjectId, d.Folder, d.Title, d.TitleKey, d.UpdatedAt, d.Icon, d.Color, d.Kind })
            .ToListAsync(ct);
        var found = docs
            .OrderBy(d => d.TitleKey.StartsWith(term, StringComparison.Ordinal) ? 0 : 1)
            .ThenByDescending(d => d.UpdatedAt)
            .Take(10)
            .Select(d => new DocSummaryResponse(d.Id, d.Folder, d.Title, d.UpdatedAt, [], d.Icon, d.Color, d.Kind, d.ProjectId))
            .ToList();

        // A vault's suggestions go on to what its owner can see in their organisations, which its links reach.
        if (found.Count < 10)
        {
            var elsewhere = await VaultReach.DocsAsync(db, await VaultReach.OrganizationsAsync(db, orgId, ct),
                q => q.Where(d => term.Length == 0 || d.TitleKey.Contains(term))
                    .Select(d => new { d.Id, d.ProjectId, d.Folder, d.Title, d.TitleKey, d.UpdatedAt, d.Icon, d.Color, d.Kind }), ct);
            found.AddRange(elsewhere.Select(x => x.Doc)
                .Where(d => !found.Any(f => f.Title.Equals(d.Title, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(d => d.TitleKey.StartsWith(term, StringComparison.Ordinal) ? 0 : 1)
                .ThenByDescending(d => d.UpdatedAt)
                .Take(10 - found.Count)
                .Select(d => new DocSummaryResponse(d.Id, d.Folder, d.Title, d.UpdatedAt, [], d.Icon, d.Color, d.Kind, d.ProjectId)));
        }

        return TypedResults.Ok(found);
    }

    internal static async Task<IResult> TagsAsync(Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
        var ids = await scope.Filter(db.Docs.AsNoTracking()).Where(d => d.DeletedAt == null).Select(d => d.Id).ToListAsync(ct);
        return TypedResults.Ok(await TagCountsAsync(db, orgId, ids.ToHashSet(), ct));
    }

    /// <summary>Every tag in use in <paramref name="docIds"/> (the docs the caller can see), most used first, with its icon and colour.</summary>
    private static async Task<List<DocTagCountResponse>> TagCountsAsync(PinmeldDbContext db, Guid orgId, IReadOnlySet<Guid> docIds, CancellationToken ct)
    {
        var counts = (await db.DocTags.AsNoTracking().Where(t => t.OrganizationId == orgId).Select(t => new { t.DocId, t.Tag }).ToListAsync(ct))
            .Where(t => docIds.Contains(t.DocId)).GroupBy(t => t.Tag)
            .Select(g => new { Tag = g.Key, Count = g.Count() }).ToList();
        var styles = await db.DocTagStyles.AsNoTracking().Where(l => l.OrganizationId == orgId).ToDictionaryAsync(l => l.Tag, ct);
        return [.. counts
            .Select(c => styles.TryGetValue(c.Tag, out var style)
                ? new DocTagCountResponse(c.Tag, c.Count, style.Icon, style.Color)
                : new DocTagCountResponse(c.Tag, c.Count))
            .OrderByDescending(t => t.Count).ThenBy(t => t.Tag, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Sets a tag's icon and colour, for the whole organisation. The tag doesn't have to be in use yet (someone may be
    /// about to add it). Both empty removes the style.
    /// </summary>
    internal static async Task<IResult> SetTagStyleAsync(Guid orgId, string tag, DocAppearanceRequest request, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var name = DocAppearance.NormalizeTag(tag, out var tagError);
        var icon = DocAppearance.NormalizeIcon(request.Icon, out var iconError);
        var color = DocAppearance.NormalizeColor(request.Color, out var colorError);
        if (tagError is not null || iconError is not null || colorError is not null)
        {
            return tagError is not null ? Invalid("tag", tagError) : iconError is not null ? Invalid("icon", iconError) : Invalid("color", colorError!);
        }

        var style = await db.DocTagStyles.SingleOrDefaultAsync(l => l.OrganizationId == orgId && l.Tag == name, ct);
        if (icon is null && color is null)
        {
            if (style is not null)
            {
                db.DocTagStyles.Remove(style);
            }
        }
        else
        {
            if (style is null)
            {
                style = new DocTagStyle { OrganizationId = orgId, Tag = name! };
                db.DocTagStyles.Add(style);
            }

            style.Icon = icon;
            style.Color = color;
        }

        await db.SaveChangesAsync(ct);
        var count = await db.DocTags.CountAsync(t => t.OrganizationId == orgId && t.Tag == name, ct);
        return TypedResults.Ok(new DocTagCountResponse(name!, count, icon, color));
    }

    /// <summary>The most comments shown around one hosted site in the graph (the newest).</summary>
    internal const int MaxSiteComments = 200;

    private static async Task<IResult> GraphAsync(
        Guid orgId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocActivity activity, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
        var docs = await scope.Filter(db.Docs.AsNoTracking()).Where(d => d.DeletedAt == null)
            .Select(d => new { d.Id, d.Title, d.Folder, d.Icon, d.Color, d.Kind }).ToListAsync(ct);
        var docIds = docs.Select(d => d.Id).ToHashSet();

        // Only links from docs the caller can see (and from comments, checked below), so hidden docs don't show through their links.
        var links = (await db.DocLinks.AsNoTracking().Where(l => l.OrganizationId == orgId).ToListAsync(ct))
            .Where(l => l.SourceDocId is not { } source || docIds.Contains(source)).ToList();

        // Comments only appear if the caller can see them.
        var visibleProjects = (await LiveEndpoints.VisibleProjectsAsync(currentUser, db, ct) ?? []).Select(v => v.Project.Id).ToHashSet();
        var hiddenFeatures = await access.GetHiddenFeaturesAsync(orgId.AsOrganization(), ct);
        var commentIds = links.Select(l => l.SourceAnnotationId ?? l.TargetAnnotationId).OfType<Guid>().Distinct().ToList();

        // Hosted sites link to the comments left on their pages (comments are kept by page address, which has the site's slug).
        var siteDocs = docs.Where(d => d.Kind == DocKinds.Site).Select(d => d.Id).ToList();
        var sites = siteDocs.Count == 0 ? [] : await db.HostedSites.AsNoTracking().Where(s => siteDocs.Contains(s.DocId)).Select(s => new { s.DocId, s.Slug }).ToListAsync(ct);
        var siteComments = new List<(Guid DocId, Guid AnnotationId)>();
        foreach (var site in sites)
        {
            var path = "/sites/" + site.Slug;
            siteComments.AddRange((await db.Annotations.AsNoTracking().WithoutHidden(hiddenFeatures)
                .Where(a => a.OrganizationId == orgId && a.DeletedAt == null && a.PageUrl.Contains(path) && visibleProjects.Contains(a.ProjectId))
                .OrderByDescending(a => a.CreatedAt).Take(MaxSiteComments).Select(a => new { a.Id, a.PageUrl }).ToListAsync(ct))
                .Where(a => Sites.SiteEndpoints.SlugInUrl().Match(a.PageUrl) is { Success: true } m && m.Groups[1].Value == site.Slug)
                .Select(a => (site.DocId, a.Id)));
        }

        commentIds = [.. commentIds.Union(siteComments.Select(c => c.AnnotationId))];
        var comments = await db.Annotations.AsNoTracking().WithoutHidden(hiddenFeatures)
            .Where(a => commentIds.Contains(a.Id) && a.DeletedAt == null && a.OrganizationId == orgId)
            .Select(a => new { a.Id, a.Body, a.ProjectId }).ToListAsync(ct);
        comments = [.. comments.Where(c => visibleProjects.Contains(c.ProjectId))];

        var busy = await activity.OfAsync(db, docIds, ct);
        var nodes = docs.Select(d => new DocGraphNode(
                $"d:{d.Id}", "doc", d.Title, d.Id, null, d.Folder, d.Icon, d.Color, d.Kind == DocKinds.Board, d.Kind == DocKinds.Kanban, d.Kind == DocKinds.Site,
                busy.GetValueOrDefault(d.Id)?.Views ?? 0, busy.GetValueOrDefault(d.Id)?.Edits ?? 0))
            .Concat(comments.Select(c => new DocGraphNode($"c:{c.Id}", "comment", Preview(c.Body, 60), null, c.Id, null)))
            .ToList();
        var ids = nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var edges = links
            .Select(l => new DocGraphEdge(
                l.SourceDocId is { } sd ? $"d:{sd}" : $"c:{l.SourceAnnotationId}",
                l.TargetDocId is { } td ? $"d:{td}" : l.TargetAnnotationId is { } ta ? $"c:{ta}" : ""))
            .Concat(siteComments.Select(c => new DocGraphEdge($"d:{c.DocId}", $"c:{c.AnnotationId}")))
            .Where(e => ids.Contains(e.Source) && ids.Contains(e.Target) && e.Source != e.Target)
            .Distinct()
            .ToList();
        return TypedResults.Ok(new DocGraphResponse(nodes, edges));
    }

    /* ------------------------------------------------------------------ helpers */

    private sealed record DocMove(Guid DocId, string OldPathKey, string OldTitleKey, string NewFolder, string NewTitle);

    /// <summary>
    /// After docs were renamed or moved: rewrites the [[links]] in page comments that pointed at them, so they still do.
    /// (Links in docs are rewritten by the client, through live editing.) Call before the links are resolved again.
    /// </summary>
    private static async Task RewriteCommentsAsync(PinmeldDbContext db, DocIndexer indexer, IReadOnlyList<DocMove> moves, Guid userId, DateTime now, CancellationToken ct)
    {
        var docIds = moves.Select(m => m.DocId).ToList();
        var annotationIds = await db.DocLinks
            .Where(l => l.SourceAnnotationId != null && l.TargetDocId != null && docIds.Contains(l.TargetDocId.Value))
            .Select(l => l.SourceAnnotationId!.Value).Distinct().ToListAsync(ct);
        if (annotationIds.Count == 0)
        {
            return;
        }

        var byPath = moves.ToDictionary(m => m.OldPathKey, StringComparer.Ordinal);
        var byTitle = moves.Where(m => !string.Equals(m.OldTitleKey, m.NewTitle, StringComparison.OrdinalIgnoreCase)).GroupBy(m => m.OldTitleKey).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var annotations = await db.Annotations.Where(a => annotationIds.Contains(a.Id) && a.DeletedAt == null).ToListAsync(ct);
        var changed = new List<Domain.Annotations.Annotation>();
        foreach (var annotation in annotations)
        {
            var body = DocMarkdown.RewriteLinks(annotation.Body, link => link.Key!.Contains('/', StringComparison.Ordinal)
                ? byPath.TryGetValue(link.Key, out var moved) ? (moved.NewFolder.Length > 0 ? $"{moved.NewFolder}/{moved.NewTitle}" : moved.NewTitle) : null
                : byTitle.TryGetValue(link.Key, out var renamed) ? renamed.NewTitle : null);
            if (body == annotation.Body)
            {
                continue;
            }

            annotation.Body = body;
            annotation.Version++;
            annotation.UpdatedAt = now;
            db.AnnotationRevisions.Add(Annotations.AnnotationEndpoints.Revision(annotation, Domain.Annotations.AnnotationActions.Updated, userId, now));
            changed.Add(annotation);
        }

        await db.SaveChangesAsync(ct);
        foreach (var annotation in changed)
        {
            await indexer.IndexCommentAsync(annotation, ct);
        }
    }

    /// <summary>
    /// After docs were renamed or moved: rewrites the [[links]] to them in the docs, among <paramref name="relink"/>, that the
    /// caller can't open (in a product's space they can't see), so those links don't break. Returns the ones they can open, for
    /// their client to rewrite through live editing as usual.
    /// </summary>
    private static async Task<List<Guid>> RewriteHiddenDocsAsync(
        PinmeldDbContext db, DocText text, IReadOnlyCollection<Guid> relink, IReadOnlyList<DocMove> moves, Guid userId, CancellationToken ct)
    {
        var visible = await DocAccess.VisibleAsync(db, userId, relink, ct);
        var byPath = moves.ToDictionary(m => m.OldPathKey, StringComparer.Ordinal);
        var byTitle = moves.Where(m => !string.Equals(m.OldTitleKey, m.NewTitle, StringComparison.OrdinalIgnoreCase))
            .GroupBy(m => m.OldTitleKey).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var docId in relink.Where(id => !visible.Contains(id)))
        {
            await text.EditAsync(docId, userId, current =>
            {
                var rewritten = DocMarkdown.RewriteLinks(current, link => link.Key!.Contains('/', StringComparison.Ordinal)
                    ? byPath.TryGetValue(link.Key, out var moved) ? (moved.NewFolder.Length > 0 ? $"{moved.NewFolder}/{moved.NewTitle}" : moved.NewTitle) : null
                    : byTitle.TryGetValue(link.Key, out var renamed) ? renamed.NewTitle : null);
                return rewritten == current ? [] : [Mcp.PinmeldTools.Minimal(current, rewritten)];
            }, ct);
        }

        return [.. relink.Where(visible.Contains)];
    }

    internal static async Task<DocResponse> ResponseAsync(Doc doc, DocRole access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var role = access.Role;
        var tags = await db.DocTags.AsNoTracking().Where(t => t.DocId == doc.Id).Select(t => t.Tag).OrderBy(t => t).ToListAsync(ct);

        var incoming = await db.DocLinks.AsNoTracking().Where(l => l.TargetDocId == doc.Id).ToListAsync(ct);
        var sourceDocIds = incoming.Select(l => l.SourceDocId).OfType<Guid>().Where(id => id != doc.Id).Distinct().ToList();

        // Only the docs around it that the caller can open themselves: others may be in a product's space or another
        // organisation's (for a shared doc). A link to a doc they can't open shows as not existing yet.
        var outgoingIds = await db.DocLinks.AsNoTracking().Where(l => l.SourceDocId == doc.Id && l.TargetDocId != null).Select(l => l.TargetDocId!.Value).ToListAsync(ct);
        var visible = await DocAccess.VisibleAsync(db, currentUser.Id!.Value, [.. sourceDocIds.Concat(outgoingIds).Distinct()], ct);
        sourceDocIds = [.. sourceDocIds.Where(visible.Contains)];
        var backlinks = await db.Docs.AsNoTracking().Where(d => sourceDocIds.Contains(d.Id) && d.DeletedAt == null)
            .OrderBy(d => d.Title).Select(d => new DocSummaryResponse(d.Id, d.Folder, d.Title, d.UpdatedAt, new List<string>(), d.Icon, d.Color, d.Kind, d.ProjectId)).ToListAsync(ct);

        var sourceCommentIds = incoming.Select(l => l.SourceAnnotationId).OfType<Guid>().Distinct().ToList();
        var commentBacklinks = await CommentsAsync(sourceCommentIds, currentUser, db, ct);

        var outgoing = await db.DocLinks.AsNoTracking().Where(l => l.SourceDocId == doc.Id).ToListAsync(ct);
        var targetIds = outgoing.Select(l => l.TargetDocId).OfType<Guid>().Where(visible.Contains).ToList();
        var targets = await db.Docs.AsNoTracking().Where(d => targetIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct);
        // A vault's links can lead into its owner's organisations: say which.
        var otherOrgIds = targets.Values.Select(t => t.OrganizationId).Where(o => o != doc.OrganizationId).Distinct().ToList();
        var otherOrgs = otherOrgIds.Count == 0 ? [] : await db.Organizations.AsNoTracking().Where(o => otherOrgIds.Contains(o.Id))
            .ToDictionaryAsync(o => o.Id, o => new DocOrganizationResponse(o.Id, o.Name), ct);
        var links = outgoing.Where(l => l.TargetAnnotationId is null)
            .Select(l => l.TargetDocId is { } id && targets.TryGetValue(id, out var t)
                ? new DocLinkResponse(l.Text, id, t.Title, t.Folder, otherOrgs.GetValueOrDefault(t.OrganizationId))
                : new DocLinkResponse(l.Text, null, null, null))
            .ToList();
        var commentLinks = outgoing.Select(l => l.TargetAnnotationId).OfType<Guid>().Distinct().ToList();

        var updatedBy = await db.Users.AsNoTracking().Where(u => u.Id == doc.UpdatedByUserId).Select(u => new DocActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName)).SingleOrDefaultAsync(ct);
        var canManage = access.HomeRole is { } home && home.Grants(Permission.Comment);
        return new DocResponse(doc.Id, doc.OrganizationId, doc.Folder, doc.Title, doc.Version, doc.CreatedAt, doc.UpdatedAt, updatedBy,
            role.Grants(Permission.Comment), tags, backlinks, commentBacklinks, links, commentLinks,
            await Notifications.MentionedPeople.ForAsync(db, [doc.Content], ct), doc.Icon, doc.Color,
            canManage,
            access.IsHome ? null : await db.Organizations.AsNoTracking().Where(o => o.Id == doc.OrganizationId).Select(o => new DocOrganizationResponse(o.Id, o.Name)).SingleAsync(ct),
            access.IsHome ? await DocOrgShareEndpoints.SharesAsync(db, doc.Id, ct) : null,
            doc.Kind, doc.ProjectId,
            doc.ProjectId is { } projectId ? await db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.Name).SingleOrDefaultAsync(ct) : null,
            doc.FeatureId,
            doc.FeatureId is { } featureId ? await db.ProductFeatures.AsNoTracking().Where(f => f.Id == featureId).Select(f => f.Name).SingleOrDefaultAsync(ct) : null,
            doc.IsLocked, access.CanLock, doc.IsTemplate);
    }

    /// <summary>
    /// A doc's text as it is now, for an embed (<c>![[Title]]</c>): to anyone who can open the doc, which for a vault's embeds of
    /// its owner's organisations' docs is the owner. Docs only: boards are drawn from their own endpoint.
    /// </summary>
    internal static async Task<IResult> TextAsync(Guid docId, AccessService access, PinmeldDbContext db, DocText text, CancellationToken ct)
    {
        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var doc = await db.Docs.AsNoTracking().Where(d => d.Id == docId)
            .Select(d => new { d.Id, d.OrganizationId, d.ProjectId, d.Folder, d.Title, d.UpdatedAt, d.Kind }).SingleAsync(ct);
        if (doc.Kind != DocKinds.Doc)
        {
            return Invalid("docId", "Only docs can be shown inside another doc.");
        }

        var content = await text.ReadAsync(docId, ct);
        if (content is null)
        {
            return TypedResults.NotFound();
        }

        var organization = await db.Organizations.AsNoTracking().Where(o => o.Id == doc.OrganizationId).Select(o => new DocOrganizationResponse(o.Id, o.Name)).SingleAsync(ct);
        return TypedResults.Ok(new DocTextResponse(doc.Id, organization, doc.ProjectId, doc.Folder, doc.Title, doc.UpdatedAt, content));
    }

    /// <summary>Why a doc can't be put in <paramref name="featureId"/>: it must be a feature of the doc's product. Null when it can.</summary>
    private static async Task<IResult?> FeatureProblemAsync(PinmeldDbContext db, Guid? projectId, Guid? featureId, CancellationToken ct) =>
        featureId is not { } id ? null
        : projectId is { } p && await db.ProductFeatures.AnyAsync(f => f.Id == id && f.ProjectId == p, ct) ? null
        : Invalid("featureId", "A doc's feature must be one of its product's.");

    /// <summary>The comments, among <paramref name="ids"/>, that the caller can see.</summary>
    internal static async Task<List<DocCommentLinkResponse>> CommentsAsync(IReadOnlyCollection<Guid> ids, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var visibleProjects = await LiveEndpoints.VisibleProjectsAsync(currentUser, db, ct) ?? [];
        var visible = visibleProjects.ToDictionary(v => v.Project.Id, v => v.Project.Name);
        var comments = await db.Annotations.AsNoTracking().WithoutHidden(await LiveEndpoints.HiddenFeaturesAsync(currentUser, db, visibleProjects, ct))
            .Where(a => ids.Contains(a.Id) && a.DeletedAt == null).ToListAsync(ct);
        comments = [.. comments.Where(a => visible.ContainsKey(a.ProjectId)).OrderByDescending(a => a.CreatedAt)];
        var authors = await ActorsAsync(db, comments.Select(a => a.AuthorUserId), ct);
        return [.. comments.Select(a => new DocCommentLinkResponse(
            a.Id, a.ProjectId, visible[a.ProjectId], a.PageUrl, Preview(a.Body, 280), a.Status.ToString(), authors[a.AuthorUserId]))];
    }

    /// <param name="copiedFrom">For a doc created as a copy: the doc it was copied from (duplicated, or a template).</param>
    internal static DocRevision Revision(Doc doc, string action, Guid actorUserId, DateTime now, Doc? copiedFrom = null) => new()
    {
        DocId = doc.Id, OrganizationId = doc.OrganizationId, Version = doc.Version, Action = action, ActorUserId = actorUserId,
        OccurredAt = now, Folder = doc.Folder, Title = doc.Title, Content = doc.Content,
        State = DocKinds.HasCards(doc.Kind) ? doc.State : null,
        CopiedFromDocId = copiedFrom?.Id, CopiedFromTitle = copiedFrom?.Title, FromTemplate = copiedFrom?.IsTemplate ?? false,
    };

    internal static async Task<Dictionary<Guid, DocActor>> ActorsAsync(PinmeldDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        var found = await db.Users.AsNoTracking().Where(u => distinct.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => new DocActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        foreach (var id in distinct.Where(id => !found.ContainsKey(id)))
        {
            found[id] = new DocActor(id, "Unknown");
        }

        return found;
    }

    private static async Task<IResult?> ReadableDocAsync(Guid docId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.View, ct, includeDeleted: true);
        return check.IsAllowed ? null : check.Denied;
    }

    private static async Task<Dictionary<Guid, List<string>>> TagsByDocAsync(PinmeldDbContext db, Guid orgId, CancellationToken ct) =>
        (await db.DocTags.AsNoTracking().Where(t => t.OrganizationId == orgId).ToListAsync(ct))
            .GroupBy(t => t.DocId).ToDictionary(g => g.Key, g => g.Select(t => t.Tag).Order(StringComparer.Ordinal).ToList());

    /// <summary>Whether a doc other than <paramref name="except"/> already has this path in the space.</summary>
    internal static Task<bool> PathTakenAsync(PinmeldDbContext db, Guid orgId, Guid? projectId, string pathKey, Guid? except, CancellationToken ct) =>
        db.Docs.AnyAsync(d => d.OrganizationId == orgId && d.ProjectId == projectId && d.DeletedAt == null && d.PathKey == pathKey && d.Id != except, ct);

    /// <summary>Every folder in a space: saved empty ones, and those (and their parents) that contain docs.</summary>
    private static async Task<List<string>> FoldersAsync(PinmeldDbContext db, Guid orgId, Guid? projectId, CancellationToken ct)
    {
        var paths = await db.DocFolders.AsNoTracking().Where(f => f.OrganizationId == orgId && f.ProjectId == projectId).Select(f => f.Path).ToListAsync(ct);
        paths.AddRange(await db.Docs.AsNoTracking().Where(d => d.OrganizationId == orgId && d.ProjectId == projectId && d.DeletedAt == null && d.Folder != "")
            .Select(d => d.Folder).Distinct().ToListAsync(ct));
        var all = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var parts = path.Split('/');
            for (var i = 1; i <= parts.Length; i++)
            {
                all.Add(string.Join('/', parts[..i]));
            }
        }

        return [.. all];
    }

    private static IResult? Validate(string? folderInput, string? titleInput, out string folder, out string title)
    {
        folder = DocPaths.NormalizeFolder(folderInput, out var folderError) ?? "";
        title = DocPaths.NormalizeTitle(titleInput, out var titleError) ?? "";
        return titleError is not null ? Invalid("title", titleError) : folderError is not null ? Invalid("folder", folderError) : null;
    }

    private static IResult Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    private static IResult Taken(string folder, string title) =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict,
            title: folder.Length > 0 ? $"There's already a doc called \"{title}\" in {folder}." : $"There's already a doc called \"{title}\".");

    private static IResult Conflict(string title) => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: title);

    internal static string Preview(string text, int length) => text.Length > length ? text[..length] + "…" : text;
}

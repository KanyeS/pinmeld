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

/// <summary>
/// Reading docs: the tree, one doc with what links to it, its text and history, and finding docs by words or title.
/// </summary>
internal static class DocQueries
{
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
        var tags = await DocTags.ByDocAsync(db, orgId, ct);
        var spaces = await SpacesAsync(db, scope, ct);
        return TypedResults.Ok(new DocTreeResponse(
            spaces[0].Folders,
            [.. docs.OrderBy(d => d.Folder, StringComparer.OrdinalIgnoreCase).ThenBy(d => d.Title, StringComparer.OrdinalIgnoreCase)
                .Select(d => new DocSummaryResponse(d.Id, d.Folder, d.Title, d.UpdatedAt, tags.GetValueOrDefault(d.Id, []), d.Icon, d.Color, d.Kind, d.ProjectId, d.FeatureId, d.IsLocked, d.IsTemplate))],
            check.Role.Grants(Permission.Comment),
            await DocTags.CountsAsync(db, orgId, ids, ct),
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
        var foldersIn = await DocFolders.ListBySpaceAsync(db, scope.OrganizationId, [.. products.Select(p => p.Id)], ct);
        var spaces = new List<DocSpaceResponse>
        {
            new(null, "General", scope.GeneralRole?.Grants(Permission.Comment) == true, foldersIn(null)),
        };
        foreach (var p in products.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            spaces.Add(new(p.Id, p.Name, scope.ProjectRoles[p.Id].Grants(Permission.Comment), foldersIn(p.Id),
                [.. features[p.Id].OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)]));
        }

        return spaces;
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

    internal static async Task<IResult> RevisionAsync(Guid docId, Guid revisionId, AccessService access, PinmeldDbContext db, CancellationToken ct)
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

    internal static async Task<IResult> LookupAsync(Guid orgId, string? q, AccessService access, PinmeldDbContext db, CancellationToken ct)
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
            return DocNames.Invalid("docId", "Only docs can be shown inside another doc.");
        }

        var content = await text.ReadAsync(docId, ct);
        if (content is null)
        {
            return TypedResults.NotFound();
        }

        var organization = await db.Organizations.AsNoTracking().Where(o => o.Id == doc.OrganizationId).Select(o => new DocOrganizationResponse(o.Id, o.Name)).SingleAsync(ct);
        return TypedResults.Ok(new DocTextResponse(doc.Id, organization, doc.ProjectId, doc.Folder, doc.Title, doc.UpdatedAt, content));
    }

    /// <summary>The comments, among <paramref name="ids"/>, that the caller can see.</summary>
    internal static async Task<List<DocCommentLinkResponse>> CommentsAsync(IReadOnlyCollection<Guid> ids, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var visibleProjects = await AccessService.VisibleProjectsAsync(currentUser, db, ct) ?? [];
        var visible = visibleProjects.ToDictionary(v => v.Project.Id, v => v.Project.Name);
        var comments = await db.Annotations.AsNoTracking().WithoutHidden(await AccessService.HiddenFeaturesAsync(currentUser, db, visibleProjects, ct))
            .Where(a => ids.Contains(a.Id) && a.DeletedAt == null).ToListAsync(ct);
        comments = [.. comments.Where(a => visible.ContainsKey(a.ProjectId)).OrderByDescending(a => a.CreatedAt)];
        var authors = await ActorsAsync(db, comments.Select(a => a.AuthorUserId), ct);
        return [.. comments.Select(a => new DocCommentLinkResponse(
            a.Id, a.ProjectId, visible[a.ProjectId], a.PageUrl, Preview(a.Body, 280), a.Status.ToString(), authors[a.AuthorUserId]))];
    }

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

    internal static string Preview(string text, int length) => text.Length > length ? text[..length] + "…" : text;
}

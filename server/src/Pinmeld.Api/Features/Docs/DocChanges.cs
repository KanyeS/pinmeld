using System.ComponentModel.DataAnnotations;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Docs;

/// <summary>
/// Changing what's around docs' text: their name, place, look and lock, and deleting and restoring them.
/// The text itself is changed live (see <see cref="DocsHub"/>) or by <see cref="DocText"/>.
/// </summary>
internal static class DocChanges
{
    /// <summary>Counts an open of the doc (anyone who can see it), and returns how busy it's been this week.</summary>
    internal static async Task<IResult> VisitAsync(Guid docId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocActivity activity, CancellationToken ct)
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
            return DocNames.Conflict("Someone else renamed or moved this doc. Reload to see the change.");
        }

        if (DocNames.Validate(request.Folder ?? doc.Folder, request.Title ?? doc.Title, out var folder, out var title) is { } invalid)
        {
            return invalid;
        }

        var newKey = DocPaths.Key(folder, title);
        if (newKey != doc.PathKey && await DocNames.PathTakenAsync(db, doc.OrganizationId, doc.ProjectId, newKey, doc.Id, ct))
        {
            return DocNames.Taken(folder, title);
        }

        var (oldPathKey, oldTitleKey) = (doc.PathKey, doc.TitleKey);
        var renamed = !string.Equals(title, doc.Title, StringComparison.Ordinal);
        var moved = !string.Equals(folder, doc.Folder, StringComparison.Ordinal);
        if (!renamed && !moved)
        {
            return TypedResults.Ok(new DocChangedResponse(await DocQueries.ResponseAsync(doc, check.Access!, currentUser, db, ct), []));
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
        db.DocRevisions.Add(DocRevision.Of(doc, renamed ? DocActions.Renamed : DocActions.Moved, userId, now));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return DocNames.Conflict("Someone else renamed or moved this doc. Reload to see the change.");
        }

        await indexer.IndexDocAsync(doc, ct);
        var move = new DocRelinking.DocMove(doc.Id, oldPathKey, oldTitleKey, doc.Folder, doc.Title);
        await DocRelinking.RewriteCommentsAsync(db, indexer, [move], userId, now, ct);
        await indexer.RelinkAsync(doc.OrganizationId, [oldPathKey, oldTitleKey, doc.PathKey, doc.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var visible = await DocRelinking.RewriteHiddenDocsAsync(db, text, relink, [move], userId, ct);
        return TypedResults.Ok(new DocChangedResponse(await DocQueries.ResponseAsync(doc, check.Access!, currentUser, db, ct), visible));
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
            return DocNames.Conflict("Someone else renamed or moved this doc. Reload to see the change.");
        }

        if (await DocNames.FeatureProblemAsync(db, request.ProjectId, request.FeatureId, ct) is { } badFeature)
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

            return TypedResults.Ok(new DocChangedResponse(await DocQueries.ResponseAsync(doc, check.Access!, currentUser, db, ct), []));
        }

        var target = await access.CheckSpaceAsync(doc.OrganizationId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!target.IsAllowed)
        {
            return target.Denied!;
        }

        if (await DocNames.PathTakenAsync(db, doc.OrganizationId, request.ProjectId, doc.PathKey, doc.Id, ct))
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
        db.DocRevisions.Add(DocRevision.Of(doc, DocActions.Moved, userId, now));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return DocNames.Conflict("Someone else renamed or moved this doc. Reload to see the change.");
        }

        // Its own links now resolve from the new space first, and links to its path may now mean it (or not).
        await indexer.IndexDocAsync(doc, ct);
        await indexer.RelinkAsync(doc.OrganizationId, [doc.PathKey, doc.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var moved = await access.CheckDocAsync(doc.Id.AsDoc(), Permission.View, ct);
        return TypedResults.Ok(new DocChangedResponse(await DocQueries.ResponseAsync(doc, moved.Access ?? check.Access!, currentUser, db, ct), []));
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
            return iconError is not null ? DocNames.Invalid("icon", iconError) : DocNames.Invalid("color", colorError!);
        }

        // Only these two columns: the doc's text and version are left alone.
        await db.Docs.Where(d => d.Id == doc.Id).ExecuteUpdateAsync(u => u.SetProperty(d => d.Icon, icon).SetProperty(d => d.Color, color), ct);
        doc.Icon = icon;
        doc.Color = color;
        return TypedResults.Ok(await DocQueries.ResponseAsync(doc, check.Access!, currentUser, db, ct));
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
        return TypedResults.Ok(await DocQueries.ResponseAsync(doc, after!, currentUser, db, ct));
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
            return DocNames.Conflict("Someone else changed this doc. Reload and try again.");
        }

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        doc.DeletedAt = now;
        doc.Version++;
        doc.UpdatedAt = now;
        doc.UpdatedByUserId = userId;
        db.DocRevisions.Add(DocRevision.Of(doc, DocActions.Deleted, userId, now));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await indexer.RelinkAsync(doc.OrganizationId, [doc.PathKey, doc.TitleKey], ct);

        // Its live edits since the last snapshot are kept with it, for a restore.
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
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

        if (await DocNames.PathTakenAsync(db, doc.OrganizationId, doc.ProjectId, doc.PathKey, doc.Id, ct))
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
        db.DocRevisions.Add(DocRevision.Of(doc, DocActions.Restored, userId, now));

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await indexer.RelinkAsync(doc.OrganizationId, [doc.PathKey, doc.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var tags = await db.DocTags.AsNoTracking().Where(t => t.DocId == doc.Id).Select(t => t.Tag).OrderBy(t => t).ToListAsync(ct);
        return TypedResults.Ok(new DocSummaryResponse(doc.Id, doc.Folder, doc.Title, doc.UpdatedAt, tags, doc.Icon, doc.Color, doc.Kind, doc.ProjectId));
    }
}

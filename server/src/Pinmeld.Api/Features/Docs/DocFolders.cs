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
/// The folders docs are in: making and deleting empty ones, and renaming or moving one with everything in it.
/// </summary>
internal static class DocFolders
{
    internal static async Task<IResult> CreateAsync(Guid orgId, FolderRequest request, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (DocPaths.NormalizeFolder(request.Path, out var error) is not { Length: > 0 } path)
        {
            return DocNames.Invalid("path", error ?? "A folder name is required.");
        }

        if (!(await ListAsync(db, orgId, request.ProjectId, ct)).Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            db.DocFolders.Add(new DocFolder { OrganizationId = orgId, ProjectId = request.ProjectId, Path = path, PathKey = path.ToLowerInvariant() });
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Created($"/api/orgs/{orgId}/docs", new DocFolderResponse(path));
    }

    /// <summary>Docs loaded at a time when a folder moves.</summary>
    private const int MoveBatchSize = 20;

    internal static async Task<IResult> MoveAsync(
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
            return DocNames.Invalid("from", "Which folder?");
        }

        if (DocPaths.NormalizeFolder(request.To, out var error) is not { Length: > 0 } to)
        {
            return DocNames.Invalid("to", error ?? "A folder name is required.");
        }

        if (!across && DocPaths.IsWithin(to, from) && !to.Equals(from, StringComparison.OrdinalIgnoreCase))
        {
            return DocNames.Invalid("to", "A folder can't go inside itself.");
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
                return DocNames.Taken(renamedFolder(doc.Folder), doc.Title);
            }
        }

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var keys = new List<string>();
        var moves = new List<DocRelinking.DocMove>();
        var relink = new HashSet<Guid>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        foreach (var batch in moving.Select(d => d.Id).Chunk(MoveBatchSize))
        {
            // The docs outside the folder that link to these, read before any of them changes.
            var linking = await db.DocLinks.Where(l => l.TargetDocId != null && batch.Contains(l.TargetDocId.Value) && l.SourceDocId != null)
                .Select(l => l.SourceDocId!.Value).Distinct().ToListAsync(ct);
            relink.UnionWith(linking.Where(id => !movingIds.Contains(id)));
            foreach (var doc in await db.Docs.Where(d => batch.Contains(d.Id)).ToListAsync(ct))
            {
                keys.Add(doc.PathKey);
                var oldPathKey = doc.PathKey;
                doc.Place(renamedFolder(doc.Folder), doc.Title);
                if (across)
                {
                    doc.ProjectId = target;
                    doc.FeatureId = null;
                }

                moves.Add(new DocRelinking.DocMove(doc.Id, oldPathKey, doc.TitleKey, doc.Folder, doc.Title));
                doc.Version++;
                doc.UpdatedAt = now;
                doc.UpdatedByUserId = userId;
                keys.Add(doc.PathKey);
                keys.Add(doc.TitleKey);
                db.DocRevisions.Add(DocRevision.Of(doc, DocActions.Moved, userId, now));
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
        await DocRelinking.RewriteCommentsAsync(db, indexer, moves, userId, now, ct);
        await indexer.RelinkAsync(orgId, keys, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new DocFolderMovedResponse(await DocRelinking.RewriteHiddenDocsAsync(db, text, [.. relink], moves, userId, ct)));
    }

    internal static async Task<IResult> DeleteAsync(Guid orgId, string path, Guid? projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckSpaceAsync(orgId.AsOrganization(), projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (DocPaths.NormalizeFolder(path, out _) is not { Length: > 0 } folder)
        {
            return DocNames.Invalid("path", "Which folder?");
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

    /// <summary>Every folder in a space: saved empty ones, and those (and their parents) that contain docs.</summary>
    internal static async Task<List<string>> ListAsync(PinmeldDbContext db, Guid orgId, Guid? projectId, CancellationToken ct)
    {
        var paths = await db.DocFolders.AsNoTracking().Where(f => f.OrganizationId == orgId && f.ProjectId == projectId).Select(f => f.Path).ToListAsync(ct);
        paths.AddRange(await db.Docs.AsNoTracking().Where(d => d.OrganizationId == orgId && d.ProjectId == projectId && d.DeletedAt == null && d.Folder != "")
            .Select(d => d.Folder).Distinct().ToListAsync(ct));
        return WithParents(paths);
    }

    /// <summary>Like <see cref="ListAsync"/>, for General and these products at once: look them up by product, or null for General.</summary>
    internal static async Task<Func<Guid?, List<string>>> ListBySpaceAsync(PinmeldDbContext db, Guid orgId, IReadOnlyCollection<Guid> productIds, CancellationToken ct)
    {
        var rows = await db.DocFolders.AsNoTracking().Where(f => f.OrganizationId == orgId && (f.ProjectId == null || productIds.Contains(f.ProjectId.Value)))
            .Select(f => new { f.ProjectId, f.Path }).ToListAsync(ct);
        rows.AddRange(await db.Docs.AsNoTracking().Where(d => d.OrganizationId == orgId && (d.ProjectId == null || productIds.Contains(d.ProjectId.Value)) && d.DeletedAt == null && d.Folder != "")
            .Select(d => new { d.ProjectId, Path = d.Folder }).Distinct().ToListAsync(ct));
        var paths = rows.ToLookup(r => r.ProjectId, r => r.Path);
        return space => WithParents(paths[space]);
    }

    private static List<string> WithParents(IEnumerable<string> paths)
    {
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
}

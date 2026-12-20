using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Media;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Storage;

/// <summary>What takes up space: how much there is of each kind, and the things themselves, described for people.</summary>
internal sealed class StorageInventory(PinmeldDbContext db, StorageMeter meter, IOptions<MediaOptions> media, TimeProvider clock, IBoardPictures boardPictures)
{
    public const int PageSize = 50;
    internal const int TrashLimit = 2000;

    public async Task<StorageOverviewResponse> OverviewAsync(StorageScope scope, CancellationToken ct)
    {
        var limits = await meter.LimitsAsync(ct);
        var usage = await meter.UsageAsync(ct);
        var categories = await CategoriesAsync(scope, ct);
        var backend = media.Value.S3Bucket is { Length: > 0 } ? "s3" : "disk";
        if (scope.OrganizationId is not { } orgId)
        {
            var orgs = usage.Orgs.OrderByDescending(o => o.Value.TotalBytes).Select(o =>
            {
                var limit = StorageMeter.OrgLimit(o.Value, limits);
                return new StorageOrganizationResponse(o.Key, o.Value.Name, o.Value.FileBytes, o.Value.DatabaseBytes, o.Value.LimitBytes, limit,
                    limit is { } l ? StorageMeter.Percent(o.Value.TotalBytes, l) : 0);
            }).ToList();
            return new StorageOverviewResponse(
                new StorageUsageResponse(usage.TotalBytes, limits.TotalBytes, limits.TotalBytes is { } t ? StorageMeter.Percent(usage.TotalBytes, t) : 0, limits.WarnPercent),
                usage.FileBytes, usage.DatabaseBytes, usage.DatabaseFileBytes, backend, categories, orgs, [],
                new StorageLimitsResponse(limits.TotalBytes, limits.DefaultOrgBytes, limits.WarnPercent, limits.FromAdmin));
        }

        usage.Orgs.TryGetValue(orgId, out var org);
        var orgLimit = StorageMeter.OrgLimit(org, limits);
        var used = org?.TotalBytes ?? 0;
        return new StorageOverviewResponse(
            new StorageUsageResponse(used, orgLimit, orgLimit is { } ol ? StorageMeter.Percent(used, ol) : 0, limits.WarnPercent),
            org?.FileBytes ?? 0, org?.DatabaseBytes ?? 0, null, backend, categories, [], await ProductsAsync(orgId, ct), null);
    }

    internal async Task<List<StorageCategoryResponse>> CategoriesAsync(StorageScope scope, CancellationToken ct)
    {
        var org = scope.OrganizationId;
        var files = await Files(scope).GroupBy(o => o.Kind).Select(g => new { Kind = g.Key, Bytes = g.Sum(o => o.Size), Count = g.Count() }).ToListAsync(ct);
        long FileBytes(string category) => files.Where(f => StorageCategories.FileKinds(category).Contains(f.Kind)).Sum(f => f.Bytes);
        int FileCount(string category) => files.Where(f => StorageCategories.FileKinds(category).Contains(f.Kind)).Sum(f => f.Count);

        var shotBytes = await Screenshots(scope).SumAsync(x => x.Bytes, ct);
        var shotCount = await Screenshots(scope).CountAsync(ct);
        var history = await HistoryGroups(scope).ToListAsync(ct);
        var liveDocs = db.Docs.AsNoTracking().Where(d => d.DeletedAt == null && (org == null || d.OrganizationId == org));
        var docBytes = await liveDocs.SumAsync(d => (long)(d.State == null ? 0 : d.State.Length) + d.Content.Length, ct);
        var docCount = await liveDocs.CountAsync(ct);
        var trash = await TrashAsync(scope, ct);
        var unused = await UnusedPicturesAsync(scope, null, ct);

        var list = new List<StorageCategoryResponse>
        {
            new(StorageCategories.Videos, "Recordings and videos", "Videos of the tab recorded with comments, and videos added to docs.", FileBytes(StorageCategories.Videos), FileCount(StorageCategories.Videos), true),
            new(StorageCategories.Captures, "Full-page captures", "Full-page screenshots and recording previews kept with comments.", FileBytes(StorageCategories.Captures), FileCount(StorageCategories.Captures), true),
            new(StorageCategories.UnusedPictures, "Pictures no longer on a board", "Pictures taken off their board (or never placed). Only the board's history still shows them.",
                unused.Sum(f => f.Size), unused.Count, true),
            new(StorageCategories.BoardImages, "Board and doc pictures", "Pictures added to boards and docs.", FileBytes(StorageCategories.BoardImages), FileCount(StorageCategories.BoardImages), true),
            new(StorageCategories.SiteMapScreenshots, "Site map screenshots", "Full-page screenshots of site maps' pages, from each map's latest run.",
                FileBytes(StorageCategories.SiteMapScreenshots), FileCount(StorageCategories.SiteMapScreenshots), true),
            new(StorageCategories.Screenshots, "Comment screenshots", "The small screenshot of the page taken with each comment.", shotBytes, shotCount, true),
            new(StorageCategories.History, "Doc history", "Earlier versions of docs and boards. The current version is always kept.", history.Sum(h => h.Bytes), history.Count, true),
            new(StorageCategories.Trash, "Trash", "Deleted docs and comments that can still be restored, with their files.", trash.Sum(t => t.Size), trash.Count, true),
        };
        if (org is null)
        {
            list.Add(new(StorageCategories.Unattached, "Unattached files", "Files nothing uses any more, such as uploads that never finished.",
                FileBytes(StorageCategories.Unattached), FileCount(StorageCategories.Unattached), true));
        }

        list.Add(new(StorageCategories.Sites, "Hosted sites", "The files of uploaded sites (the live version and up to two before it). Delete a site to free this.",
            FileBytes(StorageCategories.Sites), FileCount(StorageCategories.Sites), false));
        list.Add(new(StorageCategories.FigmaFrames, "Figma frames", "Pictures of Figma frames shown in Pinmeld, kept until the file changes. Unlink a Figma file to free this.",
            FileBytes(StorageCategories.FigmaFrames), FileCount(StorageCategories.FigmaFrames), false));
        list.Add(new(StorageCategories.Docs, "Docs", "Docs and boards as they are now. Delete docs themselves to free this.", docBytes, docCount, false));
        return list;
    }

    internal async Task<List<StorageProductResponse>> ProductsAsync(Guid orgId, CancellationToken ct)
    {
        var files = await db.StoredObjects.AsNoTracking().Where(o => o.OrganizationId == orgId && o.ProjectId != null)
            .GroupBy(o => o.ProjectId!.Value).Select(g => new { g.Key, Bytes = g.Sum(o => o.Size) }).ToListAsync(ct);
        var shots = await db.AnnotationScreenshots.AsNoTracking().Join(db.Annotations.InOrganization(db, orgId), s => s.AnnotationId, a => a.Id, (s, a) => new { a.ProjectId, s.Bytes })
            .GroupBy(x => x.ProjectId).Select(g => new { g.Key, Bytes = g.Sum(x => (long)x.Bytes.Length) }).ToListAsync(ct);
        var names = await db.Projects.AsNoTracking().Where(p => p.OrganizationId == orgId).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        return names.Select(n => new StorageProductResponse(n.Key, n.Value,
                files.Where(f => f.Key == n.Key).Sum(f => f.Bytes) + shots.Where(s => s.Key == n.Key).Sum(s => s.Bytes)))
            .Where(p => p.Bytes > 0).OrderByDescending(p => p.Bytes).ToList();
    }

    public async Task<StorageItemsResponse?> ItemsAsync(StorageScope scope, string category, int offset, CancellationToken ct)
    {
        offset = Math.Max(0, offset);
        List<StorageItemResponse> items;
        int total;
        switch (category)
        {
            case StorageCategories.Videos or StorageCategories.Captures or StorageCategories.BoardImages or StorageCategories.SiteMapScreenshots:
            case StorageCategories.Unattached when scope.OrganizationId is null:
            {
                var kinds = StorageCategories.FileKinds(category);
                var query = Files(scope).Where(o => kinds.Contains(o.Kind));
                total = await query.CountAsync(ct);
                items = await DescribeFilesAsync(await query.OrderByDescending(o => o.Size).ThenBy(o => o.Id).Skip(offset).Take(PageSize).ToListAsync(ct), ct);
                break;
            }

            case StorageCategories.UnusedPictures:
            {
                var all = await UnusedPicturesAsync(scope, null, ct);
                total = all.Count;
                var page = all.OrderByDescending(o => o.Size).ThenBy(o => o.Id).Skip(offset).Take(PageSize).ToList();
                items = await DescribeFilesAsync(page, ct, page.Select(o => o.Id).ToHashSet());
                break;
            }

            case StorageCategories.Screenshots:
            {
                var query = Screenshots(scope);
                total = await query.CountAsync(ct);
                var rows = await query.OrderByDescending(s => s.Bytes).ThenBy(s => s.AnnotationId).Skip(offset).Take(PageSize).ToListAsync(ct);
                items = await DescribeScreenshotsAsync(rows, ct);
                break;
            }

            case StorageCategories.History:
            {
                var query = HistoryGroups(scope);
                total = await query.CountAsync(ct);
                var rows = await query.OrderByDescending(h => h.Bytes).ThenBy(h => h.DocId).Skip(offset).Take(PageSize).ToListAsync(ct);
                items = await DescribeHistoryAsync(rows, ct);
                break;
            }

            case StorageCategories.Trash:
            {
                var all = await TrashAsync(scope, ct);
                total = all.Count;
                items = all.OrderByDescending(t => t.Size).ThenBy(t => t.Id, StringComparer.Ordinal).Skip(offset).Take(PageSize).ToList();
                break;
            }

            default:
                return null;
        }

        return new StorageItemsResponse(items, total, offset + items.Count < total ? offset + items.Count : null);
    }

    /// <summary>
    /// Board pictures that aren't on their board any more: taken off it, or uploaded and never placed. Pictures from the last hour are
    /// left out, since a picture is uploaded just before its card is added. Deleted boards' pictures are in the trash instead.
    /// </summary>
    internal async Task<List<StoredObject>> UnusedPicturesAsync(StorageScope scope, IReadOnlyCollection<Guid>? onlyBoards, CancellationToken ct)
    {
        var settled = clock.GetUtcNow().UtcDateTime.AddHours(-1);
        var pictures = await Files(scope)
            .Where(o => o.Kind == StoredObjectKinds.BoardImage && o.DocId != null && o.CreatedAt < settled && (onlyBoards == null || onlyBoards.Contains(o.DocId!.Value)))
            .ToListAsync(ct);
        var boardIds = pictures.Select(p => p.DocId!.Value).Distinct().ToList();
        if (boardIds.Count == 0)
        {
            return [];
        }

        var boards = await db.Docs.AsNoTracking().Where(d => boardIds.Contains(d.Id) && d.DeletedAt == null)
            .Select(d => new { d.Id, d.State, d.SnapshotSeq }).ToListAsync(ct);
        var updates = (await db.DocUpdates.AsNoTracking().Where(u => boardIds.Contains(u.DocId)).OrderBy(u => u.Seq)
            .Select(u => new { u.DocId, u.Seq, u.Bytes }).ToListAsync(ct)).ToLookup(u => u.DocId);
        var unused = new List<StoredObject>();
        foreach (var board in boards)
        {
            var onBoard = boardPictures.MediaIds(board.State, updates[board.Id].Where(u => u.Seq > board.SnapshotSeq).Select(u => u.Bytes));
            unused.AddRange(pictures.Where(p => p.DocId == board.Id && !onBoard.Contains(p.StorageKey[(p.StorageKey.LastIndexOf('/') + 1)..])));
        }

        return unused;
    }

    internal IQueryable<StoredObject> Files(StorageScope scope) =>
        scope.OrganizationId is { } org ? db.StoredObjects.AsNoTracking().Where(o => o.OrganizationId == org) : db.StoredObjects.AsNoTracking();

    /// <summary>Set by member, not by constructor, so queries can go on filtering and sorting on it.</summary>
    internal sealed class ShotRow
    {
        public Guid AnnotationId { get; init; }

        public Guid OrganizationId { get; init; }

        public Guid ProjectId { get; init; }

        public long Bytes { get; init; }

        public DateTime CreatedAt { get; init; }
    }

    internal IQueryable<ShotRow> Screenshots(StorageScope scope)
    {
        var comments = scope.OrganizationId is { } org ? db.Annotations.InOrganization(db, org) : db.Annotations;
        return db.AnnotationScreenshots.AsNoTracking()
            .Join(comments, s => s.AnnotationId, a => a.Id, (s, a) => new { s, a })
            .Select(x => new ShotRow { AnnotationId = x.s.AnnotationId, OrganizationId = x.a.OrganizationId, ProjectId = x.a.ProjectId, Bytes = x.s.Bytes.Length, CreatedAt = x.s.CreatedAt });
    }

    internal sealed class HistoryRow
    {
        public Guid DocId { get; init; }

        public int Count { get; init; }

        public long Bytes { get; init; }
    }

    /// <summary>Docs with more than one version, and what all their versions take.</summary>
    internal IQueryable<HistoryRow> HistoryGroups(StorageScope scope)
    {
        var org = scope.OrganizationId;
        return db.DocRevisions.AsNoTracking().Where(r => org == null || r.OrganizationId == org)
            .GroupBy(r => r.DocId)
            .Select(g => new HistoryRow { DocId = g.Key, Count = g.Count(), Bytes = g.Sum(r => (long)(r.State == null ? 0 : r.State.Length) + r.Content.Length) })
            .Where(h => h.Count > 1);
    }

    /// <summary>Deleted docs and comments, each with everything that goes when it's deleted for good.</summary>
    internal async Task<List<StorageItemResponse>> TrashAsync(StorageScope scope, CancellationToken ct, IReadOnlyCollection<Guid>? onlyDocs = null, IReadOnlyCollection<Guid>? onlyComments = null)
    {
        var org = scope.OrganizationId;
        var docsQuery = db.Docs.AsNoTracking().Where(d => d.DeletedAt != null && (org == null || d.OrganizationId == org));
        var commentsQuery = db.Annotations.AsNoTracking().Where(a => a.DeletedAt != null);
        if (org is { } orgId)
        {
            commentsQuery = onlyComments is null ? commentsQuery.InOrganization(db, orgId) : commentsQuery.Where(a => a.OrganizationId == orgId);
        }

        if (onlyDocs is not null)
        {
            docsQuery = docsQuery.Where(d => onlyDocs.Contains(d.Id));
            commentsQuery = commentsQuery.Where(a => onlyComments!.Contains(a.Id));
        }

        var docs = await docsQuery.OrderByDescending(d => d.DeletedAt).Take(TrashLimit)
            .Select(d => new { d.Id, d.OrganizationId, d.Title, d.Folder, d.Kind, DeletedAt = d.DeletedAt!.Value, d.UpdatedByUserId, Bytes = (long)(d.State == null ? 0 : d.State.Length) + d.Content.Length })
            .ToListAsync(ct);
        var comments = await commentsQuery.OrderByDescending(a => a.DeletedAt).Take(TrashLimit)
            .Select(a => new { a.Id, a.OrganizationId, a.ProjectId, a.Body, a.PageUrl, DeletedAt = a.DeletedAt!.Value, a.AuthorUserId })
            .ToListAsync(ct);

        var docIds = docs.Select(d => d.Id).ToList();
        var commentIds = comments.Select(c => c.Id).ToList();
        var revisions = await db.DocRevisions.AsNoTracking().Where(r => docIds.Contains(r.DocId)).GroupBy(r => r.DocId)
            .Select(g => new { g.Key, Bytes = g.Sum(r => (long)(r.State == null ? 0 : r.State.Length) + r.Content.Length), Count = g.Count() }).ToDictionaryAsync(x => x.Key, ct);
        var updates = await db.DocUpdates.AsNoTracking().Where(u => docIds.Contains(u.DocId)).GroupBy(u => u.DocId)
            .Select(g => new { g.Key, Bytes = g.Sum(u => (long)u.Bytes.Length) }).ToDictionaryAsync(x => x.Key, x => x.Bytes, ct);
        var docFiles = await db.StoredObjects.AsNoTracking().Where(o => o.DocId != null && docIds.Contains(o.DocId.Value)).GroupBy(o => o.DocId!.Value)
            .Select(g => new { g.Key, Bytes = g.Sum(o => o.Size), Count = g.Count() }).ToDictionaryAsync(x => x.Key, ct);
        var commentFiles = await db.StoredObjects.AsNoTracking().Where(o => o.AnnotationId != null && commentIds.Contains(o.AnnotationId.Value)).GroupBy(o => o.AnnotationId!.Value)
            .Select(g => new { g.Key, Bytes = g.Sum(o => o.Size), Count = g.Count() }).ToDictionaryAsync(x => x.Key, ct);
        var shots = await db.AnnotationScreenshots.AsNoTracking().Where(s => commentIds.Contains(s.AnnotationId))
            .Select(s => new { s.AnnotationId, Bytes = (long)s.Bytes.Length }).ToDictionaryAsync(x => x.AnnotationId, x => x.Bytes, ct);
        var orgNames = await OrgNamesAsync(docs.Select(d => d.OrganizationId).Concat(comments.Select(c => c.OrganizationId)), ct);
        var people = await PeopleAsync(docs.Select(d => d.UpdatedByUserId).Concat(comments.Select(c => c.AuthorUserId)), ct);

        var items = docs.Select(d =>
        {
            var history = revisions.GetValueOrDefault(d.Id);
            var files = docFiles.GetValueOrDefault(d.Id);
            var size = d.Bytes + (history?.Bytes ?? 0) + updates.GetValueOrDefault(d.Id) + (files?.Bytes ?? 0);
            var what = d.Kind switch { DocKinds.Board => "Board", DocKinds.Kanban => "Kanban", DocKinds.Site => "Hosted site", DocKinds.SiteMap => "Site map", _ => "Doc" };
            var detail = $"{what}{(d.Folder.Length > 0 ? $" in {d.Folder}" : "")}"
                + (history is { Count: > 0 } ? $" · {history.Count} versions" : "") + (files is { Count: > 0 } ? $" · {files.Count} {(d.Kind == DocKinds.Site ? "files" : "pictures or videos")}" : "");
            return new StorageItemResponse($"trash-doc:{d.Id}", StorageCategories.Trash, d.Title, detail, size, d.DeletedAt,
                d.OrganizationId, orgNames.GetValueOrDefault(d.OrganizationId), people.GetValueOrDefault(d.UpdatedByUserId), null, d.Id, d.Kind, null);
        }).Concat(comments.Select(c =>
        {
            var files = commentFiles.GetValueOrDefault(c.Id);
            var size = (files?.Bytes ?? 0) + shots.GetValueOrDefault(c.Id) + Encoding.UTF8.GetByteCount(c.Body);
            return new StorageItemResponse($"trash-comment:{c.Id}", StorageCategories.Trash, Excerpt(c.Body, "Comment"), $"Comment on {Page(c.PageUrl)}", size, c.DeletedAt,
                c.OrganizationId, orgNames.GetValueOrDefault(c.OrganizationId), people.GetValueOrDefault(c.AuthorUserId), c.Id, null, null, c.ProjectId);
        })).ToList();
        return items;
    }

    internal async Task<List<StorageItemResponse>> DescribeFilesAsync(List<StoredObject> files, CancellationToken ct, IReadOnlySet<Guid>? unusedPictures = null)
    {
        var commentIds = files.Where(f => f.AnnotationId != null).Select(f => f.AnnotationId!.Value).Distinct().ToList();
        var docIds = files.Where(f => f.DocId != null).Select(f => f.DocId!.Value).Distinct().ToList();
        var comments = await db.Annotations.AsNoTracking().Where(a => commentIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => new { a.Body, a.PageUrl, a.DeletedAt }, ct);
        var docs = await db.Docs.AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => new { d.Title, d.Kind, d.DeletedAt }, ct);
        var orgNames = await OrgNamesAsync(files.Where(f => f.OrganizationId != null).Select(f => f.OrganizationId!.Value), ct);
        var people = await PeopleAsync(files.Where(f => f.UploadedByUserId != null).Select(f => f.UploadedByUserId!.Value), ct);

        return files.Select(f =>
        {
            string title, detail;
            if (f.AnnotationId is { } a && comments.TryGetValue(a, out var comment))
            {
                var what = f.Kind switch
                {
                    StoredObjectKinds.CommentVideo => "Recording",
                    StoredObjectKinds.CommentThumbnail => "Recording preview",
                    _ => "Full-page screenshot",
                };
                title = Excerpt(comment.Body, "Comment");
                detail = $"{what} · {Page(comment.PageUrl)}{(comment.DeletedAt != null ? " · comment deleted" : "")}";
            }
            else if (f.DocId is { } d && docs.TryGetValue(d, out var doc))
            {
                title = $"{(f.Kind == StoredObjectKinds.DocVideo ? "Video" : "Picture")} on “{doc.Title}”";
                detail = f.Kind == StoredObjectKinds.SiteMapScreenshot
                    ? doc.DeletedAt != null ? "Site map deleted" : "Page screenshot from the latest run"
                    : f.Kind is StoredObjectKinds.DocImage or StoredObjectKinds.DocVideo
                    ? doc.DeletedAt != null ? "Doc deleted" : "In the doc"
                    : doc.DeletedAt != null ? "Board deleted" : unusedPictures?.Contains(f.Id) == true ? "No longer on the board" : "On the board";
            }
            else
            {
                title = f.StorageKey;
                detail = f.Kind == StoredObjectKinds.Unattached ? "Not used by anything" : "What it belonged to is gone";
            }

            return new StorageItemResponse($"file:{f.Id}", StorageCategories.Of(f.Kind), title, detail, f.Size, f.CreatedAt,
                f.OrganizationId, f.OrganizationId is { } o ? orgNames.GetValueOrDefault(o) : null,
                f.UploadedByUserId is { } u ? people.GetValueOrDefault(u) : null,
                f.AnnotationId, f.DocId, f.DocId is { } dd && docs.TryGetValue(dd, out var dk) ? dk.Kind : null, f.ProjectId);
        }).ToList();
    }

    internal async Task<List<StorageItemResponse>> DescribeScreenshotsAsync(List<ShotRow> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.AnnotationId).ToList();
        var comments = await db.Annotations.AsNoTracking().Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => new { a.Body, a.PageUrl, a.AuthorUserId }, ct);
        var orgNames = await OrgNamesAsync(rows.Select(r => r.OrganizationId), ct);
        var people = await PeopleAsync(comments.Values.Select(c => c.AuthorUserId), ct);
        return rows.Select(r =>
        {
            var c = comments[r.AnnotationId];
            return new StorageItemResponse($"screenshot:{r.AnnotationId}", StorageCategories.Screenshots, Excerpt(c.Body, "Comment"), $"Screenshot · {Page(c.PageUrl)}",
                r.Bytes, r.CreatedAt, r.OrganizationId, orgNames.GetValueOrDefault(r.OrganizationId), people.GetValueOrDefault(c.AuthorUserId), r.AnnotationId, null, null, r.ProjectId);
        }).ToList();
    }

    /// <summary>Each doc's history, sized as what trimming frees: every version but the newest.</summary>
    internal async Task<List<StorageItemResponse>> DescribeHistoryAsync(List<HistoryRow> rows, CancellationToken ct)
    {
        var ids = rows.Select(r => r.DocId).ToList();
        var docs = await db.Docs.AsNoTracking().Where(d => ids.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => new { d.Title, d.Kind, d.OrganizationId, d.UpdatedAt }, ct);
        var newest = await db.DocRevisions.AsNoTracking().Where(r => ids.Contains(r.DocId)).GroupBy(r => r.DocId)
            .Select(g => new
            {
                g.Key,
                Bytes = g.OrderByDescending(r => r.OccurredAt).ThenByDescending(r => r.Id).Select(r => (long)(r.State == null ? 0 : r.State.Length) + r.Content.Length).First(),
                Oldest = g.Min(r => r.OccurredAt),
            })
            .ToDictionaryAsync(x => x.Key, ct);
        var orgNames = await OrgNamesAsync(docs.Values.Select(d => d.OrganizationId), ct);
        return rows.Where(r => docs.ContainsKey(r.DocId)).Select(r =>
        {
            var d = docs[r.DocId];
            var n = newest[r.DocId];
            return new StorageItemResponse($"history:{r.DocId}", StorageCategories.History, d.Title, $"{r.Count - 1} earlier versions, back to {n.Oldest:d MMM yyyy}",
                Math.Max(0, r.Bytes - n.Bytes), n.Oldest, d.OrganizationId, orgNames.GetValueOrDefault(d.OrganizationId), null, null, r.DocId, d.Kind, null);
        }).ToList();
    }

    internal async Task<Dictionary<Guid, string>> OrgNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Organizations.AsNoTracking().Where(o => list.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name, ct);
    }

    internal async Task<Dictionary<Guid, string>> PeopleAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Users.AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.PreferredName ?? u.DisplayName, ct);
    }

    internal static string Excerpt(string text, string fallback)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length == 0 ? fallback : line.Length > 80 ? line[..79] + "…" : line;
    }

    internal static string Page(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host + (uri.AbsolutePath == "/" ? "" : uri.AbsolutePath) : url;
}

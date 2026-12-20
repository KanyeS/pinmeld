using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Media;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Storage;

/// <param name="UsedBytes">What's stored, against <paramref name="LimitBytes"/>.</param>
/// <param name="LimitBytes">The cap that applies; null for none.</param>
public sealed record StorageUsageResponse(long UsedBytes, long? LimitBytes, int Percent, int WarnPercent);

/// <param name="Id">videos, captures, board-images, screenshots, history, trash, unattached, or docs (current docs, which can't be deleted here).</param>
public sealed record StorageCategoryResponse(string Id, string Label, string Description, long Bytes, int Count, bool Deletable);

/// <param name="OwnLimitBytes">Its own cap, if an administrator set one.</param>
/// <param name="LimitBytes">The cap that applies: its own, or the default for organisations.</param>
public sealed record StorageOrganizationResponse(Guid Id, string Name, long FileBytes, long DatabaseBytes, long? OwnLimitBytes, long? LimitBytes, int Percent);

public sealed record StorageProductResponse(Guid Id, string Name, long Bytes);

/// <param name="FromAdmin">Whether an administrator saved these, or they come from the server's configuration.</param>
public sealed record StorageLimitsResponse(long? TotalBytes, long? DefaultOrgBytes, int WarnPercent, bool FromAdmin);

/// <summary>What's stored, where, and the caps on it.</summary>
/// <param name="DatabaseFileBytes">For the whole server only: the database file on disk. Space freed in it is reused rather than given back.</param>
/// <param name="Backend">Where files are kept: s3 or disk.</param>
/// <param name="Organizations">For the whole server only: each organisation's share.</param>
/// <param name="Products">For one organisation: what its products' comments take.</param>
/// <param name="Limits">For the whole server only: the caps an administrator can change.</param>
public sealed record StorageOverviewResponse(
    StorageUsageResponse Usage, long FileBytes, long DatabaseBytes, long? DatabaseFileBytes, [property: AllowedValues("s3", "disk")] string Backend,
    List<StorageCategoryResponse> Categories, List<StorageOrganizationResponse> Organizations, List<StorageProductResponse> Products, StorageLimitsResponse? Limits);

/// <summary>Something that can be deleted to free space.</summary>
/// <param name="Id">What to send to preview and delete, e.g. <c>file:…</c>, <c>history:…</c>, <c>trash-doc:…</c>.</param>
/// <param name="Title">What it is, for people: the comment's text, or the doc's or board's title.</param>
/// <param name="Detail">More about it: the page a comment is on, or how many versions a doc's history has.</param>
/// <param name="Size">The bytes deleting it frees.</param>
/// <param name="At">When it was made (for trash: when it was deleted).</param>
/// <param name="AnnotationId">The comment it belongs to, for a link.</param>
/// <param name="DocId">The doc or board it belongs to, for a link.</param>
public sealed record StorageItemResponse(
    string Id, string Category, string Title, string? Detail, long Size, DateTime At, Guid? OrganizationId, string? OrganizationName, string? By,
    Guid? AnnotationId, Guid? DocId, string? DocKind, Guid? ProjectId);

/// <param name="NextOffset">Where the next page starts; null on the last.</param>
public sealed record StorageItemsResponse(List<StorageItemResponse> Items, int Total, int? NextOffset);

/// <param name="ItemIds">Items' <see cref="StorageItemResponse.Id"/>s, at most 500.</param>
public sealed record StoragePreviewRequest(IReadOnlyList<string> ItemIds);

/// <param name="ConfirmToken">From the preview: the delete goes ahead only if what would be deleted is still exactly what it showed.</param>
public sealed record StorageDeleteRequest(IReadOnlyList<string> ItemIds, string ConfirmToken);

/// <summary>What deleting would do, before anything is deleted.</summary>
/// <param name="Items">Everything that would go, including what goes with it (a recording's preview still).</param>
/// <param name="Consequences">What people will notice, in plain sentences.</param>
/// <param name="ConfirmToken">Send back to delete, within 10 minutes.</param>
public sealed record StoragePreviewResponse(long BytesFreed, List<StorageItemResponse> Items, List<string> Consequences, string ConfirmToken);

public sealed record StorageDeletedResponse(int Deleted, long BytesFreed);

/// <summary>Which storage: one organisation's, or (null) the whole server's.</summary>
internal readonly record struct StorageScope(Guid? OrganizationId);

internal static class StorageCategories
{
    public const string Videos = "videos";
    public const string Captures = "captures";
    public const string BoardImages = "board-images";
    public const string UnusedPictures = "unused-pictures";
    public const string Screenshots = "screenshots";
    public const string History = "history";
    public const string Trash = "trash";
    public const string Unattached = "unattached";
    public const string Docs = "docs";
    public const string Sites = "sites";
    public const string FigmaFrames = "figma";
    public const string SiteMapScreenshots = "sitemap-screenshots";

    public static string[] FileKinds(string category) => category switch
    {
        Videos => [StoredObjectKinds.CommentVideo, StoredObjectKinds.DocVideo],
        Captures => [StoredObjectKinds.CommentFullPage, StoredObjectKinds.CommentThumbnail],
        BoardImages => [StoredObjectKinds.BoardImage, StoredObjectKinds.DocImage],
        Unattached => [StoredObjectKinds.Unattached],
        Sites => [StoredObjectKinds.SiteFile],
        FigmaFrames => [StoredObjectKinds.FigmaFrame],
        SiteMapScreenshots => [StoredObjectKinds.SiteMapScreenshot],
        _ => [],
    };

    public static string Of(string kind) => kind switch
    {
        StoredObjectKinds.CommentVideo or StoredObjectKinds.DocVideo => Videos,
        StoredObjectKinds.BoardImage or StoredObjectKinds.DocImage => BoardImages,
        StoredObjectKinds.Unattached => Unattached,
        StoredObjectKinds.SiteFile => Sites,
        StoredObjectKinds.FigmaFrame => FigmaFrames,
        StoredObjectKinds.SiteMapScreenshot => SiteMapScreenshots,
        _ => Captures,
    };
}

/// <summary>Finds what takes up space, shows what deleting it would do, and deletes it.</summary>
internal sealed partial class StorageCleanup(
    PinmeldDbContext db, IMediaStore store, StorageMeter meter, AuditLog audit, IDataProtectionProvider protection, IOptions<MediaOptions> media,
    TimeProvider clock, ILogger<StorageCleanup> logger, IBoardPictures boardPictures)
{
    public const int MaxSelection = 500;
    public const int PageSize = 50;
    private const int TrashLimit = 2000;
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(10);

    private ITimeLimitedDataProtector Protector => protection.CreateProtector("Pinmeld.Storage.Delete.v1").ToTimeLimitedDataProtector();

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

    private async Task<List<StorageCategoryResponse>> CategoriesAsync(StorageScope scope, CancellationToken ct)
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

    private async Task<List<StorageProductResponse>> ProductsAsync(Guid orgId, CancellationToken ct)
    {
        var files = await db.StoredObjects.AsNoTracking().Where(o => o.OrganizationId == orgId && o.ProjectId != null)
            .GroupBy(o => o.ProjectId!.Value).Select(g => new { g.Key, Bytes = g.Sum(o => o.Size) }).ToListAsync(ct);
        var shots = await db.AnnotationScreenshots.AsNoTracking().Join(db.Annotations, s => s.AnnotationId, a => a.Id, (s, a) => new { a.OrganizationId, a.ProjectId, s.Bytes })
            .Where(x => x.OrganizationId == orgId).GroupBy(x => x.ProjectId).Select(g => new { g.Key, Bytes = g.Sum(x => (long)x.Bytes.Length) }).ToListAsync(ct);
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

    // ---- What a selection deletes ----

    private sealed class Plan
    {
        public List<StoredObject> Files { get; } = [];

        public List<StorageItemResponse> FileItems { get; } = [];

        /// <summary>Of <see cref="Files"/>, the board pictures that aren't on their board any more.</summary>
        public HashSet<Guid> UnusedPictures { get; } = [];

        public List<(Guid AnnotationId, StorageItemResponse Item)> Screenshots { get; } = [];

        public List<(Guid DocId, Guid KeepRevisionId, int Versions, StorageItemResponse Item)> History { get; } = [];

        public List<(Guid DocId, string Kind, StorageItemResponse Item)> TrashDocs { get; } = [];

        public List<(Guid AnnotationId, StorageItemResponse Item)> TrashComments { get; } = [];

        /// <summary>Files that go with trashed docs and comments.</summary>
        public List<StoredObject> TrashFiles { get; } = [];

        public IEnumerable<StorageItemResponse> Items =>
            FileItems.Concat(Screenshots.Select(s => s.Item)).Concat(History.Select(h => h.Item)).Concat(TrashDocs.Select(t => t.Item)).Concat(TrashComments.Select(t => t.Item));

        public long Bytes => Items.Sum(i => i.Size);
    }

    /// <summary>Resolves a selection, or says why it can't be: unknown ids, or ones outside the scope.</summary>
    private async Task<(Plan? Plan, string? Error)> PlanAsync(StorageScope scope, IReadOnlyList<string> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct(StringComparer.Ordinal).ToList();
        if (distinct.Count == 0)
        {
            return (null, "Choose something to delete.");
        }

        if (distinct.Count > MaxSelection)
        {
            return (null, $"Choose at most {MaxSelection} items at a time.");
        }

        var parsed = new Dictionary<string, List<Guid>>();
        foreach (var id in distinct)
        {
            var colon = id.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0 || !Guid.TryParse(id[(colon + 1)..], out var guid))
            {
                return (null, $"\"{id}\" isn't something that can be deleted.");
            }

            var prefix = id[..colon];
            if (prefix is not ("file" or "screenshot" or "history" or "trash-doc" or "trash-comment"))
            {
                return (null, $"\"{id}\" isn't something that can be deleted.");
            }

            (parsed.TryGetValue(prefix, out var list) ? list : parsed[prefix] = []).Add(guid);
        }

        var plan = new Plan();
        var missing = false;
        if (parsed.TryGetValue("file", out var fileIds))
        {
            var files = await Files(scope).Where(o => fileIds.Contains(o.Id)).ToListAsync(ct);
            missing |= files.Count != fileIds.Count;

            // A recording's preview still is only there for the recording: it goes with it.
            var videoComments = files.Where(f => f.Kind == StoredObjectKinds.CommentVideo && f.AnnotationId != null).Select(f => f.AnnotationId!.Value).ToList();
            if (videoComments.Count > 0)
            {
                var stills = await Files(scope).Where(o => o.Kind == StoredObjectKinds.CommentThumbnail && videoComments.Contains(o.AnnotationId!.Value)).ToListAsync(ct);
                files.AddRange(stills.Where(s => files.All(f => f.Id != s.Id)));
            }

            var boards = files.Where(f => f.Kind == StoredObjectKinds.BoardImage && f.DocId != null).Select(f => f.DocId!.Value).Distinct().ToList();
            if (boards.Count > 0)
            {
                plan.UnusedPictures.UnionWith((await UnusedPicturesAsync(scope, boards, ct)).Select(o => o.Id));
            }

            plan.Files.AddRange(files);
            plan.FileItems.AddRange(await DescribeFilesAsync(files, ct, plan.UnusedPictures));
        }

        if (parsed.TryGetValue("screenshot", out var shotIds))
        {
            var rows = await Screenshots(scope).Where(s => shotIds.Contains(s.AnnotationId)).ToListAsync(ct);
            missing |= rows.Count != shotIds.Count;
            var described = await DescribeScreenshotsAsync(rows, ct);
            plan.Screenshots.AddRange(rows.Zip(described, (r, d) => (r.AnnotationId, d)));
        }

        if (parsed.TryGetValue("history", out var historyIds))
        {
            var groups = await HistoryGroups(scope).Where(h => historyIds.Contains(h.DocId)).ToListAsync(ct);
            missing |= groups.Count != historyIds.Count;
            var described = await DescribeHistoryAsync(groups, ct);
            var keep = await db.DocRevisions.AsNoTracking().Where(r => historyIds.Contains(r.DocId))
                .GroupBy(r => r.DocId).Select(g => new { g.Key, Id = g.OrderByDescending(r => r.OccurredAt).ThenByDescending(r => r.Id).Select(r => r.Id).First() })
                .ToDictionaryAsync(x => x.Key, x => x.Id, ct);
            plan.History.AddRange(groups.Zip(described, (g, d) => (g.DocId, keep[g.DocId], g.Count - 1, d)));
        }

        if (parsed.TryGetValue("trash-doc", out var trashDocIds) | parsed.TryGetValue("trash-comment", out var trashCommentIds))
        {
            var wanted = new HashSet<string>((trashDocIds ?? []).Select(i => $"trash-doc:{i}").Concat((trashCommentIds ?? []).Select(i => $"trash-comment:{i}")));
            var trash = (await TrashAsync(scope, ct, trashDocIds ?? [], trashCommentIds ?? [])).Where(t => wanted.Contains(t.Id)).ToList();
            missing |= trash.Count != wanted.Count;
            foreach (var item in trash)
            {
                if (item.DocId is { } docId)
                {
                    plan.TrashDocs.Add((docId, item.DocKind ?? DocKinds.Doc, item));
                }
                else
                {
                    plan.TrashComments.Add((item.AnnotationId!.Value, item));
                }
            }

            var docIds = plan.TrashDocs.Select(t => t.DocId).ToList();
            var commentIds = plan.TrashComments.Select(t => t.AnnotationId).ToList();
            plan.TrashFiles.AddRange(await db.StoredObjects.AsNoTracking()
                .Where(o => (o.DocId != null && docIds.Contains(o.DocId.Value)) || (o.AnnotationId != null && commentIds.Contains(o.AnnotationId.Value))).ToListAsync(ct));
        }

        return missing ? (null, "Some of what you chose is no longer there. Refresh the list and choose again.") : (plan, null);
    }

    private static List<string> Consequences(Plan plan)
    {
        var lines = new List<string>();
        static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";
        static string Names(IEnumerable<string> names)
        {
            var list = names.Distinct().ToList();
            var shown = string.Join(", ", list.Take(3).Select(n => $"“{n}”"));
            return list.Count > 3 ? $"{shown} and {list.Count - 3} more" : shown;
        }

        var byKind = plan.Files.GroupBy(f => f.Kind).ToDictionary(g => g.Key, g => g.ToList());
        if (byKind.TryGetValue(StoredObjectKinds.CommentVideo, out var videos))
        {
            lines.Add($"{Count(videos.Count, "comment loses its recording", "comments lose their recordings")}. The comments and their replies stay.");
        }

        if (byKind.TryGetValue(StoredObjectKinds.CommentFullPage, out var pages))
        {
            lines.Add($"{Count(pages.Count, "comment loses its full-page screenshot", "comments lose their full-page screenshots")}.");
        }

        if (byKind.TryGetValue(StoredObjectKinds.CommentThumbnail, out var stills) && videos is null)
        {
            lines.Add($"{Count(stills.Count, "recording loses its preview still", "recordings lose their preview stills")} (the recordings still play).");
        }

        if (byKind.TryGetValue(StoredObjectKinds.BoardImage, out var pictures))
        {
            var unused = pictures.Count(p => plan.UnusedPictures.Contains(p.Id));
            if (unused > 0)
            {
                lines.Add($"{Count(unused, "picture that's no longer on its board is", "pictures that are no longer on their boards are")} removed. "
                    + "Nobody sees a difference on the boards now; an earlier version that had one shows it as removed if restored.");
            }

            var onBoards = plan.Files.Where(f => f.Kind == StoredObjectKinds.BoardImage && !plan.UnusedPictures.Contains(f.Id)).Select(f => $"file:{f.Id}").ToHashSet();
            foreach (var board in plan.FileItems.Where(i => onBoards.Contains(i.Id)).GroupBy(i => i.Title))
            {
                lines.Add($"{board.Key} will show {Count(board.Count(), "missing picture", "missing pictures")} where {(board.Count() == 1 ? "it was" : "they were")}.");
            }
        }

        if (byKind.TryGetValue(StoredObjectKinds.DocImage, out var docPictures))
        {
            foreach (var doc in plan.FileItems.Where(i => docPictures.Any(p => $"file:{p.Id}" == i.Id)).GroupBy(i => i.Title))
            {
                lines.Add($"{doc.Key} will show {Count(doc.Count(), "missing picture", "missing pictures")} where {(doc.Count() == 1 ? "it was" : "they were")}.");
            }
        }

        if (byKind.TryGetValue(StoredObjectKinds.DocVideo, out var docVideos))
        {
            foreach (var doc in plan.FileItems.Where(i => docVideos.Any(v => $"file:{v.Id}" == i.Id)).GroupBy(i => i.Title))
            {
                lines.Add($"{doc.Key} will no longer play where {(doc.Count() == 1 ? "it was" : $"they were ({Count(doc.Count(), "video", "videos")})")}.");
            }
        }

        if (byKind.TryGetValue(StoredObjectKinds.Unattached, out var unattached))
        {
            lines.Add($"{Count(unattached.Count, "file nothing uses any more is", "files nothing uses any more are")} removed.");
        }

        if (plan.Screenshots.Count > 0)
        {
            lines.Add($"{Count(plan.Screenshots.Count, "comment loses its screenshot", "comments lose their screenshots")}, so the page around {(plan.Screenshots.Count == 1 ? "it" : "them")} can't be seen any more.");
        }

        if (plan.History.Count > 0)
        {
            var versions = plan.History.Sum(h => h.Versions);
            lines.Add($"{Names(plan.History.Select(h => h.Item.Title))} keep{(plan.History.Count == 1 ? "s" : "")} only {(plan.History.Count == 1 ? "its" : "their")} current version: "
                + $"{Count(versions, "earlier version", "earlier versions")} can no longer be viewed or restored.");
        }

        if (plan.TrashDocs.Count > 0)
        {
            lines.Add($"{Count(plan.TrashDocs.Count, "deleted doc", "deleted docs")} ({Names(plan.TrashDocs.Select(t => t.Item.Title))}) "
                + $"{(plan.TrashDocs.Count == 1 ? "is" : "are")} gone for good, with {(plan.TrashDocs.Count == 1 ? "its" : "their")} history and pictures, and can't be restored.");
        }

        if (plan.TrashComments.Count > 0)
        {
            lines.Add($"{Count(plan.TrashComments.Count, "deleted comment is", "deleted comments are")} gone for good, with {(plan.TrashComments.Count == 1 ? "its" : "their")} replies, screenshots and recordings.");
        }

        lines.Add("This can't be undone.");
        return lines;
    }

    /// <summary>Exactly what the plan deletes: if anything about it changes before the delete, the delete is refused.</summary>
    private static string Fingerprint(StorageScope scope, Plan plan)
    {
        // Whether a picture is still on its board is part of it: put back after the preview, deleting it would now break the board.
        var lines = plan.Files.Select(f => $"file:{f.Id}:{f.Size}{(plan.UnusedPictures.Contains(f.Id) ? ":unused" : "")}")
            .Concat(plan.TrashFiles.Select(f => $"trash-file:{f.Id}:{f.Size}"))
            .Concat(plan.Screenshots.Select(s => $"screenshot:{s.AnnotationId}:{s.Item.Size}"))
            .Concat(plan.History.Select(h => $"history:{h.DocId}:{h.KeepRevisionId}:{h.Versions}:{h.Item.Size}"))
            .Concat(plan.TrashDocs.Select(t => $"trash-doc:{t.DocId}:{t.Item.Size}"))
            .Concat(plan.TrashComments.Select(t => $"trash-comment:{t.AnnotationId}:{t.Item.Size}"))
            .Order(StringComparer.Ordinal);
        var text = $"scope:{scope.OrganizationId}\n" + string.Join('\n', lines);
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public async Task<IResult> PreviewAsync(StorageScope scope, IReadOnlyList<string> ids, CancellationToken ct)
    {
        var (plan, error) = await PlanAsync(scope, ids, ct);
        if (plan is null)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: error);
        }

        var token = Protector.Protect(Fingerprint(scope, plan), TokenLifetime);
        return TypedResults.Ok(new StoragePreviewResponse(plan.Bytes, plan.Items.ToList(), Consequences(plan), token));
    }

    public async Task<IResult> DeleteAsync(StorageScope scope, StorageDeleteRequest request, CancellationToken ct)
    {
        string expected;
        try
        {
            expected = Protector.Unprotect(request.ConfirmToken ?? "");
        }
        catch (CryptographicException)
        {
            return Changed("That preview has expired. Review what will be deleted again.");
        }

        var (plan, error) = await PlanAsync(scope, request.ItemIds ?? [], ct);
        if (plan is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(Fingerprint(scope, plan))))
        {
            return Changed(plan is null ? error! : "What would be deleted has changed since the preview. Review it again.");
        }

        // Files first: if the store refuses, nothing in the database has changed and it can be tried again.
        foreach (var file in plan.Files.Concat(plan.TrashFiles))
        {
            await store.DeleteAsync(file.StorageKey, ct);
        }

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var fileIds = plan.Files.Concat(plan.TrashFiles).Select(f => f.Id).ToList();
            var keys = plan.Files.Select(f => f.StorageKey).ToList();
            if (keys.Count > 0)
            {
                await db.AnnotationMedia.Where(m => keys.Contains(m.StorageKey)).ExecuteDeleteAsync(ct);
                await db.SiteMapPages.Where(p => p.ScreenshotKey != null && keys.Contains(p.ScreenshotKey))
                    .ExecuteUpdateAsync(u => u.SetProperty(p => p.ScreenshotKey, (string?)null), ct);
            }

            if (fileIds.Count > 0)
            {
                await db.StoredObjects.Where(o => fileIds.Contains(o.Id)).ExecuteDeleteAsync(ct);
            }

            var shots = plan.Screenshots.Select(s => s.AnnotationId).ToList();
            if (shots.Count > 0)
            {
                await db.AnnotationScreenshots.Where(s => shots.Contains(s.AnnotationId)).ExecuteDeleteAsync(ct);
            }

            foreach (var (docId, keep, _, _) in plan.History)
            {
                await db.DocRevisions.Where(r => r.DocId == docId && r.Id != keep).ExecuteDeleteAsync(ct);
            }

            var docs = plan.TrashDocs.Select(t => t.DocId).ToList();
            if (docs.Count > 0)
            {
                await db.AccessGrants.Where(g => g.ResourceType == AccessResourceType.Doc && docs.Contains(g.ResourceId)).ExecuteDeleteAsync(ct);
                await db.Docs.Where(d => docs.Contains(d.Id) && d.DeletedAt != null).ExecuteDeleteAsync(ct);
            }

            var comments = plan.TrashComments.Select(t => t.AnnotationId).ToList();
            if (comments.Count > 0)
            {
                await db.Annotations.Where(a => comments.Contains(a.Id) && a.DeletedAt != null).ExecuteDeleteAsync(ct);
            }

            var items = plan.Items.ToList();
            audit.Record(AuditActions.StorageDeleted, scope.OrganizationId, "storage", (string?)null, new
            {
                items = items.Count, bytes = plan.Bytes,
                categories = items.GroupBy(i => i.Category).ToDictionary(g => g.Key, g => g.Count()),
            });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        meter.Invalidate();
        var count = plan.Items.Count();
        Deleted(logger, count, plan.Bytes);
        return TypedResults.Ok(new StorageDeletedResponse(count, plan.Bytes));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} stored items ({Bytes} bytes) to free storage")]
    private static partial void Deleted(ILogger logger, int count, long bytes);

    private static IResult Changed(string title) => TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: title);

    // ---- Queries ----

    /// <summary>
    /// Board pictures that aren't on their board any more: taken off it, or uploaded and never placed. Pictures from the last hour are
    /// left out, since a picture is uploaded just before its card is added. Deleted boards' pictures are in the trash instead.
    /// </summary>
    private async Task<List<StoredObject>> UnusedPicturesAsync(StorageScope scope, IReadOnlyCollection<Guid>? onlyBoards, CancellationToken ct)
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

    private IQueryable<StoredObject> Files(StorageScope scope) =>
        scope.OrganizationId is { } org ? db.StoredObjects.AsNoTracking().Where(o => o.OrganizationId == org) : db.StoredObjects.AsNoTracking();

    /// <summary>Set by member, not by constructor, so queries can go on filtering and sorting on it.</summary>
    private sealed class ShotRow
    {
        public Guid AnnotationId { get; init; }

        public Guid OrganizationId { get; init; }

        public Guid ProjectId { get; init; }

        public long Bytes { get; init; }

        public DateTime CreatedAt { get; init; }
    }

    private IQueryable<ShotRow> Screenshots(StorageScope scope)
    {
        var org = scope.OrganizationId;
        return db.AnnotationScreenshots.AsNoTracking()
            .Join(db.Annotations, s => s.AnnotationId, a => a.Id, (s, a) => new { s, a })
            .Where(x => org == null || x.a.OrganizationId == org)
            .Select(x => new ShotRow { AnnotationId = x.s.AnnotationId, OrganizationId = x.a.OrganizationId, ProjectId = x.a.ProjectId, Bytes = x.s.Bytes.Length, CreatedAt = x.s.CreatedAt });
    }

    private sealed class HistoryRow
    {
        public Guid DocId { get; init; }

        public int Count { get; init; }

        public long Bytes { get; init; }
    }

    /// <summary>Docs with more than one version, and what all their versions take.</summary>
    private IQueryable<HistoryRow> HistoryGroups(StorageScope scope)
    {
        var org = scope.OrganizationId;
        return db.DocRevisions.AsNoTracking().Where(r => org == null || r.OrganizationId == org)
            .GroupBy(r => r.DocId)
            .Select(g => new HistoryRow { DocId = g.Key, Count = g.Count(), Bytes = g.Sum(r => (long)(r.State == null ? 0 : r.State.Length) + r.Content.Length) })
            .Where(h => h.Count > 1);
    }

    /// <summary>Deleted docs and comments, each with everything that goes when it's deleted for good.</summary>
    private async Task<List<StorageItemResponse>> TrashAsync(StorageScope scope, CancellationToken ct, IReadOnlyCollection<Guid>? onlyDocs = null, IReadOnlyCollection<Guid>? onlyComments = null)
    {
        var org = scope.OrganizationId;
        var docsQuery = db.Docs.AsNoTracking().Where(d => d.DeletedAt != null && (org == null || d.OrganizationId == org));
        var commentsQuery = db.Annotations.AsNoTracking().Where(a => a.DeletedAt != null && (org == null || a.OrganizationId == org));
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

    // ---- Describing items for people ----

    private async Task<List<StorageItemResponse>> DescribeFilesAsync(List<StoredObject> files, CancellationToken ct, IReadOnlySet<Guid>? unusedPictures = null)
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

    private async Task<List<StorageItemResponse>> DescribeScreenshotsAsync(List<ShotRow> rows, CancellationToken ct)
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
    private async Task<List<StorageItemResponse>> DescribeHistoryAsync(List<HistoryRow> rows, CancellationToken ct)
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

    private async Task<Dictionary<Guid, string>> OrgNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Organizations.AsNoTracking().Where(o => list.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name, ct);
    }

    private async Task<Dictionary<Guid, string>> PeopleAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Users.AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.PreferredName ?? u.DisplayName, ct);
    }

    private static string Excerpt(string text, string fallback)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length == 0 ? fallback : line.Length > 80 ? line[..79] + "…" : line;
    }

    private static string Page(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host + (uri.AbsolutePath == "/" ? "" : uri.AbsolutePath) : url;
}

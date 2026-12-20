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

/// <summary>Shows what deleting stored things would do, and deletes them.</summary>
internal sealed partial class StorageCleanup(
    PinmeldDbContext db, StorageInventory inventory, IMediaStore store, StorageMeter meter, AuditLog audit, IDataProtectionProvider protection,
    ILogger<StorageCleanup> logger)
{
    public const int MaxSelection = 500;
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(10);

    private ITimeLimitedDataProtector Protector => protection.CreateProtector("Pinmeld.Storage.Delete.v1").ToTimeLimitedDataProtector();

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
            var files = await inventory.Files(scope).Where(o => fileIds.Contains(o.Id)).ToListAsync(ct);
            missing |= files.Count != fileIds.Count;

            // A recording's preview still is only there for the recording: it goes with it.
            var videoComments = files.Where(f => f.Kind == StoredObjectKinds.CommentVideo && f.AnnotationId != null).Select(f => f.AnnotationId!.Value).ToList();
            if (videoComments.Count > 0)
            {
                var stills = await inventory.Files(scope).Where(o => o.Kind == StoredObjectKinds.CommentThumbnail && videoComments.Contains(o.AnnotationId!.Value)).ToListAsync(ct);
                files.AddRange(stills.Where(s => files.All(f => f.Id != s.Id)));
            }

            var boards = files.Where(f => f.Kind == StoredObjectKinds.BoardImage && f.DocId != null).Select(f => f.DocId!.Value).Distinct().ToList();
            if (boards.Count > 0)
            {
                plan.UnusedPictures.UnionWith((await inventory.UnusedPicturesAsync(scope, boards, ct)).Select(o => o.Id));
            }

            plan.Files.AddRange(files);
            plan.FileItems.AddRange(await inventory.DescribeFilesAsync(files, ct, plan.UnusedPictures));
        }

        if (parsed.TryGetValue("screenshot", out var shotIds))
        {
            var rows = await inventory.Screenshots(scope).Where(s => shotIds.Contains(s.AnnotationId)).ToListAsync(ct);
            missing |= rows.Count != shotIds.Count;
            var described = await inventory.DescribeScreenshotsAsync(rows, ct);
            plan.Screenshots.AddRange(rows.Zip(described, (r, d) => (r.AnnotationId, d)));
        }

        if (parsed.TryGetValue("history", out var historyIds))
        {
            var groups = await inventory.HistoryGroups(scope).Where(h => historyIds.Contains(h.DocId)).ToListAsync(ct);
            missing |= groups.Count != historyIds.Count;
            var described = await inventory.DescribeHistoryAsync(groups, ct);
            var keep = await db.DocRevisions.AsNoTracking().Where(r => historyIds.Contains(r.DocId))
                .GroupBy(r => r.DocId).Select(g => new { g.Key, Id = g.OrderByDescending(r => r.OccurredAt).ThenByDescending(r => r.Id).Select(r => r.Id).First() })
                .ToDictionaryAsync(x => x.Key, x => x.Id, ct);
            plan.History.AddRange(groups.Zip(described, (g, d) => (g.DocId, keep[g.DocId], g.Count - 1, d)));
        }

        if (parsed.TryGetValue("trash-doc", out var trashDocIds) | parsed.TryGetValue("trash-comment", out var trashCommentIds))
        {
            var wanted = new HashSet<string>((trashDocIds ?? []).Select(i => $"trash-doc:{i}").Concat((trashCommentIds ?? []).Select(i => $"trash-comment:{i}")));
            var trash = (await inventory.TrashAsync(scope, ct, trashDocIds ?? [], trashCommentIds ?? [])).Where(t => wanted.Contains(t.Id)).ToList();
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
}

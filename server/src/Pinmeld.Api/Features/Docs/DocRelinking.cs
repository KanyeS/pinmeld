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
/// Keeps [[links]] working when docs are renamed or moved.
/// </summary>
internal static class DocRelinking
{
    internal sealed record DocMove(Guid DocId, string OldPathKey, string OldTitleKey, string NewFolder, string NewTitle);

    /// <summary>
    /// After docs were renamed or moved: rewrites the [[links]] in page comments that pointed at them, so they still do.
    /// (Links in docs are rewritten by the client, through live editing.) Call before the links are resolved again.
    /// </summary>
    internal static async Task RewriteCommentsAsync(PinmeldDbContext db, DocIndexer indexer, IReadOnlyList<DocMove> moves, Guid userId, DateTime now, CancellationToken ct)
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
            db.AnnotationRevisions.Add(AnnotationRevision.Of(annotation, Domain.Annotations.AnnotationActions.Updated, userId, now));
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
    internal static async Task<List<Guid>> RewriteHiddenDocsAsync(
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
                return rewritten == current ? [] : [TextEdit.Between(current, rewritten)];
            }, ct);
        }

        return [.. relink.Where(visible.Contains)];
    }
}

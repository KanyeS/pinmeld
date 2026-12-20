using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Docs;

/// <param name="OldContent">Its text before.</param>
/// <param name="Afterwards">What's left to do for the doc's kind, given who made the change (see <see cref="IDocKind.ChangedAsync"/>); null for nothing.</param>
internal sealed record SavedSnapshot(Doc Doc, string OldContent, Guid LastEditor, Func<Guid, CancellationToken, Task>? Afterwards);

/// <summary>Saves what a doc looks like after its live edits: its merged Yjs state, its text, and what's derived from both.</summary>
internal sealed class DocSnapshots(PinmeldDbContext db, DocIndexer indexer, IEnumerable<IDocKind> kinds, TimeProvider clock)
{
    private static readonly TimeSpan EditRevisionEvery = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Saves a snapshot: replaces the stored updates up to <paramref name="upToSeq"/> with <paramref name="state"/>, and saves the
    /// markdown for search, links and history. Null if a newer snapshot is already stored or the updates don't exist (yet).
    /// Call <see cref="DocEditBuffer.FlushAsync"/> first.
    /// </summary>
    /// <param name="editedBy">Someone whose edit the state includes beyond <paramref name="upToSeq"/> (a server-side edit): recorded as the
    /// last editor, and in history.</param>
    public async Task<SavedSnapshot?> SaveAsync(
        Guid docId, byte[] state, string markdown, long upToSeq, Guid savedBy, CancellationToken ct, Guid? editedBy = null)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Only if nothing newer was stored meanwhile, and only up to updates that exist.
        var accepted = await db.Docs.Where(d => d.Id == docId && d.DeletedAt == null && d.SnapshotSeq <= upToSeq && d.LastSeq >= upToSeq)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.State, state).SetProperty(d => d.SnapshotSeq, upToSeq), ct);
        if (accepted == 0)
        {
            return null;
        }

        var editors = await db.DocUpdates.Where(u => u.DocId == docId && u.Seq <= upToSeq).OrderBy(u => u.Seq).Select(u => u.UserId).ToListAsync(ct);
        if (editedBy is { } extra)
        {
            editors.Add(extra);
        }

        await db.DocUpdates.Where(u => u.DocId == docId && u.Seq <= upToSeq).ExecuteDeleteAsync(ct);

        var doc = await db.Docs.SingleAsync(d => d.Id == docId, ct);
        await db.Entry(doc).ReloadAsync(ct); // may be tracked from earlier in the request, from before the update above
        var oldContent = doc.Content;
        var lastEditor = editors.Count > 0 ? editors[^1] : savedBy;
        var textChanged = !string.Equals(doc.Content, markdown, StringComparison.Ordinal);
        // A board's summary stays the same when cards only move, resize or get arrows: any edit it includes counts.
        var boardEdited = DocKinds.HasCards(doc.Kind) && editors.Count > 0;
        if (textChanged || boardEdited)
        {
            doc.Content = markdown;
            doc.UpdatedAt = now;
            doc.UpdatedByUserId = lastEditor;

            await AddEditRevisionsAsync(doc, editors.Count > 0 ? [.. editors.Distinct()] : [savedBy], now, ct);

            await db.SaveChangesAsync(ct);
            if (textChanged)
            {
                await indexer.IndexDocAsync(doc, ct);
            }
        }

        // What its kind keeps about it, such as a kanban's tasks.
        var afterwards = (boardEdited || textChanged) && kinds.FirstOrDefault(k => k.Kind == doc.Kind) is { } kind
            ? await kind.ChangedAsync(doc, state, now, ct)
            : null;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new SavedSnapshot(doc, oldContent, lastEditor, afterwards);
    }

    /// <summary>History: an "edited" entry per person, at most every few minutes each. Call after the doc's content changed.</summary>
    private async Task AddEditRevisionsAsync(Doc doc, IReadOnlyList<Guid> editors, DateTime now, CancellationToken ct)
    {
        foreach (var editor in editors)
        {
            var last = await db.DocRevisions.Where(r => r.DocId == doc.Id && r.ActorUserId == editor && r.Action == DocActions.Edited)
                .MaxAsync(r => (DateTime?)r.OccurredAt, ct);
            if (last is null || now - last.Value >= EditRevisionEvery)
            {
                db.DocRevisions.Add(DocRevision.Of(doc, DocActions.Edited, editor, now));
            }
        }
    }
}

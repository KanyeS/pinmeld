using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using YDotNet.Document.Cells;
using static Pinmeld.Api.Features.Docs.BoardContents;
using static Pinmeld.Api.Features.Docs.BoardLayout;

namespace Pinmeld.Api.Features.Docs;

/// <summary>
/// Reads and changes boards on the server, for the AI tools. A board's cards and arrows are Yjs maps (the shape is the
/// browser's, boards/boardModel.ts); the change is made like <see cref="DocText"/> makes text edits, so people with the board
/// open see it at once, and its summary (the docs on it as links, its notes' text) is written afresh for links and search.
/// </summary>
internal sealed partial class BoardEditor(PinmeldDbContext db, DocText docText, DocIndexer indexer, LinkPreviewer previewer, CurrentUser currentUser)
{
    public const int MaxOperations = 200;
    public const int MaxCards = 500;
    private const string DefaultNoteColor = "#fef3c7";

    /* ------------------------------------------------------------------ reading */

    public async Task<BoardInfo?> ReadAsync(Guid boardId, bool canEdit, CancellationToken ct)
    {
        var board = await db.Docs.AsNoTracking().Where(d => d.Id == boardId && d.DeletedAt == null && d.Kind == DocKinds.Board)
            .Select(d => new { d.Id, d.OrganizationId, d.Folder, d.Title, d.State, d.SnapshotSeq }).SingleOrDefaultAsync(ct);
        if (board is null)
        {
            return null;
        }

        var updates = await db.DocUpdates.AsNoTracking().Where(u => u.DocId == boardId && u.Seq > board.SnapshotSeq).OrderBy(u => u.Seq)
            .Select(u => u.Bytes).ToListAsync(ct);
        using var ydoc = DocText.Load(board.State, updates);
        var (cards, arrows) = Read(ydoc);
        return await DescribeAsync(board.Id, board.OrganizationId, board.Folder, board.Title, canEdit, cards, arrows, ct);
    }

    private async Task<BoardInfo> DescribeAsync(
        Guid id, Guid orgId, string folder, string title, bool canEdit, Dictionary<string, CardState> cards, List<ArrowState> arrows, CancellationToken ct)
    {
        var docs = await DocsAsync(cards.Values.Select(c => c.DocId).OfType<Guid>(), ct);
        var cardOfDoc = cards.Values.Where(c => c.DocId is { } d && docs.ContainsKey(d)).GroupBy(c => c.DocId!.Value).ToDictionary(g => g.Key, g => g.First().Id);
        var docIds = cardOfDoc.Keys.ToList();
        var links = docIds.Count == 0 ? [] : await db.DocLinks.AsNoTracking()
            .Where(l => l.SourceDocId != null && l.TargetDocId != null && docIds.Contains(l.SourceDocId.Value) && docIds.Contains(l.TargetDocId.Value)
                && l.SourceDocId != l.TargetDocId)
            .Select(l => new { Source = l.SourceDocId!.Value, Target = l.TargetDocId!.Value }).Distinct().ToListAsync(ct);

        var described = cards.Values
            .OrderBy(c => c.Type == "column" ? 0 : 1).ThenBy(c => Absolute(c, cards).Y).ThenBy(c => Absolute(c, cards).X)
            .Select(c =>
            {
                (Guid OrganizationId, string Folder, string Title) doc = default;
                var known = c.DocId is { } d && docs.TryGetValue(d, out doc);
                var title = known ? doc.Title : c.DocId is null ? null : "(deleted, or you can't open it)";
                return new BoardCardInfo(
                    c.Id, c.Type, c.X, c.Y, c.W, c.H, c.Parent, c.Color, c.DocId, title, known ? doc.Folder : null, c.Text, c.Url, c.Title ?? c.Alt,
                    c.Description);
            })
            .ToList();
        return new BoardInfo(
            id, orgId, folder, title, canEdit, described, [.. arrows.Select(a => new BoardArrowInfo(a.Id, a.From, a.To, a.Label, a.Animation))],
            [.. links.Select(l => new BoardLinkInfo(cardOfDoc[l.Source], cardOfDoc[l.Target]))]);
    }

    /// <summary>The docs among <paramref name="ids"/> the caller can open.</summary>
    private async Task<Dictionary<Guid, (Guid OrganizationId, string Folder, string Title)>> DocsAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        var visible = await DocAccess.VisibleAsync(db, currentUser.Id!.Value, list, ct);
        return await db.Docs.AsNoTracking().Where(d => visible.Contains(d.Id) && d.DeletedAt == null)
            .ToDictionaryAsync(d => d.Id, d => (d.OrganizationId, d.Folder, d.Title), ct);
    }

    /* ------------------------------------------------------------------ changing */

    /// <summary>Applies <paramref name="operations"/> in order, as one change. Throws <see cref="InvalidOperationException"/> to refuse.</summary>
    public async Task<BoardEditResult?> EditAsync(Guid boardId, IReadOnlyList<BoardOperation> operations, CancellationToken ct)
    {
        if (operations.Count == 0 || operations.Count > MaxOperations)
        {
            throw new InvalidOperationException($"Send between 1 and {MaxOperations} operations.");
        }

        var board = await db.Docs.AsNoTracking().Where(d => d.Id == boardId && d.DeletedAt == null)
            .Select(d => new { d.Id, d.OrganizationId, d.ProjectId, d.Folder, d.Title, d.Kind }).SingleOrDefaultAsync(ct);
        if (board is null)
        {
            return null;
        }

        if (board.Kind != DocKinds.Board)
        {
            throw new InvalidOperationException("That's a doc, not a board. Use edit_doc for docs.");
        }

        // Looked up first (the change itself is made in one go): the docs to add, and what the links' pages say.
        var docsToAdd = await ResolveDocsAsync(board.OrganizationId, board.ProjectId, operations.Where(o => o.Op == "add_doc").Select(o => o.Doc ?? ""), ct);
        var previews = new Dictionary<string, LinkPreviewResponse>(StringComparer.Ordinal);
        foreach (var op in operations.Where(o => o.Op == "add_link" && o.Title is null && Uri.TryCreate(o.Url, UriKind.Absolute, out _)))
        {
            var uri = new Uri(op.Url!);
            if (uri.Scheme is "http" or "https" && !previews.ContainsKey(op.Url!))
            {
                previews[op.Url!] = await previewer.PreviewAsync(uri, ct);
            }
        }

        var created = new Dictionary<string, string>(StringComparer.Ordinal);
        var notes = new List<string>();
        Dictionary<string, CardState>? finalCards = null;
        List<ArrowState>? finalArrows = null;
        var result = await docText.ChangeAsync(boardId, currentUser.Id!.Value, DocKinds.Board, async (ydoc, storedSummary) =>
        {
            var (cards, arrows) = Read(ydoc);
            var removedCards = new HashSet<string>(StringComparer.Ordinal);
            var removedArrows = new HashSet<string>(StringComparer.Ordinal);
            var restack = new HashSet<string>(StringComparer.Ordinal);
            var layout = new AutoLayout(cards);
            var z = cards.Values.Select(c => c.Z).DefaultIfEmpty(0).Max();

            string Resolve(string? idOrRef, string what) =>
                idOrRef is null ? throw new InvalidOperationException($"Say which {what}.")
                : created.TryGetValue(idOrRef, out var id) ? id
                : cards.ContainsKey(idOrRef) || arrows.Any(a => a.Id == idOrRef) ? idOrRef
                : throw new InvalidOperationException($"There's no card or arrow \"{idOrRef}\" on the board.");

            string? ColumnOf(string? idOrRef) =>
                string.IsNullOrEmpty(idOrRef) ? null
                : cards.GetValueOrDefault(Resolve(idOrRef, "column")) is { Type: "column" } column ? column.Id
                : throw new InvalidOperationException($"\"{idOrRef}\" isn't a column.");

            CardState Add(BoardOperation op, string type, Action<CardState> fill)
            {
                if (cards.Count >= MaxCards)
                {
                    throw new InvalidOperationException($"A board can have at most {MaxCards} cards.");
                }

                var size = Sizes[type];
                var card = new CardState { Id = Guid.NewGuid().ToString(), Type = type, IsNew = true, W = op.W ?? size.W, H = op.H ?? size.H, Z = ++z };
                fill(card);
                var column = type == "column" ? null : ColumnOf(op.Column);
                if (column is not null)
                {
                    card.Parent = column;
                    card.Y = double.MaxValue / 4; // after the column's cards; stacked below
                    restack.Add(column);
                }
                else if (op.X is { } x && op.Y is { } y)
                {
                    (card.X, card.Y) = (x, y);
                }
                else
                {
                    (card.X, card.Y) = layout.Next(card);
                }

                cards[card.Id] = card;
                if (op.Ref is { Length: > 0 } name)
                {
                    created[name] = card.Id;
                }

                return card;
            }

            foreach (var op in operations)
            {
                switch (op.Op)
                {
                    case "add_doc":
                    {
                        if (!docsToAdd.TryGetValue(op.Doc ?? "", out var docId))
                        {
                            throw new InvalidOperationException($"There's no doc \"{op.Doc}\" that you can open. Use list_docs or search_docs to find it.");
                        }

                        if (cards.Values.FirstOrDefault(c => c.DocId == docId) is { } existing)
                        {
                            notes.Add($"\"{op.Doc}\" was already on the board ({existing.Id}).");
                            if (op.Ref is { Length: > 0 } name)
                            {
                                created[name] = existing.Id;
                            }

                            break;
                        }

                        Add(op, "doc", c => c.DocId = docId);
                        break;
                    }

                    case "add_note":
                        Add(op, "note", c => (c.Text, c.Color) = (Clip(op.Text, 5000) ?? "", Color(op.Color) ?? DefaultNoteColor));
                        break;

                    case "add_link":
                    {
                        if (!Uri.TryCreate(op.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                        {
                            throw new InvalidOperationException("add_link needs an http or https url.");
                        }

                        var preview = previews.GetValueOrDefault(op.Url!);
                        Add(op, "link", c =>
                        {
                            c.Url = preview?.Url ?? uri.AbsoluteUri;
                            c.Title = Clip(op.Title ?? preview?.Title, 300);
                            c.Description = Clip(op.Description ?? preview?.Description, 600);
                            c.Image = preview?.Image;
                        });
                        break;
                    }

                    case "add_column":
                        Add(op, "column", c => c.Title = Clip(op.Title, 200) ?? "Column");
                        break;

                    case "move":
                    {
                        var card = cards[Resolve(op.Id, "card")];
                        if (op.Column is { Length: > 0 } && card.Type == "shape")
                        {
                            throw new InvalidOperationException("Drawings can't go in columns.");
                        }

                        if (op.Column is not null && card.Type is not "column" and not "shape")
                        {
                            var column = ColumnOf(op.Column);
                            if (column != card.Parent)
                            {
                                var (ax, ay) = Absolute(card, cards);
                                if (card.Parent is { } left)
                                {
                                    restack.Add(left);
                                }

                                card.Set("parent", () => card.Parent = column);
                                if (column is null)
                                {
                                    var size = Sizes[card.Type];
                                    card.Set("x", () => card.X = op.X ?? ax);
                                    card.Set("y", () => card.Y = op.Y ?? ay);
                                    card.Set("w", () => card.W = size.W);
                                }
                                else
                                {
                                    card.Set("y", () => card.Y = op.Y is { } oy ? oy - cards[column].Y : double.MaxValue / 4);
                                    restack.Add(column);
                                }
                            }
                        }
                        else
                        {
                            if (op.X is { } x)
                            {
                                card.Set("x", () => card.X = card.Parent is { } p ? x - cards[p].X : x);
                            }

                            if (op.Y is { } y)
                            {
                                card.Set("y", () => card.Y = card.Parent is { } p ? y - cards[p].Y : y);
                            }

                            if (card.Parent is { } parent && op.Y is not null)
                            {
                                restack.Add(parent);
                            }
                        }

                        if (op.W is { } w)
                        {
                            card.Set("w", () => card.W = Math.Clamp(w, 80, 4000));
                        }

                        if (op.H is { } h)
                        {
                            card.Set("h", () => card.H = Math.Clamp(h, 40, 4000));
                        }

                        break;
                    }

                    case "update":
                    {
                        var id = Resolve(op.Id, "card or arrow");
                        if (cards.TryGetValue(id, out var card))
                        {
                            if (op.Text is not null && card.Type is "note" or "shape" && card.Text is not null)
                            {
                                card.Set("text", () => card.Text = Clip(op.Text, 5000));
                            }

                            if (op.Title is not null && card.Type is "column" or "link")
                            {
                                card.Set("title", () => card.Title = Clip(op.Title, card.Type == "column" ? 200 : 300));
                            }

                            if (op.Color is not null)
                            {
                                card.Set("color", () => card.Color = Color(op.Color));
                            }
                        }
                        else
                        {
                            var index = arrows.FindIndex(a => a.Id == id);
                            if (op.Label is not null)
                            {
                                arrows[index] = arrows[index] with { Label = op.Label.Length == 0 ? null : Clip(op.Label, 200), LabelChanged = true };
                            }

                            if (op.Animation is not null)
                            {
                                arrows[index] = arrows[index] with { Animation = AnimationAskedFor(op.Animation), AnimationChanged = true };
                            }
                        }

                        break;
                    }

                    case "remove":
                    {
                        var id = Resolve(op.Id, "card or arrow");
                        if (cards.Remove(id, out var card))
                        {
                            removedCards.Add(id);
                            foreach (var child in cards.Values.Where(c => c.Parent == id))
                            {
                                child.Set("x", () => child.X += card.X);
                                child.Set("y", () => child.Y += card.Y);
                                child.Set("parent", () => child.Parent = null);
                            }

                            if (card.Parent is { } parent)
                            {
                                restack.Add(parent);
                            }

                            foreach (var arrow in arrows.Where(a => a.From == id || a.To == id).ToList())
                            {
                                arrows.Remove(arrow);
                                removedArrows.Add(arrow.Id);
                            }
                        }
                        else
                        {
                            arrows.RemoveAll(a => a.Id == id);
                            removedArrows.Add(id);
                        }

                        break;
                    }

                    case "connect":
                    {
                        var from = Resolve(op.From, "card the arrow starts at");
                        var to = Resolve(op.To, "card the arrow points to");
                        if (!cards.ContainsKey(from) || !cards.ContainsKey(to) || from == to)
                        {
                            throw new InvalidOperationException("Arrows go between two different cards.");
                        }

                        if (arrows.Any(a => (a.From == from && a.To == to) || (a.From == to && a.To == from)))
                        {
                            notes.Add($"There's already an arrow between {from} and {to}.");
                            break;
                        }

                        var arrow = new ArrowState(
                            Guid.NewGuid().ToString(), from, to, Clip(op.Label, 200), null, op.Animation is null ? null : AnimationAskedFor(op.Animation)) { IsNew = true };
                        arrows.Add(arrow);
                        if (op.Ref is { Length: > 0 } name)
                        {
                            created[name] = arrow.Id;
                        }

                        break;
                    }

                    default:
                        throw new InvalidOperationException($"Unknown operation \"{op.Op}\".");
                }
            }

            foreach (var column in restack.Where(cards.ContainsKey))
            {
                Stack(column, cards);
            }

            Write(ydoc, cards, arrows, removedCards, removedArrows);
            finalCards = cards;
            finalArrows = arrows;
            return (storedSummary, await SummaryAsync(board.OrganizationId, board.ProjectId, cards, arrows, ct));
        }, ct);

        if (result is null)
        {
            return null;
        }

        var info = await DescribeAsync(board.Id, board.OrganizationId, board.Folder, board.Title, true, finalCards ?? [], finalArrows ?? [], ct);
        return new BoardEditResult(created, notes, info);
    }

    /// <summary>The docs named (by id, title or Folder/Title) that the caller can open: ids may be other organisations' shared docs.</summary>
    private async Task<Dictionary<string, Guid>> ResolveDocsAsync(Guid orgId, Guid? space, IEnumerable<string> names, CancellationToken ct)
    {
        var all = names.Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        var byId = all.Where(n => Guid.TryParse(n, out _)).ToDictionary(n => n, Guid.Parse);
        var keys = all.Where(n => !byId.ContainsKey(n)).ToDictionary(n => n, n => n.Trim().TrimStart('[').TrimEnd(']').ToLowerInvariant());
        var resolved = keys.Count == 0 ? [] : await indexer.ResolveAsync(orgId, [.. keys.Values.Distinct()], space, ct);
        var wanted = byId.Values.Concat(resolved.Values.OfType<Guid>()).Distinct().ToList();
        var visible = await DocAccess.VisibleAsync(db, currentUser.Id!.Value, wanted, ct);
        var live = await db.Docs.AsNoTracking().Where(d => visible.Contains(d.Id) && d.DeletedAt == null).Select(d => d.Id).ToListAsync(ct);
        var found = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var (name, id) in byId.Where(x => live.Contains(x.Value)))
        {
            found[name] = id;
        }

        foreach (var (name, key) in keys)
        {
            if (resolved.GetValueOrDefault(key) is { } id && live.Contains(id))
            {
                found[name] = id;
            }
        }

        return found;
    }

    /// <summary>The summary the browser writes too (boards/boardModel.ts summaryMarkdown): linked docs, then notes, columns, links and labels.</summary>
    /// <remarks>Only docs everyone who sees the board may see are named (General's and its own product's): other products' titles stay out.</remarks>
    private async Task<string> SummaryAsync(Guid orgId, Guid? space, Dictionary<string, CardState> cards, List<ArrowState> arrows, CancellationToken ct)
    {
        var ids = cards.Values.Select(c => c.DocId).OfType<Guid>().Distinct().ToList();
        var titles = await db.Docs.AsNoTracking()
            .Where(d => ids.Contains(d.Id) && d.OrganizationId == orgId && d.DeletedAt == null && (d.ProjectId == null || d.ProjectId == space))
            .ToDictionaryAsync(d => d.Id, d => d.Folder.Length > 0 ? $"{d.Folder}/{d.Title}" : d.Title, ct);
        var links = new List<string>();
        var text = new List<string>();
        foreach (var card in cards.Values.OrderBy(c => Absolute(c, cards).Y).ThenBy(c => Absolute(c, cards).X))
        {
            switch (card.Type)
            {
                case "doc" when card.DocId is { } id && titles.TryGetValue(id, out var path):
                    links.Add($"- [[{path}]]");
                    break;
                case "note" when !string.IsNullOrWhiteSpace(card.Text):
                    text.Add(card.Text.Trim());
                    break;
                case "task" when !string.IsNullOrWhiteSpace(card.Title):
                    links.Add($"- [[task:{card.Title}]]");
                    break;
                case "column" when !string.IsNullOrWhiteSpace(card.Title):
                    text.Add($"## {card.Title.Trim()}");
                    break;
                case "link":
                    text.Add($"[{SquareBrackets().Replace(card.Title ?? card.Url ?? "", "")}]({card.Url})");
                    break;
                case "image" when !string.IsNullOrWhiteSpace(card.Alt):
                    text.Add(card.Alt);
                    break;
                case "shape" when !string.IsNullOrWhiteSpace(card.Text):
                    text.Add(card.Text.Trim());
                    break;
            }
        }

        text.AddRange(arrows.Where(a => !string.IsNullOrWhiteSpace(a.Label)).Select(a => a.Label!.Trim()));
        var parts = new List<string>();
        if (links.Count > 0)
        {
            parts.Add(string.Join('\n', links));
        }

        parts.AddRange(text);
        return string.Join("\n\n", parts);
    }

    private static string? Clip(string? value, int max) =>
        value is null ? null : value.Length > max ? value[..max] : value;

    [GeneratedRegex(@"[\[\]]")]
    private static partial Regex SquareBrackets();
}

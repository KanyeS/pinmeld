using YDotNet.Document.Cells;

namespace Pinmeld.Api.Features.Docs;

/// <summary>An arrow between two of the cards, by their places in the list.</summary>
internal sealed record NewBoardArrow(int From, int To, string? Label = null);

/// <summary>A card for a new board: where it goes, and its fields (strings) by name. A note's text goes in <see cref="Text"/>.</summary>
internal sealed record NewBoardCard(string Type, double X, double Y, double W, double H, IReadOnlyDictionary<string, string>? Fields = null, string? Text = null);

/// <summary>
/// Makes a new board's saved state on the server, as the browser would save it (boards/boardModel.ts): its cards in the
/// <c>cards</c> map, stacked in the order given, arrows between them in <c>arrows</c>, and the charts' time range in <c>meta</c>.
/// </summary>
internal static class BoardState
{
    public static byte[] Build(IEnumerable<NewBoardCard> cards, string? range = null, IEnumerable<NewBoardArrow>? arrows = null)
    {
        var ids = new List<string>();
        using var ydoc = DocText.Load(null, []);
        var arrowsMap = ydoc.Map("arrows");
        var cardsMap = ydoc.Map("cards");
        var meta = ydoc.Map("meta");
        byte[] empty;
        using (var read = ydoc.ReadTransaction())
        {
            empty = read.StateVectorV1();
        }

        using (var write = ydoc.WriteTransaction())
        {
            var z = 0d;
            foreach (var card in cards)
            {
                var fields = new Dictionary<string, Input>
                {
                    ["type"] = Input.String(card.Type),
                    ["x"] = Input.Double(card.X), ["y"] = Input.Double(card.Y), ["w"] = Input.Double(card.W), ["h"] = Input.Double(card.H),
                    ["z"] = Input.Double(++z),
                };
                foreach (var (name, value) in card.Fields ?? new Dictionary<string, string>())
                {
                    fields[name] = Input.String(value);
                }

                if (card.Text is not null)
                {
                    fields["text"] = Input.Text(card.Text);
                }

                var id = Guid.NewGuid().ToString();
                ids.Add(id);
                cardsMap.Insert(write, id, Input.Map(fields));
            }

            foreach (var arrow in arrows ?? [])
            {
                if (arrow.From < 0 || arrow.From >= ids.Count || arrow.To < 0 || arrow.To >= ids.Count || arrow.From == arrow.To)
                {
                    continue;
                }

                var fields = new Dictionary<string, Input> { ["from"] = Input.String(ids[arrow.From]), ["to"] = Input.String(ids[arrow.To]) };
                if (arrow.Label is not null)
                {
                    fields["label"] = Input.String(arrow.Label);
                }

                arrowsMap.Insert(write, Guid.NewGuid().ToString(), Input.Map(fields));
            }

            if (range is not null)
            {
                meta.Insert(write, "range", Input.String(range));
            }

            write.Commit();
        }

        using var after = ydoc.ReadTransaction();
        return after.StateDiffV1(empty);
    }
}

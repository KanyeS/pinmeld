using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using YDotNet.Document.Cells;

namespace Pinmeld.Api.Features.Docs;

/// <summary>A board's cards and arrows as they're kept in its Yjs document: reading them all, and writing back what changed.</summary>
internal static partial class BoardContents
{
    internal static readonly Dictionary<string, (double W, double H)> Sizes = new(StringComparer.Ordinal)
    {
        ["doc"] = (280, 180), ["note"] = (220, 120), ["image"] = (260, 200), ["link"] = (280, 120), ["column"] = (300, 400),
        ["task"] = (260, 110), ["chart"] = (420, 260), ["shape"] = (160, 100),
    };

    /// <summary>A card while it's being changed. <see cref="Changed"/> lists the fields to write.</summary>
    internal sealed class CardState
    {
        public required string Id { get; init; }

        public required string Type { get; init; }

        public double X { get; set; }

        public double Y { get; set; }

        public double W { get; set; }

        public double H { get; set; }

        public double Z { get; set; }

        public string? Parent { get; set; }

        public string? Color { get; set; }

        public Guid? DocId { get; set; }

        public string? Text { get; set; }

        public string? Url { get; set; }

        public string? Title { get; set; }

        public string? Description { get; set; }

        public string? Image { get; set; }

        public string? Alt { get; set; }

        public bool IsNew { get; init; }

        public HashSet<string> Changed { get; } = new(StringComparer.Ordinal);

        public void Set(string field, Action apply)
        {
            apply();
            Changed.Add(field);
        }
    }

    internal sealed record ArrowState(string Id, string From, string To, string? Label, string? Color, string? Animation = null)
    {
        public bool IsNew { get; init; }

        public bool LabelChanged { get; init; }

        public bool AnimationChanged { get; init; }
    }

    /// <summary>An arrow's animation as stored: "fast", "slow", or null for none (also for anything unknown).</summary>
    internal static string? StoredAnimation(string? value) => value is "fast" or "slow" ? value : null;

    /// <summary>The animation asked for: "fast" or "slow", or null for "none" (or ""). Anything else is refused.</summary>
    internal static string? AnimationAskedFor(string value) => value.Trim().ToLowerInvariant() switch
    {
        "fast" or "true" => "fast",
        "slow" => "slow",
        "none" or "" or "false" => null,
        _ => throw new InvalidOperationException($"An arrow's animation is \"fast\", \"slow\" or \"none\", not \"{value}\"."),
    };

    internal static (Dictionary<string, CardState> Cards, List<ArrowState> Arrows) Read(YDotNet.Document.Doc ydoc)
    {
        var cards = new Dictionary<string, CardState>(StringComparer.Ordinal);
        var arrows = new List<ArrowState>();
        var cardsMap = ydoc.Map("cards");
        var arrowsMap = ydoc.Map("arrows");
        using var read = ydoc.ReadTransaction();
        foreach (var (id, value) in cardsMap.Iterate(read))
        {
            if (value.Tag != OutputTag.Map)
            {
                continue;
            }

            var map = value.Map;
            var type = Str(map.Get(read, "type"));
            if (type is null || !Sizes.TryGetValue(type, out var size))
            {
                continue;
            }

            var text = map.Get(read, "text");
            cards[id] = new CardState
            {
                Id = id, Type = type,
                X = Num(map.Get(read, "x")) ?? 0, Y = Num(map.Get(read, "y")) ?? 0,
                W = Num(map.Get(read, "w")) ?? size.W, H = Num(map.Get(read, "h")) ?? size.H, Z = Num(map.Get(read, "z")) ?? 0,
                Parent = Str(map.Get(read, "parent")), Color = Str(map.Get(read, "color")),
                DocId = Guid.TryParse(Str(map.Get(read, "docId")), out var docId) ? docId : null,
                Text = text?.Tag == OutputTag.Text ? text.Text.String(read) : null,
                Url = Str(map.Get(read, "url")),
                // A task card's title is its task's key (WEB-12): the task itself lives on its kanban. A drawing's is its
                // kind (rectangle, arrow, text…): what it shows is its text.
                Title = type switch
                {
                    "task" => Str(map.Get(read, "key")),
                    "shape" => Str(map.Get(read, "kind")),
                    _ => Str(map.Get(read, "title")),
                },
                Description = Str(map.Get(read, "description")),
                Image = Str(map.Get(read, "image")), Alt = Str(map.Get(read, "alt")),
            };
        }

        foreach (var (id, value) in arrowsMap.Iterate(read))
        {
            if (value.Tag == OutputTag.Map && Str(value.Map.Get(read, "from")) is { } from && Str(value.Map.Get(read, "to")) is { } to)
            {
                arrows.Add(new ArrowState(
                    id, from, to, Str(value.Map.Get(read, "label")), Str(value.Map.Get(read, "color")), StoredAnimation(Str(value.Map.Get(read, "animation")))));
            }
        }

        // Cards in a column that's gone count as on the board.
        foreach (var card in cards.Values.Where(c => c.Parent is { } p && !cards.ContainsKey(p)))
        {
            card.Parent = null;
        }

        return (cards, arrows);
    }

    internal static double? Num(Output? o) => o?.Tag switch
    {
        OutputTag.Double => o.Double,
        OutputTag.Long => o.Long,
        _ => null,
    };

    internal static string? Str(Output? o) => o?.Tag == OutputTag.String ? o.String : null;

    internal static (double X, double Y) Absolute(CardState card, Dictionary<string, CardState> cards) =>
        card.Parent is { } p && cards.TryGetValue(p, out var column) ? (card.X + column.X, card.Y + column.Y) : (card.X, card.Y);

    internal static void Write(
        YDotNet.Document.Doc ydoc, Dictionary<string, CardState> cards, List<ArrowState> arrows, HashSet<string> removedCards, HashSet<string> removedArrows)
    {
        var cardsMap = ydoc.Map("cards");
        var arrowsMap = ydoc.Map("arrows");
        using var write = ydoc.WriteTransaction();
        foreach (var id in removedCards)
        {
            cardsMap.Remove(write, id);
        }

        foreach (var id in removedArrows)
        {
            arrowsMap.Remove(write, id);
        }

        foreach (var card in cards.Values)
        {
            if (card.IsNew)
            {
                cardsMap.Insert(write, card.Id, Input.Map(NewCard(card)));
                continue;
            }

            if (card.Changed.Count == 0 || cardsMap.Get(write, card.Id) is not { Tag: OutputTag.Map } existing)
            {
                continue;
            }

            var map = existing.Map;
            foreach (var field in card.Changed)
            {
                if (field == "text")
                {
                    if (map.Get(write, "text") is { Tag: OutputTag.Text } text)
                    {
                        var length = (uint)text.Text.String(write).Length;
                        if (length > 0)
                        {
                            text.Text.RemoveRange(write, 0, length);
                        }

                        text.Text.Insert(write, 0, card.Text ?? "");
                    }

                    continue;
                }

                if (Field(card, field) is { } value)
                {
                    map.Insert(write, field, value);
                }
                else
                {
                    map.Remove(write, field);
                }
            }
        }

        foreach (var arrow in arrows)
        {
            if (arrow.IsNew)
            {
                var fields = new Dictionary<string, Input> { ["from"] = Input.String(arrow.From), ["to"] = Input.String(arrow.To) };
                if (arrow.Label is { } label)
                {
                    fields["label"] = Input.String(label);
                }

                if (arrow.Animation is { } animation)
                {
                    fields["animation"] = Input.String(animation);
                }

                arrowsMap.Insert(write, arrow.Id, Input.Map(fields));
            }
            else if ((arrow.LabelChanged || arrow.AnimationChanged) && arrowsMap.Get(write, arrow.Id) is { Tag: OutputTag.Map } existing)
            {
                if (arrow.LabelChanged)
                {
                    Set(existing.Map, "label", arrow.Label);
                }

                if (arrow.AnimationChanged)
                {
                    Set(existing.Map, "animation", arrow.Animation);
                }
            }
        }

        write.Commit();

        void Set(YDotNet.Document.Types.Maps.Map map, string field, string? value)
        {
            if (value is not null)
            {
                map.Insert(write, field, Input.String(value));
            }
            else
            {
                map.Remove(write, field);
            }
        }
    }

    /// <summary>A field's value for Yjs. Numbers are always doubles: the browser reads them as plain numbers.</summary>
    internal static Input? Field(CardState card, string field) => field switch
    {
        "x" => Input.Double(Math.Round(card.X)),
        "y" => Input.Double(Math.Round(card.Y)),
        "w" => Input.Double(Math.Round(card.W)),
        "h" => Input.Double(Math.Round(card.H)),
        "z" => Input.Double(card.Z),
        "parent" => card.Parent is { } p ? Input.String(p) : null,
        "color" => card.Color is { } c ? Input.String(c) : null,
        "title" => card.Title is { } t ? Input.String(t) : null,
        _ => null,
    };

    internal static Dictionary<string, Input> NewCard(CardState card)
    {
        var fields = new Dictionary<string, Input>
        {
            ["type"] = Input.String(card.Type),
            ["x"] = Input.Double(Math.Round(card.X)), ["y"] = Input.Double(Math.Round(card.Y)),
            ["w"] = Input.Double(Math.Round(card.W)), ["h"] = Input.Double(Math.Round(card.H)), ["z"] = Input.Double(card.Z),
        };
        void Optional(string key, string? value)
        {
            if (value is not null)
            {
                fields[key] = Input.String(value);
            }
        }

        Optional("parent", card.Parent);
        Optional("color", card.Color);
        Optional("docId", card.DocId?.ToString());
        Optional("url", card.Url);
        Optional("title", card.Title);
        Optional("description", card.Description);
        Optional("image", card.Image);
        if (card.Type == "note")
        {
            fields["text"] = Input.Text(card.Text ?? "");
        }

        return fields;
    }

    internal static string? Color(string? color) =>
        color is not null && HexColor().IsMatch(color) ? color.ToLowerInvariant() : null;

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    internal static partial Regex HexColor();
}

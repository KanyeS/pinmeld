using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using YDotNet.Document.Cells;
using static Pinmeld.Api.Features.Docs.BoardContents;

namespace Pinmeld.Api.Features.Docs;

/// <summary>Where a board's cards go when no one said: stacked in their column, or laid out tidily beside what's there.</summary>
internal static class BoardLayout
{
    internal const double ColumnGap = 12;
    internal const double ColumnHeader = 44;
    internal const double LayoutGap = 40;

    /// <summary>Stacks a column's cards top to bottom in their order, as wide as the column, and makes it tall enough.</summary>
    internal static void Stack(string columnId, Dictionary<string, CardState> cards)
    {
        var column = cards[columnId];
        var y = ColumnHeader;
        foreach (var child in cards.Values.Where(c => c.Parent == columnId).OrderBy(c => c.Y).ThenBy(c => c.X).ToList())
        {
            var top = y;
            if (child.X != ColumnGap)
            {
                child.Set("x", () => child.X = ColumnGap);
            }

            if (child.Y != top)
            {
                child.Set("y", () => child.Y = top);
            }

            if (child.W != column.W - (2 * ColumnGap))
            {
                child.Set("w", () => child.W = column.W - (2 * ColumnGap));
            }

            y += child.H + ColumnGap;
        }

        var height = Math.Max(Sizes["column"].H, y + ColumnGap);
        if (column.H != height)
        {
            column.Set("h", () => column.H = height);
        }
    }

    /// <summary>Places new cards with no position given: columns side by side to the right of what's there, then other cards in rows below them.</summary>
    internal sealed class AutoLayout
    {
        private const int PerRow = 4;
        private readonly double _left;
        private readonly double _top;
        private double _columnX;
        private int _placed;
        private double _rowTop;
        private double _rowHeight;
        private bool _anyColumns;

        public AutoLayout(Dictionary<string, CardState> cards)
        {
            var top = cards.Values.Where(c => c.Parent is null).ToList();
            _left = top.Count == 0 ? 0 : top.Max(c => c.X + c.W) + (LayoutGap * 2);
            _top = top.Count == 0 ? 0 : top.Min(c => c.Y);
            _columnX = _left;
            _rowTop = _top;
        }

        public (double X, double Y) Next(CardState card)
        {
            if (card.Type == "column")
            {
                var at = (_columnX, _top);
                _columnX += card.W + LayoutGap;
                if (!_anyColumns)
                {
                    _anyColumns = true;
                    _rowTop = _top + Sizes["column"].H + (LayoutGap * 2);
                }

                return at;
            }

            if (_placed > 0 && _placed % PerRow == 0)
            {
                _rowTop += _rowHeight + LayoutGap;
                _rowHeight = 0;
            }

            var x = _left + (_placed % PerRow * (Sizes["doc"].W + LayoutGap));
            _placed++;
            _rowHeight = Math.Max(_rowHeight, card.H);
            return (x, _rowTop);
        }
    }
}

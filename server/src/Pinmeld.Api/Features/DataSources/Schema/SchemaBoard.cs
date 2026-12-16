using Pinmeld.Api.Features.Docs;

namespace Pinmeld.Api.Features.DataSources.Schema;

/// <summary>
/// A schema map as a board: a <c>table</c> card per table and an arrow per relation, from the table that refers to the one
/// it refers to. A few tables go in columns by how many relations away from the busiest table they are, with tables on
/// their own in a grid below; more than <see cref="GraphFrom"/> are laid out like the docs graph (see <see cref="ForceLayout"/>),
/// in clusters, as one column of hundreds of tables can't be read.
/// </summary>
internal static class SchemaBoard
{
    /// <summary>The most table cards a board of a schema gets: as many as a schema map keeps. Big ones are slow, and the apps say so first.</summary>
    public const int MostTables = Adapters.Sql.SqlAdapter.MaxTables;
    private const double Width = 260;
    private const double ColumnGap = 120;
    private const double RowGap = 40;
    private const int ShownColumns = 14;

    /// <summary>Boards of more tables than this are laid out like the graph rather than in columns.</summary>
    public const int GraphFrom = 40;

    /// <summary>The tables to show: all of them, or <paramref name="focus"/> and those up to <paramref name="hops"/> relations away.</summary>
    public static List<SchemaTable> Pick(SchemaModel model, string? focus, int hops)
    {
        if (focus is null)
        {
            return [.. model.Tables];
        }

        var near = Neighbours(model);
        var seen = new HashSet<string>(StringComparer.Ordinal) { focus };
        var edge = new List<string> { focus };
        for (var i = 0; i < hops && edge.Count > 0; i++)
        {
            edge = [.. edge.SelectMany(k => near.GetValueOrDefault(k) ?? []).Where(seen.Add)];
        }

        return [.. model.Tables.Where(t => seen.Contains(t.Key))];
    }

    public static (List<NewBoardCard> Cards, List<NewBoardArrow> Arrows) Build(SchemaModel model, IReadOnlyList<SchemaTable> tables, Guid sourceId)
    {
        var keys = tables.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var relations = model.Relations.Where(r => keys.Contains(r.FromKey) && keys.Contains(r.ToKey) && r.FromKey != r.ToKey).ToList();
        var near = Neighbours(new SchemaModel(tables, relations));
        var byKey = tables.ToDictionary(t => t.Key, StringComparer.Ordinal);
        var place = tables.Count > GraphFrom ? GraphPlaces(tables, relations) : ColumnPlaces(tables, near, byKey);
        var cards = tables.Select(t => new NewBoardCard("table", place[t.Key].X, place[t.Key].Y, Width, Height(t),
            new Dictionary<string, string> { ["dataSourceId"] = sourceId.ToString(), ["table"] = t.Key })).ToList();
        var index = tables.Select((t, i) => (t.Key, i)).ToDictionary(p => p.Key, p => p.i, StringComparer.Ordinal);
        var arrows = relations.Select(r => new NewBoardArrow(index[r.FromKey], index[r.ToKey], string.Join(", ", r.FromColumns))).ToList();
        return (cards, arrows);
    }

    /// <summary>Clusters of related tables, laid out by forces like the docs graph.</summary>
    private static Dictionary<string, (double X, double Y)> GraphPlaces(IReadOnlyList<SchemaTable> tables, List<SchemaRelation> relations)
    {
        var index = tables.Select((t, i) => (t.Key, i)).ToDictionary(p => p.Key, p => p.i, StringComparer.Ordinal);
        var places = ForceLayout.Place([.. tables.Select(t => (Width, Height(t)))], relations.Select(r => (index[r.FromKey], index[r.ToKey])));
        return tables.Select((t, i) => (t.Key, places[i])).ToDictionary(p => p.Key, p => p.Item2, StringComparer.Ordinal);
    }

    /// <summary>Columns by relations from each group's busiest table; tables on their own in a grid below.</summary>
    private static Dictionary<string, (double X, double Y)> ColumnPlaces(
        IReadOnlyList<SchemaTable> tables, Dictionary<string, List<string>> near, Dictionary<string, SchemaTable> byKey)
    {
        var place = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
        var top = 40d;

        // Each group of related tables, busiest first: in columns by distance from its busiest table.
        var placed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var start in tables.Where(t => near.ContainsKey(t.Key)).OrderByDescending(t => near[t.Key].Count).ThenBy(t => t.Key, StringComparer.Ordinal))
        {
            if (!placed.Add(start.Key))
            {
                continue;
            }

            var layers = new List<List<string>> { new() { start.Key } };
            while (true)
            {
                var next = layers[^1].SelectMany(k => near[k]).Distinct(StringComparer.Ordinal).Where(placed.Add).Order(StringComparer.Ordinal).ToList();
                if (next.Count == 0)
                {
                    break;
                }

                layers.Add(next);
            }

            var bottom = top;
            for (var i = 0; i < layers.Count; i++)
            {
                var y = top;
                foreach (var key in layers[i])
                {
                    place[key] = (40 + (i * (Width + ColumnGap)), y);
                    y += Height(byKey[key]) + RowGap;
                }

                bottom = Math.Max(bottom, y);
            }

            top = bottom + 80;
        }

        // Tables with no relations: a grid of four across.
        var alone = tables.Where(t => !near.ContainsKey(t.Key)).OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        for (var row = 0; row * 4 < alone.Count; row++)
        {
            var inRow = alone.Skip(row * 4).Take(4).ToList();
            for (var i = 0; i < inRow.Count; i++)
            {
                place[inRow[i].Key] = (40 + (i * (Width + ColumnGap)), top);
            }

            top += inRow.Max(Height) + RowGap;
        }

        return place;
    }

    /// <summary>How tall a table card is: a line per column, up to a point.</summary>
    public static double Height(SchemaTable table) =>
        52 + (24 * Math.Min(table.Columns.Count, ShownColumns)) + (table.Columns.Count > ShownColumns ? 22 : 0);

    private static Dictionary<string, List<string>> Neighbours(SchemaModel model)
    {
        var near = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var r in model.Relations.Where(r => r.FromKey != r.ToKey))
        {
            Add(r.FromKey, r.ToKey);
            Add(r.ToKey, r.FromKey);
        }

        return near;

        void Add(string a, string b)
        {
            if (!near.TryGetValue(a, out var list))
            {
                near[a] = list = [];
            }

            if (!list.Contains(b, StringComparer.Ordinal))
            {
                list.Add(b);
            }
        }
    }
}

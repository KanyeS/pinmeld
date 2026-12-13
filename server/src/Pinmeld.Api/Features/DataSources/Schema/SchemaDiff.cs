namespace Pinmeld.Api.Features.DataSources.Schema;

/// <summary>What changed between two reads of a schema, in sentences for its changes list.</summary>
internal static class SchemaDiff
{
    private const int MostLines = 40;

    public static IReadOnlyList<string> Compare(SchemaModel before, SchemaModel after)
    {
        var lines = new List<string>();
        var was = before.Tables.ToDictionary(t => t.Key, StringComparer.Ordinal);
        var now = after.Tables.ToDictionary(t => t.Key, StringComparer.Ordinal);
        lines.AddRange(now.Keys.Where(k => !was.ContainsKey(k)).Order(StringComparer.Ordinal).Select(k => $"{Kind(now[k])} {k} was added"));
        lines.AddRange(was.Keys.Where(k => !now.ContainsKey(k)).Order(StringComparer.Ordinal).Select(k => $"{Kind(was[k])} {k} was removed"));
        foreach (var (key, table) in now.Where(t => was.ContainsKey(t.Key)).OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var old = was[key].Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
            var current = table.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
            lines.AddRange(table.Columns.Where(c => !old.ContainsKey(c.Name)).Select(c => $"{key}.{c.Name} ({c.Type}) was added"));
            lines.AddRange(was[key].Columns.Where(c => !current.ContainsKey(c.Name)).Select(c => $"{key}.{c.Name} was removed"));
            foreach (var column in table.Columns.Where(c => old.ContainsKey(c.Name)))
            {
                var prior = old[column.Name];
                if (!string.Equals(prior.Type, column.Type, StringComparison.OrdinalIgnoreCase))
                {
                    lines.Add($"{key}.{column.Name} became {column.Type} (was {prior.Type})");
                }

                if (prior.Nullable != column.Nullable)
                {
                    lines.Add($"{key}.{column.Name} {(column.Nullable ? "can now be empty" : "can no longer be empty")}");
                }
            }
        }

        var oldRelations = before.Relations.Where(r => r.Kind == SchemaRelation.Declared).Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var newRelations = after.Relations.Where(r => r.Kind == SchemaRelation.Declared).ToList();
        lines.AddRange(newRelations.Where(r => !oldRelations.Contains(r.Id)).Select(r => $"Relation {Describe(r)} was added"));
        var current2 = newRelations.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        lines.AddRange(before.Relations.Where(r => r.Kind == SchemaRelation.Declared && !current2.Contains(r.Id)).Select(r => $"Relation {Describe(r)} was removed"));

        return lines.Count <= MostLines ? lines : [.. lines.Take(MostLines - 1), $"and {lines.Count - MostLines + 1} more changes"];
    }

    public static string Describe(SchemaRelation r) => $"{r.FromKey}.{string.Join(",", r.FromColumns)} → {r.ToKey}.{string.Join(",", r.ToColumns)}";

    private static string Kind(SchemaTable table) => table.Kind == "view" ? "View" : "Table";
}

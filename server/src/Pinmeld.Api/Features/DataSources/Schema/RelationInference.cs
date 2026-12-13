using Pinmeld.Api.Features.DataSources.Adapters.Sql;

namespace Pinmeld.Api.Features.DataSources.Schema;

/// <summary>
/// Suggests relations a database doesn't declare, from names and types: <c>orders.customer_id</c> (or <c>CustomerId</c>)
/// refers to <c>customers</c> when that table's primary key is one column of the same kind of type. Suggestions are
/// <see cref="SchemaRelation.Inferred"/>: shown as such, never used to build queries until an Admin confirms them.
/// </summary>
internal static class RelationInference
{
    public static IReadOnlyList<SchemaRelation> Infer(SchemaModel model)
    {
        var declared = model.Relations.SelectMany(r => r.FromColumns.Select(c => (r.FromKey, Column: c))).ToHashSet();
        var byName = model.Tables.ToLookup(t => t.Name.ToLowerInvariant(), StringComparer.Ordinal);
        var found = new List<SchemaRelation>();
        foreach (var table in model.Tables)
        {
            foreach (var column in table.Columns)
            {
                if (declared.Contains((table.Key, column.Name)) || Stem(column.Name) is not { } stem)
                {
                    continue;
                }

                var target = Names(stem).SelectMany(n => byName[n])
                    .Where(t => t.Key != table.Key || !column.PrimaryKey)
                    .OrderBy(t => t.Schema == table.Schema ? 0 : 1)
                    .FirstOrDefault(t => KeyOf(t) is { } key && SqlAdapter.TypeClass(key.Type) == SqlAdapter.TypeClass(column.Type));
                if (target is not null && target.Key != table.Key)
                {
                    found.Add(new SchemaRelation(table.Schema, table.Name, [column.Name], target.Schema, target.Name, [KeyOf(target)!.Name], SchemaRelation.Inferred));
                }
            }
        }

        return found;
    }

    /// <summary>customer_id, customerId, CustomerID → customer; anything else, null.</summary>
    internal static string? Stem(string column)
    {
        if (column.Length > 3 && column.EndsWith("_id", StringComparison.OrdinalIgnoreCase))
        {
            return column[..^3].ToLowerInvariant();
        }

        // CamelCase: the "I" starts a word, so "paid" or "valid" isn't one.
        if (column.Length > 2 && (column.EndsWith("Id", StringComparison.Ordinal) || column.EndsWith("ID", StringComparison.Ordinal)) && char.IsLower(column[^3]))
        {
            return column[..^2].ToLowerInvariant();
        }

        return null;
    }

    /// <summary>The table names a stem could be: customer, customers, address(es), categor(y→ies), and the same with underscores dropped.</summary>
    private static IEnumerable<string> Names(string stem)
    {
        foreach (var s in stem.Contains('_', StringComparison.Ordinal) ? new[] { stem, stem.Replace("_", "", StringComparison.Ordinal) } : [stem])
        {
            yield return s;
            yield return s + "s";
            yield return s + "es";
            if (s.EndsWith('y'))
            {
                yield return s[..^1] + "ies";
            }
        }
    }

    private static SchemaColumn? KeyOf(SchemaTable table) =>
        table.Columns.Where(c => c.PrimaryKey).Take(2).ToList() is [var only] ? only : null;
}

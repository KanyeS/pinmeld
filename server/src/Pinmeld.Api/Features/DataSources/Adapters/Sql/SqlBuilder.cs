using System.Text.Json;
using Pinmeld.Api.Features.DataSources.Schema;

namespace Pinmeld.Api.Features.DataSources.Adapters.Sql;

/// <summary>
/// A chart of a table built from fields, which Pinmeld writes as SQL:
/// <code>{"table":"public.orders","measures":[{"fn":"count"},{"fn":"sum","column":"total"}],"date":"created_at","over":"time",
///  "breakdown":{"table":"public.customers","column":"country"},"filter":{"column":"status","match":"exact","value":"paid"},"limit":5}</code>
/// Measures, the date and the filter are the table's own columns. The breakdown may be a column of a table it refers to,
/// through up to three relations followed from the referring side (orders → customers → regions), so each row of the
/// table is counted once.
/// </summary>
internal sealed record SqlBuilderSpec(
    string Table, IReadOnlyList<(string Fn, string? Column)> Measures, string? Date, bool OverTime, (string Table, string Column)? Breakdown,
    (string Column, string Match, string Value)? Filter, int Limit)
{
    public static readonly IReadOnlySet<string> Functions = new HashSet<string> { "count", "count_distinct", "sum", "avg", "min", "max" };

    public const int MaxMeasures = 5;
    public const int MaxHops = 3;

    /// <summary>Null when the query isn't a builder query's shape.</summary>
    public static SqlBuilderSpec? From(JsonElement q)
    {
        if (q.ValueKind != JsonValueKind.Object || BuilderSpec.Text(q, "table") is not { Length: > 0 and <= 300 } table)
        {
            return null;
        }

        var measures = q.TryGetProperty("measures", out var m) && m.ValueKind == JsonValueKind.Array
            ? m.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object)
                .Select(x => (Fn: BuilderSpec.Text(x, "fn") ?? "", Column: BuilderSpec.Text(x, "column"))).ToList()
            : [];
        var overTime = (BuilderSpec.Text(q, "over") ?? "time") == "time";
        (string, string)? breakdown = q.TryGetProperty("breakdown", out var b) && BuilderSpec.Text(b, "column") is { Length: > 0 } bc
            ? (BuilderSpec.Text(b, "table") is { Length: > 0 } bt ? bt : table, bc)
            : null;
        (string, string, string)? filter = q.TryGetProperty("filter", out var f) && BuilderSpec.Text(f, "column") is { Length: > 0 } fc && BuilderSpec.Text(f, "value") is { } fv
            ? (fc, BuilderSpec.Text(f, "match") ?? "exact", fv)
            : null;
        var limit = q.TryGetProperty("limit", out var l) && l.TryGetInt32(out var n) ? n : overTime ? 5 : 10;
        return new SqlBuilderSpec(table, measures, BuilderSpec.Text(q, "date") is { Length: > 0 } d ? d : null, overTime, breakdown, filter,
            Math.Clamp(limit, 1, overTime ? BuilderSpec.MaxSeries : BuilderSpec.MaxRows));
    }

    /// <summary>What's wrong with its shape, before the schema is looked at.</summary>
    public string? Problem()
    {
        if (Measures.Count is 0 or > MaxMeasures)
        {
            return $"Choose between 1 and {MaxMeasures} things to measure.";
        }

        if (Measures.Any(m => !Functions.Contains(m.Fn) || m.Fn != "count" && string.IsNullOrEmpty(m.Column)))
        {
            return "Each measure is a count of rows, or a count of distinct values, sum, average, minimum or maximum of a column.";
        }

        if (OverTime && Date is null)
        {
            return "Choose the date column the chart runs along.";
        }

        if (OverTime && Breakdown is not null && Measures.Count > 1)
        {
            return "Broken down over time, a chart shows one measure.";
        }

        return Filter is { } f && (f.Match is not ("exact" or "contains") || f.Value.Length > 500) ? "Filter by a value of up to 500 characters." : null;
    }

    public static string Label((string Fn, string? Column) m) => m.Fn switch
    {
        "count" => "rows",
        "count_distinct" => $"distinct {m.Column}",
        "sum" => $"sum of {m.Column}",
        "avg" => $"average {m.Column}",
        _ => $"{m.Fn} {m.Column}",
    };
}

/// <summary>Writes a builder chart's SQL, every name checked against the schema and quoted, every value a parameter.</summary>
internal static class SqlBuilder
{
    /// <summary>The SELECT and its parameters (besides @from and @to); throws <see cref="DataSourceException"/> for names the schema hasn't got.</summary>
    public static (string Sql, Dictionary<string, object> Parameters) Build(SqlBuilderSpec spec, SchemaModel schema, SqlDialect dialect, bool hourly)
    {
        var table = Find(schema, spec.Table) ?? throw new DataSourceException($"There's no table {spec.Table} to chart.");
        string Column(SchemaTable t, string alias, string name) =>
            t.Columns.Any(c => c.Name == name) ? $"{alias}.{dialect.Quote(name)}" : throw new DataSourceException($"{t.Key} has no column {name}.");

        var from = $"{dialect.Table(table.Schema, table.Name)} t0";
        string? key = null;
        if (spec.Breakdown is { } b)
        {
            var target = Find(schema, b.Table) ?? throw new DataSourceException($"There's no table {b.Table}.");
            var path = Path(schema, table, target) ?? throw new DataSourceException(
                $"{target.Key} isn't one {table.Key} refers to (within {SqlBuilderSpec.MaxHops} relations), so it can't break {table.Key} down.");
            var previous = (Table: table, Alias: "t0");
            for (var i = 0; i < path.Count; i++)
            {
                var hop = path[i];
                var next = Find(schema, hop.ToKey)!;
                var alias = $"t{i + 1}";
                var on = string.Join(" AND ", hop.FromColumns.Zip(hop.ToColumns).Select(p =>
                    $"{previous.Alias}.{dialect.Quote(p.First)} = {alias}.{dialect.Quote(p.Second)}"));
                from += $"\nLEFT JOIN {dialect.Table(next.Schema, next.Name)} {alias} ON {on}";
                previous = (next, alias);
            }

            key = Column(previous.Table, previous.Alias, b.Column);
        }

        var measures = spec.Measures.Select((m, i) => m.Fn switch
        {
            "count" => "COUNT(*)",
            "count_distinct" => $"COUNT(DISTINCT {Column(table, "t0", m.Column!)})",
            "avg" => dialect.Average(Column(table, "t0", m.Column!)),
            _ => $"{m.Fn.ToUpperInvariant()}({Column(table, "t0", m.Column!)})",
        } + $" AS m{i}").ToList();

        var where = new List<string>();
        var parameters = new Dictionary<string, object>();
        string? bucket = null;
        if (spec.Date is { } date)
        {
            var column = Column(table, "t0", date);
            where.Add($"{column} >= @from AND {column} < @to");
            bucket = spec.OverTime ? dialect.Bucket(column, hourly) : null;
        }

        if (spec.Filter is { } f)
        {
            var column = Column(table, "t0", f.Column);
            parameters["filter"] = f.Value;
            where.Add(f.Match == "contains" ? dialect.Contains(column, "@filter") : $"{column} = @filter");
        }

        var select = new List<string>();
        var groupBy = new List<string>();
        if (bucket is not null)
        {
            select.Add($"{bucket} AS t");
            groupBy.Add(bucket);
        }

        if (key is not null)
        {
            select.Add($"{key} AS k");
            groupBy.Add(key);
        }

        select.AddRange(measures);
        var sql = $"SELECT {string.Join(", ", select)}\nFROM {from}";
        if (where.Count > 0)
        {
            sql += $"\nWHERE {string.Join(" AND ", where)}";
        }

        if (groupBy.Count > 0)
        {
            sql += $"\nGROUP BY {string.Join(", ", groupBy)}";
        }

        if (spec.OverTime)
        {
            return (dialect.Limit($"{sql}\nORDER BY t", MetricQueryService.MaxRows + 1), parameters);
        }

        return key is null ? (sql, parameters) : (dialect.Limit($"{sql}\nORDER BY m0 DESC", spec.Limit + 1), parameters);
    }

    /// <summary>The chart's table from the rows the SQL answered: time, key, then the measures, as the SQL asked for them.</summary>
    public static QueryResult Shape(SqlBuilderSpec spec, IReadOnlyList<object?[]> rows)
    {
        var names = spec.Measures.Select(SqlBuilderSpec.Label).ToList();
        var breakdown = spec.Breakdown?.Column;
        var offset = (spec.OverTime ? 1 : 0) + (breakdown is null ? 0 : 1);
        IReadOnlyList<double?> Values(object?[] r) => [.. names.Select((_, i) => ResultShapes.Number(r.ElementAtOrDefault(offset + i)))];
        string? Key(object?[] r) => breakdown is null ? null : r.ElementAtOrDefault(spec.OverTime ? 1 : 0) is { } k ? Convert.ToString(k, System.Globalization.CultureInfo.InvariantCulture) : "(none)";
        if (!spec.OverTime)
        {
            return ResultShapes.Totals(names, breakdown, spec.Limit, [.. rows.Select(r => (Key(r), Values(r)))], _ => null);
        }

        return ResultShapes.OverTime(names, breakdown, spec.Limit, [.. rows.Select(r => (ResultShapes.Time(r[0]), Key(r), Values(r)))], _ => null);
    }

    public static SchemaTable? Find(SchemaModel schema, string key) =>
        schema.Tables.FirstOrDefault(t => t.Key == key) ?? schema.Tables.SingleOrDefault(t => t.Name == key && t.Schema.Length > 0 && schema.Tables.Count(x => x.Name == key) == 1);

    /// <summary>The shortest chain of relations from one table to another, each followed from its referring side; null if none within <see cref="SqlBuilderSpec.MaxHops"/>.</summary>
    public static IReadOnlyList<SchemaRelation>? Path(SchemaModel schema, SchemaTable from, SchemaTable to)
    {
        if (from.Key == to.Key)
        {
            return [];
        }

        var frontier = new List<(string Key, List<SchemaRelation> Path)> { (from.Key, []) };
        var seen = new HashSet<string>(StringComparer.Ordinal) { from.Key };
        for (var depth = 0; depth < SqlBuilderSpec.MaxHops; depth++)
        {
            var next = new List<(string, List<SchemaRelation>)>();
            foreach (var (key, path) in frontier)
            {
                foreach (var r in schema.Relations.Where(r => r.FromKey == key && r.Kind != SchemaRelation.Inferred).OrderBy(r => r.Id, StringComparer.Ordinal))
                {
                    if (r.ToKey == to.Key)
                    {
                        return [.. path, r];
                    }

                    if (seen.Add(r.ToKey))
                    {
                        next.Add((r.ToKey, [.. path, r]));
                    }
                }
            }

            frontier = next;
        }

        return null;
    }
}

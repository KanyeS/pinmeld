namespace Pinmeld.Api.Features.DataSources.Schema;

/// <param name="Type">As the source names it (integer, varchar(200), DateTime...).</param>
/// <param name="Comment">The source's own description of it, if it has one.</param>
public sealed record SchemaColumn(string Name, string Type, bool Nullable, bool PrimaryKey, string? Default, string? Comment);

public sealed record SchemaIndex(string Name, IReadOnlyList<string> Columns, bool Unique);

/// <param name="Schema">The schema it's in (public, dbo...); empty where there are none (MySQL's one database, Power BI).</param>
/// <param name="Kind"><c>table</c> or <c>view</c>.</param>
/// <param name="Rows">Roughly how many rows it has, from the database's statistics; never counted.</param>
/// <param name="Measures">Power BI: the model's measures that live in this table.</param>
public sealed record SchemaTable(
    string Schema, string Name, string Kind, string? Comment, long? Rows, IReadOnlyList<SchemaColumn> Columns, IReadOnlyList<SchemaIndex> Indexes,
    IReadOnlyList<string> Measures)
{
    /// <summary>schema.table, or the table alone where there's no schema.</summary>
    public string Key => Schema.Length > 0 ? $"{Schema}.{Name}" : Name;
}

/// <summary>A relation from columns of one table to columns of another (a foreign key, a model relationship, or one Pinmeld suggests).</summary>
/// <param name="Kind"><see cref="Declared"/>, <see cref="Inferred"/> or <see cref="Confirmed"/>.</param>
/// <param name="Note">What else is known: Power BI's cardinality, a foreign key's ON DELETE.</param>
public sealed record SchemaRelation(
    string FromSchema, string FromTable, IReadOnlyList<string> FromColumns, string ToSchema, string ToTable, IReadOnlyList<string> ToColumns, string Kind, string? Note = null)
{
    /// <summary>The database (or model) has it.</summary>
    public const string Declared = "declared";

    /// <summary>Pinmeld guessed it from names and types; an Admin can confirm or dismiss it.</summary>
    public const string Inferred = "inferred";

    /// <summary>An inferred relation an Admin confirmed.</summary>
    public const string Confirmed = "confirmed";

    public string FromKey => FromSchema.Length > 0 ? $"{FromSchema}.{FromTable}" : FromTable;

    public string ToKey => ToSchema.Length > 0 ? $"{ToSchema}.{ToTable}" : ToTable;

    /// <summary>Names it, whatever its kind: the same relation found again has the same id.</summary>
    public string Id => $"{FromKey}({string.Join(",", FromColumns)})->{ToKey}({string.Join(",", ToColumns)})";
}

/// <summary>A source's tables and how they relate: what a schema map shows. Structure only, never the data.</summary>
public sealed record SchemaModel(IReadOnlyList<SchemaTable> Tables, IReadOnlyList<SchemaRelation> Relations)
{
    /// <summary>Set when the source has more tables than a map keeps: an Admin then chooses which schemas to show.</summary>
    public bool Truncated { get; init; }
}

/// <summary>A kind of data source whose structure can be read: databases' catalogs, Power BI's model.</summary>
internal interface ISchemaSource
{
    Task<SchemaModel> ReadSchemaAsync(SourceContext context, CancellationToken ct);
}

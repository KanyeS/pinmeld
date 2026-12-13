namespace Pinmeld.Domain.DataSources;

/// <summary>
/// A data source's schema map: its tables and how they relate, as last read from the source (structure only, never the
/// data), with what people added: the relations Admins confirmed or dismissed, the tables they hid, and descriptions of
/// tables and columns. Kept with the changes found each time it's read again.
/// </summary>
public sealed class DataSourceSchema
{
    public required Guid DataSourceId { get; init; }

    /// <summary>The schema as last read (tables, columns, keys, indexes, relations, inferred ones included), as JSON; empty until it's read.</summary>
    public string SchemaJson { get; set; } = "";

    /// <summary>Changes when the schema does, so a read that finds nothing new records no changes.</summary>
    public string Hash { get; set; } = "";

    public DateTime? ReadAt { get; set; }

    public DateTime? LastErrorAt { get; set; }

    public string? LastError { get; set; }

    /// <summary>Admins' choices, as JSON: <c>{"confirmed":[relation ids],"dismissed":[...],"hidden":[table keys]}</c>.</summary>
    public string DecisionsJson { get; set; } = "{}";

    /// <summary>Descriptions people wrote, as JSON: <c>{"schema.table":{"text":"...","columns":{"name":"..."}}}</c>.</summary>
    public string NotesJson { get; set; } = "{}";

    /// <summary>What changed between reads, newest first, as JSON: <c>[{"at":"...","text":"..."}]</c>; the last 200.</summary>
    public string ChangesJson { get; set; } = "[]";
}

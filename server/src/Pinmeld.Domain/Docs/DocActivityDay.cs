namespace Pinmeld.Domain.Docs;

/// <summary>
/// How busy a doc was on one day (UTC), to show which docs are hot. Anonymous: only totals are kept, never who. Each person
/// counts at most once a day for opening a doc and once for editing it (deduplicated in memory, not stored).
/// </summary>
public sealed class DocActivityDay
{
    /// <summary>Days kept: older rows are removed as new ones are written.</summary>
    public const int KeepDays = 30;

    public required Guid DocId { get; init; }

    public required DateOnly Day { get; init; }

    /// <summary>People who opened the doc that day.</summary>
    public int Views { get; set; }

    /// <summary>People who edited the doc that day.</summary>
    public int Edits { get; set; }
}

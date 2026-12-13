namespace Pinmeld.Domain.DataSources;

/// <summary>
/// A comment on a point of a metric's chart: a moment, and the line it's on (or none for the moment as a whole). Shown on
/// every chart of the metric that covers that moment, on boards and in docs. Replies point to the comment they answer.
/// </summary>
public sealed class MetricComment
{
    public const int MaxTextLength = 4000;
    public const int MaxSeriesLength = 200;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid MetricId { get; init; }

    /// <summary>The moment it's about (UTC), as the chart's time axis has it.</summary>
    public required DateTime Time { get; init; }

    /// <summary>The line it's on, by the series' name; none for the moment as a whole.</summary>
    public string? Series { get; init; }

    /// <summary>The comment this one answers; none for the first of a thread.</summary>
    public Guid? ParentId { get; init; }

    public required string Text { get; set; }

    public required Guid CreatedByUserId { get; init; }

    public DateTime CreatedAt { get; init; }

    public DateTime? UpdatedAt { get; set; }

    /// <summary>When the thread was resolved (on its first comment): it then shows faded.</summary>
    public DateTime? ResolvedAt { get; set; }

    public Guid? ResolvedByUserId { get; set; }
}

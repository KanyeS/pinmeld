namespace Pinmeld.Domain.Notifications;

public static class AnnouncementTones
{
    public const string Info = "info";

    public const string Warning = "warning";

    public const string Success = "success";

    public static readonly IReadOnlyList<string> All = [Info, Warning, Success];
}

/// <summary>
/// A notice shown across the top of the web app and under the bell (in the app and the extension) between
/// <see cref="StartsAt"/> and <see cref="EndsAt"/>, until each person dismisses it.
/// For the whole organisation (set by its Admins), or for one product (its Managers too): then only people who can see the product get it.
/// </summary>
public sealed class Announcement
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OrganizationId { get; init; }

    /// <summary>The product it's for; null for the whole organisation.</summary>
    public Guid? ProjectId { get; init; }

    public required string Title { get; set; }

    /// <summary>Plain text; may be empty.</summary>
    public string Body { get; set; } = "";

    /// <summary>An optional https:// or same-app address to read more.</summary>
    public string? Link { get; set; }

    public string Tone { get; set; } = AnnouncementTones.Info;

    /// <summary>Whether people can close it. When not, it shows until it ends, and doesn't count as unread under the bell.</summary>
    public bool Dismissable { get; set; } = true;

    public required DateTime StartsAt { get; set; }

    /// <summary>When it stops showing; null to show until it's removed.</summary>
    public DateTime? EndsAt { get; set; }

    public required Guid CreatedByUserId { get; init; }

    public DateTime CreatedAt { get; init; }

    public DateTime UpdatedAt { get; set; }

    public bool IsLive(DateTime now) => StartsAt <= now && (EndsAt is not { } end || now < end);
}

/// <summary>One person has dismissed (read) an announcement: it no longer shows at the top for them, and shows as read under the bell.</summary>
public sealed class AnnouncementDismissal
{
    public required Guid AnnouncementId { get; init; }

    public required Guid UserId { get; init; }

    public DateTime DismissedAt { get; init; }
}

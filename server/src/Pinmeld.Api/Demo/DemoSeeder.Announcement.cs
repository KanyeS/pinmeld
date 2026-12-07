using Pinmeld.Domain.Notifications;

namespace Pinmeld.Api.Demo;

/// <summary>The demo notice: an announcement to everyone in the demo, that can't be dismissed, put back with each reset.</summary>
internal sealed partial class DemoSeeder
{
    public const string NoticeTitle = "This is the Pinmeld demo.";

    private void SeedNotice(DateTime now)
    {
        var o = policy.Options;
        db.Announcements.Add(new Announcement
        {
            OrganizationId = DemoPolicy.OrganizationId,
            Title = NoticeTitle,
            Body = $"Everyone shares it, and it's reset every day at {policy.ResetAt:HH:mm} UTC. "
                + $"You can add {o.CommentsPerDay} comments, {o.RepliesPerDay} replies and {o.DocsPerDay} docs a day. "
                + "Comments go on the practice page, and pictures, drawing, links to other websites and some words are turned off. "
                + "Everyone here appears as a guest.",
            Link = policy.PracticePages.Count > 0 ? policy.PracticePages[0] : null,
            Dismissable = false,
            StartsAt = now,
            CreatedByUserId = Team,
            CreatedAt = now,
            UpdatedAt = now,
        });
    }
}

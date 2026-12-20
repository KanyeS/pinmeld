namespace Pinmeld.Tests.Architecture;

/// <summary>
/// Code that broke the rules in <see cref="FeatureBoundaryTests"/> when they were added (2026-12-20). What's listed only
/// gets shorter: don't add to it to make a test pass, and take an entry off once it's fixed (the tests say when).
/// </summary>
internal static class KnownViolations
{
    /// <summary>Endpoints classes that use the database themselves.</summary>
    public static readonly string[] EndpointsUsingTheDatabase =
    [
        "AccessEndpoints",
        "AccessMapEndpoints",
        "AccessRequestEndpoints",
        "AdminEndpoints",
        "AnnouncementEndpoints",
        "AppearanceEndpoints",
        "AppsEndpoints",
        "AssistantEndpoints",
        "AuthEndpoints",
        "BoardEndpoints",
        "ClientRegistrationEndpoints",
        "CommentMediaEndpoints",
        "ContextEndpoints",
        "DataSourceEndpoints",
        "DocCopyEndpoints",
        "DocOrgShareEndpoints",
        "GrafanaEndpoints",
        "KanbanTrackerEndpoints",
        "MetricCommentEndpoints",
        "NetworkEndpoints",
        "NotificationEndpoints",
        "OrganizationEndpoints",
        "PublicMediaEndpoints",
        "PublicShareEndpoints",
        "SetupEndpoints",
        "ShareEndpoints",
        "SignInProviderEndpoints",
        "SiteMapSearchEndpoints",
        "StorageEndpoints",
        "TaskFieldEndpoints",
        "TeamEndpoints",
        "TrackerAccountEndpoints",
        "TrackerAppEndpoints",
        "UpdateEndpoints",
    ];

    /// <summary>
    /// Files past the size where one is worth a look, and how many lines each may have. None today. One that really does a
    /// single job can be listed here, with why: this is the only list that may grow.
    /// </summary>
    public static readonly Dictionary<string, int> LongFiles = [];
}

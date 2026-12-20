namespace Pinmeld.Tests.Architecture;

/// <summary>
/// Code that broke the rules in <see cref="FeatureBoundaryTests"/> when they were added (2026-12-20). These lists only get
/// shorter: don't add to them to make a test pass, and take an entry off once it's fixed (the tests say when).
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

    /// <summary>Files past the size where one is worth a look, and how many lines each may have.</summary>
    public static readonly Dictionary<string, int> LongFiles = new()
    {
        ["Pinmeld.Api/Demo/DemoSeeder.cs"] = 650,
        ["Pinmeld.Api/Features/Docs/BoardEditor.cs"] = 950,
        ["Pinmeld.Api/Features/Kanban/KanbanSync.cs"] = 750,
        ["Pinmeld.Api/Features/Mcp/PinmeldTools.cs"] = 800,
        ["Pinmeld.Api/Features/Storage/StorageCleanup.cs"] = 850,
    };
}

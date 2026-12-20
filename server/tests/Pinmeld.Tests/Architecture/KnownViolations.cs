namespace Pinmeld.Tests.Architecture;

/// <summary>
/// Code that broke the rules in <see cref="FeatureBoundaryTests"/> when they were added (2026-12-20). These lists only get
/// shorter: don't add to them to make a test pass, and take an entry off once it's fixed (the tests say when).
/// </summary>
internal static class KnownViolations
{
    /// <summary>Features that depend on one that depends on them. Without these there would be no cycles.</summary>
    public static readonly string[] WrongWay =
    [
        "Docs -> Mcp",
        "Docs -> Presence",
        "Docs -> SiteMaps",
        "Docs -> Sites",
        "Issues -> Docs",
        "Kanban -> Docs",
        "Notifications -> Kanban",
        "SiteMaps -> Sites",
        "Sites -> Figma",
        "Storage -> Docs",
    ];

    /// <summary>Code that uses another feature's endpoints class as if it were a service.</summary>
    public static readonly string[] EndpointsUsedElsewhere =
    [
        "AdminEndpoints -> MeEndpoints",
        "DemoSeeder -> MetricEndpoints",
        "DemoSeeder -> SiteMapEndpoints",
        "DocEndpoints -> KanbanEndpoints",
        "DocEndpoints -> SiteEndpoints",
        "DocEndpoints -> SiteMapEndpoints",
        "DocWritingTools -> DataSourceEndpoints",
        "DocWritingTools -> DocVideoEndpoints",
        "DocWritingTools -> MetricEndpoints",
        "DocWritingTools -> SchemaEndpoints",
        "FigmaSiteEndpoints -> SiteEndpoints",
        "FigmaTools -> FigmaEndpoints",
        "FigmaTools -> FigmaSiteEndpoints",
        "GrafanaEndpoints -> DocEndpoints",
        "KanbanTools -> DocEndpoints",
        "KanbanTools -> KanbanEndpoints",
        "LiveEndpoints -> MeEndpoints",
        "PinmeldTools -> ActivityEndpoints",
        "PinmeldTools -> DocEndpoints",
        "PinmeldTools -> DocMoveEndpoints",
        "PinmeldTools -> IssueEndpoints",
        "PinmeldTools -> LiveEndpoints",
        "PinmeldTools -> MeEndpoints",
        "PinmeldTools -> ProductFeatureEndpoints",
        "PinmeldTools -> ProjectEndpoints",
        "PublicShareEndpoints -> DocPictureEndpoints",
        "PublicShareEndpoints -> DocVideoEndpoints",
        "PublicShareEndpoints -> MetricEndpoints",
        "SiteEndpoints -> FigmaSiteEndpoints",
        "SiteMapTools -> SiteMapEndpoints",
        "SiteMapTools -> SiteMapServerEndpoints",
        "SiteTools -> DocEndpoints",
        "SiteTools -> SiteEndpoints",
    ];

    /// <summary>Endpoints classes that use the database themselves.</summary>
    public static readonly string[] EndpointsUsingTheDatabase =
    [
        "AccessEndpoints",
        "AccessMapEndpoints",
        "AccessRequestEndpoints",
        "ActivityEndpoints",
        "AdminEndpoints",
        "AnnotationEndpoints",
        "AnnouncementEndpoints",
        "AppearanceEndpoints",
        "AppsEndpoints",
        "AssistantEndpoints",
        "AuthEndpoints",
        "BoardEndpoints",
        "ClientRegistrationEndpoints",
        "ContextEndpoints",
        "DataSourceEndpoints",
        "DocCopyEndpoints",
        "DocEndpoints",
        "DocMoveEndpoints",
        "DocOrgShareEndpoints",
        "DocPictureEndpoints",
        "DocVideoEndpoints",
        "FeatureEndpoints",
        "FigmaEndpoints",
        "FigmaSiteEndpoints",
        "GrafanaEndpoints",
        "IssueEndpoints",
        "KanbanEndpoints",
        "KanbanTrackerEndpoints",
        "LiveEndpoints",
        "MeEndpoints",
        "CommentMediaEndpoints",
        "MetricCommentEndpoints",
        "MetricEndpoints",
        "NetworkEndpoints",
        "NotificationEndpoints",
        "OrganizationEndpoints",
        "ProductFeatureEndpoints",
        "ProjectEndpoints",
        "PublicMediaEndpoints",
        "PublicShareEndpoints",
        "SchemaEndpoints",
        "SetupEndpoints",
        "ShareEndpoints",
        "SignInProviderEndpoints",
        "SiteEndpoints",
        "SiteMapEndpoints",
        "SiteMapSearchEndpoints",
        "SiteMapServerEndpoints",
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
        ["Pinmeld.Api/Features/Docs/DocEndpoints.cs"] = 1500,
        ["Pinmeld.Api/Features/Figma/FigmaEndpoints.cs"] = 700,
        ["Pinmeld.Api/Features/Issues/IssueEndpoints.cs"] = 750,
        ["Pinmeld.Api/Features/Kanban/KanbanSync.cs"] = 750,
        ["Pinmeld.Api/Features/Mcp/PinmeldTools.cs"] = 800,
        ["Pinmeld.Api/Features/SiteMaps/SiteMapEndpoints.cs"] = 700,
        ["Pinmeld.Api/Features/SiteMaps/SiteMapServer.cs"] = 700,
        ["Pinmeld.Api/Features/Storage/StorageCleanup.cs"] = 850,
    };
}

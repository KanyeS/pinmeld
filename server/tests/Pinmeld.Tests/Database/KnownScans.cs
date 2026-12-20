using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Database;

/// <summary>
/// The queries allowed to read a whole table. Any other that a test runs fails <see cref="TableScanTests"/>, as it gets slower with every row
/// anyone adds, for everyone on the server. Each is <c>Table: Class.Method</c>.
/// </summary>
internal static class KnownScans
{
    /// <summary>They need every row (or nearly), or the table stays small. One may be added here, under its reason.</summary>
    private static readonly string[] OnPurpose =
    [
        // Totals for the whole server: in the background, or when an administrator opens the page.
        "AnnotationScreenshots: StorageInventory.CategoriesAsync",
        "AnnotationScreenshots: StorageMeter.DatabaseBytesByOrgAsync",
        "DocRevisions: StorageInventory.CategoriesAsync",
        "DocRevisions: StorageMeter.DatabaseBytesByOrgAsync",
        "Docs: StorageInventory.CategoriesAsync",
        "Docs: StorageMeter.DatabaseBytesByOrgAsync",
        "Organizations: StorageMeter.CountAsync",
        "StoredObjects: StorageInventory.CategoriesAsync",
        "StoredObjects: StorageMeter.CountAsync",
        "TrackerAccounts: TrackerAppEndpoints.ListAsync",
        "UserLogins: SignInProviderEndpoints.ListAsync",
        "Users: AdminEndpoints.MapAdminEndpoints",
        "Users: SetupEndpoints.MapAdminSetupEndpoints",

        // Once when the server starts.
        "AnnotationMedia: StorageBackfill.RunAsync",
        "Docs: StorageBackfill.RunAsync",
        "StoredObjects: StorageBackfill.RunAsync",

        // Instance administrators are in every organisation.
        "Organizations: AccessService.VisibleProjectsAsync",
        "Organizations: ActivityFeed.ListAsync",
        "Organizations: MyAccount.MeAsync",

        // Only on a demo server, which is emptied every day.
        "Annotations: DemoResetService.BuildAsync",
        "Annotations: DemoSaveGuard.CheckLimitsAsync",
        "Docs: DemoSaveGuard.CheckLimitsAsync",
        "Invitations: DemoSeeder.ForgetAsync",
        "Users: DemoSeeder.ForgetAsync",
        "Users: DemoSeeder.MakeGuestsAsync",
        "Users: DemoSeeder.SeedAsync",
    ];

    /// <summary>
    /// Scans from before this check (2026-12-20) that an index or another query might avoid. This only gets shorter: take a
    /// line off when you fix it (nothing notices for you), and don't add one to make a test pass.
    /// </summary>
    private static readonly string[] NotLookedAtYet =
    [
        "AccessGrants: TeamEndpoints.DeleteAsync",
        "AnnotationIssues: IssueSyncService.RunOnceAsync",
        "AnnotationMedia: StorageCleanup.DeleteAsync",
        "Annotations: FigmaCommentSync.OutboundAsync",
        "Annotations: StorageInventory.CategoriesAsync",
        "Annotations: StorageInventory.ProductsAsync",
        "Annotations: StorageInventory.TrashAsync",
        "Announcements: AnnouncementSchedule.PassedAsync",
        "DocRevisions: DocHistoryThinning.ThinAsync",
        "Docs: SiteMapQueries.ListAsync",
        "Docs: SiteQueries.ListAsync",
        "Docs: StorageInventory.TrashAsync",
        "FigmaSiteSources: FigmaSites.WebhookAsync",
        "IssueTrackerConnections: KanbanTrackerEndpoints.ChoicesAsync",
        "KanbanTasks: KanbanTaskQueries.DescribeAsync",
        "KanbanTasks: TaskDueService.RunAsync",
        "OpenIddictApplications: TokenPruningService.PruneUnusedAppsAsync",
        "OpenIddictAuthorizations: AppsEndpoints.ListAsync",
        "OpenIddictAuthorizations: MyAccount.RevokeUserAccessAsync",
        "OpenIddictAuthorizations: TokenPruningService.ExecuteAsync",
        "OpenIddictTokens: MyAccount.RevokeUserAccessAsync",
        "OpenIddictTokens: TokenPruningService.ExecuteAsync",
        "OutboundMessages: NotificationDispatcher.RunOnceAsync",
        "ShareLinks: ShareEndpoints.AdminListAsync",
        "SiteMapPages: SiteMapAudits.AuditAsync",
        "SiteMapPages: SiteMapScreenshots.DropOlderAsync",
        "SiteMapPages: StorageCleanup.DeleteAsync",
        "SiteMapRuns: CrawlerJobs.ClaimAsync",
        "SiteMapRuns: SiteMapScheduler.RunAsync",
        "TrackerAccounts: FigmaCommentSync.PeopleAsync",
        "Users: UpdateService.NotifyAdminsAsync",
    ];

    private static readonly HashSet<string> All = new(OnPurpose.Concat(NotLookedAtYet), StringComparer.Ordinal);

    public static bool Has(TableScan scan) => All.Contains($"{scan.Table}: {scan.Method}");
}

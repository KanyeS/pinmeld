using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Database;

/// <summary>
/// The queries allowed to read a whole table. Any other that a test runs fails <see cref="TableScanTests"/>, as it gets slower with every row
/// anyone adds, for everyone on the server. Each is <c>Table: Class.Method</c>.
/// </summary>
internal static class KnownScans
{
    /// <summary>
    /// They need every row (or nearly), or the table stays small. One may be added here, under its reason. Take a line off
    /// when its query no longer does it: nothing notices for you.
    /// </summary>
    private static readonly HashSet<string> OnPurpose =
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

        // Lists for administrators of the server, across every organisation, when they open the page.
        "Annotations: StorageInventory.TrashAsync",
        "Docs: StorageInventory.TrashAsync",
        "ShareLinks: ShareEndpoints.AdminListAsync",

        // Few rows however big the server gets: one for each site, map, kanban, data source, announcement, person or connected app.
        "Announcements: AnnouncementSchedule.PassedAsync",
        "DataSources: SchemaRefresher.RunAsync",
        "FigmaSiteSources: FigmaCommentSyncService.RunAsync",
        "HostedSites: SiteQueries.ListAsync",
        "KanbanBoards: KanbanSyncService.RunAsync",
        "SiteMaps: SiteMapQueries.ListAsync",
        "Users: UpdateService.NotifyAdminsAsync",

        // Clean-ups a few times a day, where nearly every row is old enough to be looked at.
        "DocRevisions: DocHistoryThinning.ThinAsync",
        "OpenIddictApplications: TokenPruningService.PruneUnusedAppsAsync",
        "OpenIddictAuthorizations: TokenPruningService.ExecuteAsync",
        "OpenIddictTokens: TokenPruningService.ExecuteAsync",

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

    public static bool Has(TableScan scan) => OnPurpose.Contains($"{scan.Table}: {scan.Method}");
}

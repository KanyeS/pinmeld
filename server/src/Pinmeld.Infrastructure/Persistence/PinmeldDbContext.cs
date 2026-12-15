using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.DataSources;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Issues;
using Pinmeld.Domain.Notifications;
using Pinmeld.Domain.Organizations;
using Pinmeld.Domain.Projects;
using Pinmeld.Domain.Settings;
using Pinmeld.Domain.Sharing;
using Pinmeld.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Pinmeld.Infrastructure.Persistence;

/// <summary>
/// The EF Core unit of work for Pinmeld. Entity configurations live in <c>Persistence/Configurations</c>
/// and are discovered automatically. OpenIddict's tables (applications, authorizations, scopes, tokens) are mapped here as well.
/// </summary>
public sealed class PinmeldDbContext(DbContextOptions<PinmeldDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();

    public DbSet<UserLogin> UserLogins => Set<UserLogin>();

    public DbSet<Organization> Organizations => Set<Organization>();

    public DbSet<OrganizationDomain> OrganizationDomains => Set<OrganizationDomain>();

    public DbSet<OrganizationMember> OrganizationMembers => Set<OrganizationMember>();

    public DbSet<Invitation> Invitations => Set<Invitation>();

    public DbSet<Project> Projects => Set<Project>();

    public DbSet<ProductFeature> ProductFeatures => Set<ProductFeature>();

    public DbSet<Audience> Audiences => Set<Audience>();

    public DbSet<Team> Teams => Set<Team>();

    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();

    public DbSet<AccessGrant> AccessGrants => Set<AccessGrant>();

    public DbSet<AccessRequest> AccessRequests => Set<AccessRequest>();

    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();

    public DbSet<ErrorEvent> ErrorEvents => Set<ErrorEvent>();

    public DbSet<Annotation> Annotations => Set<Annotation>();

    public DbSet<AnnotationRevision> AnnotationRevisions => Set<AnnotationRevision>();

    public DbSet<AnnotationReply> AnnotationReplies => Set<AnnotationReply>();

    public DbSet<AnnotationContext> AnnotationContexts => Set<AnnotationContext>();

    public DbSet<AnnotationScreenshot> AnnotationScreenshots => Set<AnnotationScreenshot>();

    public DbSet<AnnotationMedia> AnnotationMedia => Set<AnnotationMedia>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<Integration> Integrations => Set<Integration>();

    public DbSet<DataSource> DataSources => Set<DataSource>();

    public DbSet<DataSourceShare> DataSourceShares => Set<DataSourceShare>();

    public DbSet<DataSourceSchema> DataSourceSchemas => Set<DataSourceSchema>();

    public DbSet<Metric> Metrics => Set<Metric>();

    public DbSet<MetricSnapshot> MetricSnapshots => Set<MetricSnapshot>();

    public DbSet<MetricComment> MetricComments => Set<MetricComment>();

    public DbSet<Announcement> Announcements => Set<Announcement>();

    public DbSet<AnnouncementDismissal> AnnouncementDismissals => Set<AnnouncementDismissal>();

    public DbSet<OutboundMessage> OutboundMessages => Set<OutboundMessage>();

    public DbSet<IssueTrackerConnection> IssueTrackerConnections => Set<IssueTrackerConnection>();

    public DbSet<AnnotationIssue> AnnotationIssues => Set<AnnotationIssue>();

    public DbSet<IssueComment> IssueComments => Set<IssueComment>();

    public DbSet<TrackerAccount> TrackerAccounts => Set<TrackerAccount>();

    public DbSet<Pinmeld.Domain.Figma.FigmaConnection> FigmaConnections => Set<Pinmeld.Domain.Figma.FigmaConnection>();

    public DbSet<Pinmeld.Domain.Figma.FigmaFileLink> FigmaFileLinks => Set<Pinmeld.Domain.Figma.FigmaFileLink>();

    public DbSet<Pinmeld.Domain.Figma.FigmaFrame> FigmaFrames => Set<Pinmeld.Domain.Figma.FigmaFrame>();
    public DbSet<Pinmeld.Domain.Figma.FigmaDesignRef> FigmaDesignRefs => Set<Pinmeld.Domain.Figma.FigmaDesignRef>();
    public DbSet<Pinmeld.Domain.Figma.FigmaSiteSource> FigmaSiteSources => Set<Pinmeld.Domain.Figma.FigmaSiteSource>();
    public DbSet<Pinmeld.Domain.Figma.FigmaComment> FigmaComments => Set<Pinmeld.Domain.Figma.FigmaComment>();

    public DbSet<PullRequestSummary> PullRequestSummaries => Set<PullRequestSummary>();

    public DbSet<ShareLink> ShareLinks => Set<ShareLink>();

    public DbSet<InstanceSetting> InstanceSettings => Set<InstanceSetting>();

    public DbSet<Pinmeld.Domain.Storage.StoredObject> StoredObjects => Set<Pinmeld.Domain.Storage.StoredObject>();

    public DbSet<Doc> Docs => Set<Doc>();

    public DbSet<DocFolder> DocFolders => Set<DocFolder>();

    public DbSet<DocUpdate> DocUpdates => Set<DocUpdate>();

    public DbSet<DocRevision> DocRevisions => Set<DocRevision>();

    public DbSet<DocLink> DocLinks => Set<DocLink>();

    public DbSet<DocTag> DocTags => Set<DocTag>();

    public DbSet<DocTagStyle> DocTagStyles => Set<DocTagStyle>();

    public DbSet<DocOrgShare> DocOrgShares => Set<DocOrgShare>();

    public DbSet<DocActivityDay> DocActivityDays => Set<DocActivityDay>();

    public DbSet<KanbanBoard> KanbanBoards => Set<KanbanBoard>();

    public DbSet<HostedSite> HostedSites => Set<HostedSite>();

    public DbSet<SiteVersion> SiteVersions => Set<SiteVersion>();

    public DbSet<SiteMap> SiteMaps => Set<SiteMap>();

    public DbSet<SiteMapRun> SiteMapRuns => Set<SiteMapRun>();

    public DbSet<SiteMapPage> SiteMapPages => Set<SiteMapPage>();

    public DbSet<SiteMapAudit> SiteMapAudits => Set<SiteMapAudit>();

    public DbSet<SiteMapCheck> SiteMapChecks => Set<SiteMapCheck>();

    public DbSet<SiteMapCheckMark> SiteMapCheckMarks => Set<SiteMapCheckMark>();

    public DbSet<KanbanTask> KanbanTasks => Set<KanbanTask>();

    public DbSet<KanbanTaskAssignee> KanbanTaskAssignees => Set<KanbanTaskAssignee>();

    public DbSet<KanbanTaskTag> KanbanTaskTags => Set<KanbanTaskTag>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PinmeldDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        ArgumentNullException.ThrowIfNull(configurationBuilder);

        // Store roles as readable strings ("Editor") rather than numbers.
        configurationBuilder.Properties<Role>().HaveConversion<string>().HaveMaxLength(16);

        // All timestamps are UTC. SQLite stores them as ISO-8601 text, which sorts correctly, and they are read back as DateTimeKind.Utc.
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
    }

    private sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcDateTimeConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v == null ? v : v.Value.Kind == DateTimeKind.Utc ? v : v.Value.ToUniversalTime(),
        v => v == null ? v : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc));
}

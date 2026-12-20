using System.Text.Json.Serialization;
using Pinmeld.Api.Activity;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Endpoints;
using Pinmeld.Api.Features.Access;
using Pinmeld.Api.Features.Admin;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.DataSources;
using Pinmeld.Api.Features.DataSources.Schema;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Kanban;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Features.Mcp;
using Pinmeld.Api.Features.Me;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Features.Organizations;
using Pinmeld.Api.Features.Presence;
using Pinmeld.Api.Features.Projects;
using Pinmeld.Api.Features.Sharing;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Api.Hosting;
using Pinmeld.Api.Network;
using Pinmeld.Infrastructure;
using Serilog;

// Globalization is on (SQL Server's driver needs it), but the server's culture is the invariant one, wherever it runs:
// numbers, dates and sorting don't depend on the machine's language.
System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.InvariantCulture;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(formatProvider: System.Globalization.CultureInfo.InvariantCulture)
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.AddPinmeldObservability();
    builder.Services.AddPinmeldInfrastructure(builder.Configuration, builder.Environment.ContentRootPath, refuseRiskyQueries: !builder.Environment.IsProduction());
    builder.Services.AddPinmeldHosting(builder.Configuration);
    builder.Services.AddPinmeldLoadShedding(builder.Configuration);
    Pinmeld.Api.Hosting.Performance.PerformanceTracking.AddPinmeldPerformance(builder.Services);
    builder.Services.AddPinmeldNetworkAccess(builder.Configuration);
    builder.Services.AddPinmeldFeatureSwitches(builder.Configuration);
    Pinmeld.Api.Demo.DemoSetup.AddPinmeldDemo(builder.Services, builder.Configuration);
    builder.Services.AddPinmeldMedia(builder.Configuration);
    builder.Services.AddPinmeldStorage();
    Pinmeld.Api.Features.Updates.UpdateSetup.AddPinmeldUpdates(builder.Services, builder.Configuration);
    builder.Services.AddPinmeldNetworkLookup(builder.Configuration);
    builder.Services.AddPinmeldAuth(builder.Configuration, builder.Environment);
    builder.Services.AddPinmeldPresence(builder.Configuration);
    builder.Services.AddPinmeldDocs(builder.Configuration);
    builder.Services.AddPinmeldMcp();
    builder.Services.AddPinmeldNotifications(builder.Configuration);
    builder.Services.AddPinmeldIssues();
    Pinmeld.Api.Features.Figma.FigmaClient.Configure(builder.Services);
    builder.Services.AddScoped<Pinmeld.Api.Features.Figma.FigmaService>();
    builder.Services.AddSingleton<Pinmeld.Api.Features.Figma.FigmaSiteBuilder>();
    builder.Services.AddScoped<Pinmeld.Api.Features.Figma.FigmaCommentSync>();
    builder.Services.AddSingleton<Pinmeld.Api.Features.Figma.FigmaCommentSyncService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<Pinmeld.Api.Features.Figma.FigmaCommentSyncService>());
    builder.Services.AddPinmeldKanban();
    builder.Services.AddPinmeldSharing(builder.Configuration);
    Pinmeld.Api.Features.Sites.SiteSetup.AddPinmeldSites(builder.Services, builder.Configuration);
    Pinmeld.Api.Features.SiteMaps.SiteMapSetup.AddPinmeldSiteMaps(builder.Services, builder.Configuration, builder.Environment);
    Pinmeld.Api.Features.Docs.LinkPreviewer.Configure(builder.Services);
    Pinmeld.Api.Features.Docs.FeedReader.Configure(builder.Services);
    builder.Services.AddPinmeldDataSources(builder.Configuration);
    Pinmeld.Api.Features.Assistant.AssistantSetup.AddPinmeldAssistant(builder.Services);
    Pinmeld.Api.Features.Diagrams.DiagramService.Configure(builder.Services, builder.Configuration);
    builder.Services.AddValidation();
    builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

    var app = builder.Build();

    app.UsePinmeldHosting();
    app.UseViewerApp();
    app.UsePinmeldLoadShedding();
    Pinmeld.Api.Hosting.Performance.PerformanceTracking.UsePinmeldPerformance(app);
    app.UsePinmeldAuth();
    Pinmeld.Api.Demo.DemoSetup.UsePinmeldDemo(app);

    app.MapPinmeldHealthChecks();
    app.MapOpenApi("/openapi/{documentName}.json").AllowAnonymous();
    app.MapSystemEndpoints();
    app.MapPinmeldAuthEndpoints();
    app.MapMeEndpoints();
    app.MapFeatureEndpoints();
    Pinmeld.Api.Features.Appearance.AppearanceEndpoints.MapAppearanceEndpoints(app);
    app.MapAppsEndpoints();
    app.MapOrganizationEndpoints();
    app.MapProjectEndpoints();
    app.MapProductFeatureEndpoints();
    app.MapTeamEndpoints();
    app.MapAccessEndpoints();
    app.MapAccessRequestEndpoints();
    app.MapAccessMapEndpoints();
    app.MapAdminEndpoints();
    Pinmeld.Api.Features.Updates.UpdateEndpoints.MapUpdaterEndpoints(app);
    Pinmeld.Api.Demo.DemoSetup.MapDemoEndpoints(app);
    app.MapAnnotationEndpoints();
    Pinmeld.Api.Features.Assistant.AssistantEndpoints.MapAssistantEndpoints(app);
    app.MapContextEndpoints();
    app.MapPublicMediaEndpoints();
    app.MapMediaEndpoints();
    app.MapStorageEndpoints();
    app.MapNotificationEndpoints();
    app.MapAnnouncementEndpoints();
    app.MapIssueEndpoints();
    app.MapTrackerAccountEndpoints();
    Pinmeld.Api.Features.Figma.FigmaEndpoints.MapFigmaEndpoints(app);
    Pinmeld.Api.Features.Figma.FigmaSiteEndpoints.MapFigmaSiteEndpoints(app);
    app.MapShareEndpoints();
    app.MapPublicShareEndpoints();
    app.MapLiveEndpoints();
    app.MapPresenceEndpoints();
    app.MapDocEndpoints();
    app.MapBoardEndpoints();
    app.MapDocPictureEndpoints();
    app.MapDocVideoEndpoints();
    app.MapFeedEndpoints();
    app.MapKanbanEndpoints();
    app.MapKanbanTrackerEndpoints();
    app.MapTaskFieldEndpoints();
    app.MapDataSourceEndpoints();
    app.MapMetricEndpoints();
    app.MapMetricCommentEndpoints();
    app.MapGrafanaEndpoints();
    app.MapSiteMapSearchEndpoints();
    app.MapSchemaEndpoints();
    Pinmeld.Api.Features.Sites.SiteEndpoints.MapSiteEndpoints(app);
    Pinmeld.Api.Features.SiteMaps.SiteMapEndpoints.MapSiteMapEndpoints(app);
    Pinmeld.Api.Features.SiteMaps.SiteMapServerEndpoints.MapSiteMapServerEndpoints(app);
    app.MapPinmeldMcp();
    app.MapActivityEndpoints();
    app.MapViewerFallback();

    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "Pinmeld server terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

/// <summary>Entry point. Declared partial so integration tests can use <c>WebApplicationFactory&lt;Program&gt;</c>.</summary>
public partial class Program;

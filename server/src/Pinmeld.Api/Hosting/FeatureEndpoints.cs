using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Hosting;

/// <param name="Configured">On or off in the server's configuration (what it goes back to if no administrator had chosen).</param>
public sealed record FeatureSettingResponse(string Feature, string Name, string Description, bool Enabled, FeatureSource Source, bool Configured);

/// <summary>Only the features given change.</summary>
public sealed record UpdateFeaturesRequest(bool? Docs, bool? LiveCursors, bool? Mcp, bool? BugContext = null, bool? IssueTrackers = null, bool? Sharing = null, bool? Boards = null, bool? Kanban = null, bool? Sites = null, bool? SiteMaps = null, bool? DataSources = null, bool? Figma = null);

/// <summary>Which major features are on: everyone signed in can see; instance administrators change them (Admin panel).</summary>
internal static class FeatureEndpoints
{
    public static IEndpointRouteBuilder MapFeatureEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/features", async (FeatureSwitches switches, Demo.DemoPolicy demo, CurrentUser currentUser, CancellationToken ct) =>
                TypedResults.Ok(FeaturesResponse.From(await switches.StatesAsync(ct)) with
                {
                    Demo = demo.Info(limited: (await currentUser.GetAsync(ct))?.IsSystemAdmin != true),
                }))
            .WithTags("Features").RequireAuthorization().WithSummary("Which features are on, so apps can show or hide them");
        return app;
    }

    /// <summary>Mapped under the admin-only group.</summary>
    public static RouteGroupBuilder MapAdminFeatureEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapGet("/features", async (FeatureSwitches switches, Microsoft.Extensions.Options.IOptions<FeatureOptions> options, CancellationToken ct) =>
            TypedResults.Ok(Settings(await switches.StatesAsync(ct), options.Value)))
            .WithSummary("Each major feature, whether it's on, and why");

        admin.MapPut("/features", async (UpdateFeaturesRequest request, FeatureSwitches switches, Microsoft.Extensions.Options.IOptions<FeatureOptions> options,
            CurrentUser currentUser, PinmeldDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct) =>
        {
            var choices = new Dictionary<Feature, bool>();
            if (request.Docs is { } docs)
            {
                choices[Feature.Docs] = docs;
            }

            if (request.LiveCursors is { } cursors)
            {
                choices[Feature.LiveCursors] = cursors;
            }

            if (request.Mcp is { } mcp)
            {
                choices[Feature.Mcp] = mcp;
            }

            if (request.BugContext is { } bugContext)
            {
                choices[Feature.BugContext] = bugContext;
            }

            if (request.IssueTrackers is { } issueTrackers)
            {
                choices[Feature.IssueTrackers] = issueTrackers;
            }

            if (request.Sharing is { } sharing)
            {
                choices[Feature.Sharing] = sharing;
            }

            if (request.Boards is { } boards)
            {
                choices[Feature.Boards] = boards;
            }

            if (request.Kanban is { } kanban)
            {
                choices[Feature.Kanban] = kanban;
            }

            if (request.Sites is { } sites)
            {
                choices[Feature.Sites] = sites;
            }

            if (request.SiteMaps is { } siteMaps)
            {
                choices[Feature.SiteMaps] = siteMaps;
            }

            if (request.DataSources is { } dataSources)
            {
                choices[Feature.DataSources] = dataSources;
            }
            if (request.Figma is { } figma)
            {
                choices[Feature.Figma] = figma;
            }

            audit.Record(AuditActions.FeaturesChanged, null, "instance", (string?)null, choices.ToDictionary(c => c.Key.ToString(), c => c.Value));
            await switches.SaveAsync(choices, db, currentUser.Id, clock.GetUtcNow().UtcDateTime, ct);
            return TypedResults.Ok(Settings(await switches.StatesAsync(ct), options.Value));
        }).WithSummary("Turn features on or off for everyone. Takes effect straight away.");
        return admin;
    }

    private static List<FeatureSettingResponse> Settings(IReadOnlyDictionary<Feature, FeatureState> states, FeatureOptions options) =>
    [
        .. states.Select(s => new FeatureSettingResponse(
            char.ToLowerInvariant(s.Key.ToString()[0]) + s.Key.ToString()[1..], FeatureSwitchExtensions.Name(s.Key), Description(s.Key),
            s.Value.Enabled, s.Value.Source, options[s.Key])),
    ];

    private static string Description(Feature feature) => feature switch
    {
        Feature.Docs => "The organisation knowledge base: docs, the graph, live doc editing, and [[links]] between comments and docs.",
        Feature.LiveCursors => "See each other's cursors, selections and avatars on web pages and in docs.",
        Feature.Mcp => "Let AI assistants such as Claude use Pinmeld as the person who signs them in (MCP). Connected apps keep their access but can't use it while this is off.",
        Feature.BugContext => "Capture a screenshot and page details (browser, window size, the element, console errors, failed requests) with each comment. People can still opt out per comment.",
        Feature.IssueTrackers => "Create GitHub, Jira or Linear issues from comments, and keep their status in step.",
        Feature.Sharing => "Read-only share links for a page's or project's comments, and public docs. Share links work from outside the network allow list; nothing else does.",
        Feature.Boards => "Boards: a big canvas of doc cards, sticky notes, images and links, with arrows wherever docs link each other. Docs open and edit right on the board. Needs docs.",
        Feature.Kanban => "Kanban boards: Jira-style columns of tasks with assignees, due dates, tags, sub-tasks and links between them, synced with Jira if you like. Needs docs.",
        Feature.Sites => "Hosted sites: upload a built prototype (a zip of static files) and comment on it like any page. Each site runs sandboxed, away from Pinmeld's own pages and API. Needs docs.",
        Feature.SiteMaps => "Site maps: follow a site's links (from the extension in the person's own browser, or on the server's crawler when it has one) and map the pages reached, with broken links, pages nothing links to, accessibility problems and things keyboard users can't reach. Needs docs.",
        Feature.DataSources => "Data sources and charts: organisation Admins connect Prometheus and other sources and share them with spaces, whose people chart them live on boards and in docs. Queries go from the server. Needs docs.",
        Feature.Figma => "Figma: show Figma frames in docs and on boards, lay a design over the live page in the extension, keep comments in step with Figma, and import prototypes as hosted sites. People connect their own Figma accounts once an Admin sets up the Figma app.",
        _ => "",
    };
}

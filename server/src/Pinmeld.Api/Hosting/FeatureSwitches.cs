using System.Text.Json;
using Pinmeld.Api.Auth;
using Pinmeld.Domain.Settings;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Hosting;

/// <summary>A major feature that can be turned off. Page comments are the core and are always on.</summary>
public enum Feature
{
    /// <summary>The organisation knowledge base: docs, graph, live doc editing, and [[links]] between comments and docs.</summary>
    Docs,

    /// <summary>Live presence: cursors, selections and avatars on web pages and in docs.</summary>
    LiveCursors,

    /// <summary>AI assistants: the MCP endpoint, app registration and consent.</summary>
    Mcp,

    /// <summary>Screenshots and page details (browser, console errors, failed requests) captured with each comment.</summary>
    BugContext,

    /// <summary>Linking comments to issues in GitHub, GitLab, Forgejo/Gitea, Jira, Linear and Azure DevOps.</summary>
    IssueTrackers,

    /// <summary>Read-only share links for comments and public docs, reachable from outside the network allow list.</summary>
    Sharing,

    /// <summary>Boards: a canvas of doc cards, notes, images and links, with arrows for the links between them. Needs docs.</summary>
    Boards,

    /// <summary>Kanban boards: Jira-style columns of tasks with assignees, due dates, tags and sub-tasks. Needs docs.</summary>
    Kanban,

    /// <summary>Hosted sites: built prototype sites uploaded as a zip and served sandboxed, for comments. Needs docs.</summary>
    Sites,

    /// <summary>Site maps: the pages of a site reachable by its links, found by the extension in the person's browser. Needs docs.</summary>
    SiteMaps,

    /// <summary>Data sources and charts: Prometheus and other sources charted live in docs and on boards. Needs docs.</summary>
    DataSources,
    /// <summary>Figma: frames in docs and boards, design-versus-build in the extension, comment sync, prototypes as hosted sites.</summary>
    Figma,

    /// <summary>The welcome guide: a tour of what people can use here, shown once to each new person and on request after.</summary>
    WelcomeGuide,
}

/// <summary>
/// <c>Pinmeld:Features</c>: which features are on when the server starts. <c>Preset</c> picks a starting set
/// (<see cref="FeaturePresets"/>; Everything when unset), and each feature's own setting beats it, e.g.
/// <c>Pinmeld__Features__Preset=simple</c> with <c>Pinmeld__Features__Docs=false</c> (environment) or
/// <c>--Pinmeld:Features:Mcp=false</c> (command line). These are starting values: once an instance administrator turns a
/// feature on or off in the Admin panel, their choice wins.
/// </summary>
public sealed class FeatureOptions
{
    public const string SectionName = "Pinmeld:Features";

    /// <summary>The starting set: everything (the default), simple, private or comments.</summary>
    public string? Preset { get; set; }

    public bool? Docs { get; set; }

    public bool? LiveCursors { get; set; }

    public bool? Mcp { get; set; }

    public bool? BugContext { get; set; }

    public bool? IssueTrackers { get; set; }

    public bool? Sharing { get; set; }

    public bool? Boards { get; set; }

    public bool? Kanban { get; set; }

    public bool? Sites { get; set; }

    public bool? SiteMaps { get; set; }

    public bool? DataSources { get; set; }

    public bool? Figma { get; set; }

    public bool? WelcomeGuide { get; set; }

    /// <summary>The preset the configuration starts from.</summary>
    public FeaturePreset StartingPreset => FeaturePresets.Find(Preset) ?? FeaturePresets.Everything;

    /// <summary>On or off as configured: the feature's own setting, or else the preset's.</summary>
    public bool this[Feature feature] => Own(feature) ?? StartingPreset.IsOn(feature);

    private bool? Own(Feature feature) => feature switch
    {
        Feature.Docs => Docs,
        Feature.LiveCursors => LiveCursors,
        Feature.Mcp => Mcp,
        Feature.BugContext => BugContext,
        Feature.IssueTrackers => IssueTrackers,
        Feature.Sharing => Sharing,
        Feature.Boards => Boards,
        Feature.Kanban => Kanban,
        Feature.Sites => Sites,
        Feature.SiteMaps => SiteMaps,
        Feature.DataSources => DataSources,
        Feature.Figma => Figma,
        Feature.WelcomeGuide => WelcomeGuide,
        _ => null,
    };
}

/// <summary>Where a feature's state comes from.</summary>
public enum FeatureSource
{
    /// <summary>On, as it is out of the box.</summary>
    Default,

    /// <summary>Turned off in the server's configuration (a startup argument or environment variable, or the preset it starts from).</summary>
    Config,

    /// <summary>Turned on or off by an instance administrator.</summary>
    Admin,
}

public sealed record FeatureState(bool Enabled, FeatureSource Source);

/// <summary>Which features are on: the server's configuration, then administrators' choices (cached; changed through <see cref="SaveAsync"/>).</summary>
public sealed class FeatureSwitches(IOptions<FeatureOptions> options, IServiceScopeFactory scopes, IOptions<Demo.DemoOptions> demo) : IDisposable
{
    /// <summary>
    /// Off on a demo server whatever administrators chose: they take uploads (screenshots, recordings, sites), reach other
    /// services (AI assistants, issue trackers, Figma, public share links) or send visitors' browsers round other sites (site maps).
    /// </summary>
    public static readonly IReadOnlySet<Feature> OffInDemo = new HashSet<Feature> { Feature.BugContext, Feature.Mcp, Feature.IssueTrackers, Feature.Sharing, Feature.Sites, Feature.Figma };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private Dictionary<Feature, bool>? _saved;

    /// <summary>Raised after an administrator saves, with the features that changed and their new state.</summary>
    public event Action<IReadOnlyDictionary<Feature, bool>>? Changed;

    public async Task<bool> IsEnabledAsync(Feature feature, CancellationToken ct) => (await StatesAsync(ct))[feature].Enabled;

    public async Task<IReadOnlyDictionary<Feature, FeatureState>> StatesAsync(CancellationToken ct)
    {
        var saved = await SavedAsync(ct);
        var isDemo = demo.Value.Enabled;
        return Enum.GetValues<Feature>().ToDictionary(f => f, f => isDemo && OffInDemo.Contains(f)
            ? new FeatureState(false, FeatureSource.Config)
            : saved.TryGetValue(f, out var on)
                ? new FeatureState(on, FeatureSource.Admin)
                : new FeatureState(options.Value[f], options.Value[f] ? FeatureSource.Default : FeatureSource.Config));
    }

    /// <summary>Saves administrators' choices (merged with earlier ones) and applies them straight away.</summary>
    public async Task SaveAsync(IReadOnlyDictionary<Feature, bool> choices, PinmeldDbContext db, Guid? userId, DateTime now, CancellationToken ct)
    {
        var before = await StatesAsync(ct);
        var saved = new Dictionary<Feature, bool>(await SavedAsync(ct));
        foreach (var (feature, on) in choices)
        {
            saved[feature] = on;
        }

        var setting = await db.InstanceSettings.SingleOrDefaultAsync(s => s.Key == InstanceSetting.Features, ct);
        if (setting is null)
        {
            setting = new InstanceSetting { Key = InstanceSetting.Features, Value = "" };
            db.InstanceSettings.Add(setting);
        }

        setting.Value = JsonSerializer.Serialize(saved, Json);
        setting.UpdatedAt = now;
        setting.UpdatedByUserId = userId;
        await db.SaveChangesAsync(ct);
        _saved = saved;

        var changed = choices.Where(c => before[c.Key].Enabled != c.Value).ToDictionary(c => c.Key, c => c.Value);
        if (changed.Count > 0)
        {
            Changed?.Invoke(changed);
        }
    }

    public void Dispose() => _loadLock.Dispose();

    private async Task<Dictionary<Feature, bool>> SavedAsync(CancellationToken ct)
    {
        if (_saved is { } saved)
        {
            return saved;
        }

        await _loadLock.WaitAsync(ct);
        try
        {
            if (_saved is null)
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
                var row = await db.InstanceSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == InstanceSetting.Features, ct);
                _saved = row is null || row.Value.Length == 0 ? [] : JsonSerializer.Deserialize<Dictionary<Feature, bool>>(row.Value, Json) ?? [];
            }

            return _saved;
        }
        finally
        {
            _loadLock.Release();
        }
    }
}

/// <summary>What the apps need to know: which features to show.</summary>
/// <param name="Boards">On only while docs are on too: boards are made of docs.</param>
/// <param name="Kanban">On only while docs are on too: kanbans are docs.</param>
/// <param name="Sites">On only while docs are on too: hosted sites are docs.</param>
/// <param name="SiteMaps">On only while docs are on too: site maps are docs.</param>
/// <param name="Figma">Figma frames, design comparisons, comment sync and imported prototypes.</param>
/// <param name="DataSources">On only while docs are on too: charts live in docs and on boards.</param>
/// <param name="WelcomeGuide">Show new people the welcome guide, once.</param>
public sealed record FeaturesResponse(
    bool Docs, bool LiveCursors, bool Mcp, bool BugContext, bool IssueTrackers, bool Sharing, bool Boards = false, bool Kanban = false, bool Sites = false, bool SiteMaps = false,
    bool DataSources = false, bool Figma = false, bool WelcomeGuide = false)
{
    /// <summary>Set on a demo server: what it allows and when it resets. Null otherwise.</summary>
    public Demo.DemoInfo? Demo { get; init; }

    /// <summary>The server's AI model, offered to everyone for Improve and the chat; null when it has none.</summary>
    public Features.Assistant.AssistantInfo? Assistant { get; init; }

    public static FeaturesResponse From(IReadOnlyDictionary<Feature, FeatureState> states) =>
        new(states[Feature.Docs].Enabled, states[Feature.LiveCursors].Enabled, states[Feature.Mcp].Enabled,
            states[Feature.BugContext].Enabled, states[Feature.IssueTrackers].Enabled, states[Feature.Sharing].Enabled,
            states[Feature.Boards].Enabled && states[Feature.Docs].Enabled, states[Feature.Kanban].Enabled && states[Feature.Docs].Enabled,
            states[Feature.Sites].Enabled && states[Feature.Docs].Enabled, states[Feature.SiteMaps].Enabled && states[Feature.Docs].Enabled,
            states[Feature.DataSources].Enabled && states[Feature.Docs].Enabled,
            states[Feature.Figma].Enabled, states[Feature.WelcomeGuide].Enabled);
}

internal static class FeatureSwitchExtensions
{
    public static IServiceCollection AddPinmeldFeatureSwitches(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<FeatureOptions>()
            .Bind(configuration.GetSection(FeatureOptions.SectionName))
            .Validate(o => string.IsNullOrWhiteSpace(o.Preset) || FeaturePresets.Find(o.Preset) is not null,
                $"Pinmeld:Features:Preset must be one of: {string.Join(", ", FeaturePresets.List.Select(p => p.Id))}.")
            .ValidateOnStart();
        services.AddSingleton<FeatureSwitches>();
        return services;
    }

    /// <summary>
    /// Answers 404 "turned off" for a feature's addresses while it's off, before sign-in or anything else runs. The docs
    /// hub signs in with presence tickets, so tickets stay available while either docs or live cursors are on.
    /// </summary>
    public static WebApplication UsePinmeldFeatureSwitches(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;
            Feature[][] needs =
                path.StartsWithSegments("/api/boards", StringComparison.OrdinalIgnoreCase) ? [[Feature.Docs], [Feature.Boards]]
                : path.StartsWithSegments("/sites", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/api/sites", StringComparison.OrdinalIgnoreCase)
                    || IsDocPart(path, "site") ? [[Feature.Docs], [Feature.Sites]]
                : path.StartsWithSegments("/api/sitemaps", StringComparison.OrdinalIgnoreCase) || IsDocPart(path, "sitemap") ? [[Feature.Docs], [Feature.SiteMaps]]
                : path.StartsWithSegments("/api/metrics", StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments("/api/metric-snapshots", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWithSegments("/api/metric-comments", StringComparison.OrdinalIgnoreCase)
                    || IsOrgPart(path, "metrics") || IsOrgPart(path, "data-sources") ? [[Feature.Docs], [Feature.DataSources]]
                : path.StartsWithSegments("/api/kanbans", StringComparison.OrdinalIgnoreCase) && (path.Value ?? "").Contains("/tracker", StringComparison.OrdinalIgnoreCase)
                    ? [[Feature.Docs], [Feature.Kanban], [Feature.IssueTrackers]]
                : path.StartsWithSegments("/api/kanbans", StringComparison.OrdinalIgnoreCase) || IsOrgPart(path, "tasks") ? [[Feature.Docs], [Feature.Kanban]]
                : path.StartsWithSegments("/api/docs", StringComparison.OrdinalIgnoreCase) || IsOrgDocs(path) ? [[Feature.Docs]]
                : path.StartsWithSegments(Features.Presence.PresenceEndpoints.HubPath, StringComparison.OrdinalIgnoreCase) ? [[Feature.LiveCursors]]
                : path.StartsWithSegments("/api/presence/ticket", StringComparison.OrdinalIgnoreCase) ? [[Feature.LiveCursors, Feature.Docs]]
                : IsCommentPart(path, "context") || IsCommentPart(path, "screenshot") || IsCommentPart(path, "media") ? [[Feature.BugContext]]
                : IsCommentPart(path, "issues") || IsProjectPart(path, "issue-trackers") ? [[Feature.IssueTrackers]]
                : path.StartsWithSegments("/api/figma", StringComparison.OrdinalIgnoreCase) || IsProjectPart(path, "figma") || IsOrgPart(path, "figma") ? [[Feature.Figma]]
                : path.StartsWithSegments("/api/shares", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWithSegments("/api/public", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWithSegments("/api/admin/shares", StringComparison.OrdinalIgnoreCase) ? [[Feature.Sharing]]
                : path.StartsWithSegments(McpResource.Path, StringComparison.OrdinalIgnoreCase)
                    || path.StartsWithSegments("/connect/register", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWithSegments("/.well-known/oauth-protected-resource", StringComparison.OrdinalIgnoreCase) ? [[Feature.Mcp]]
                : [];
            // On a demo server visitors can't capture anything, but they can look at the sample comments' captures.
            if (needs is [[Feature.BugContext]] && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
                && context.RequestServices.GetRequiredService<IOptions<Demo.DemoOptions>>().Value.Enabled)
            {
                needs = [];
            }

            // Every group must have a feature that's on.
            if (needs.Length > 0)
            {
                var switches = context.RequestServices.GetRequiredService<FeatureSwitches>();
                var states = await switches.StatesAsync(context.RequestAborted);
                if (needs.FirstOrDefault(group => !group.Any(f => states[f].Enabled)) is { } off)
                {
                    await TurnedOff(off[0]).ExecuteAsync(context);
                    return;
                }
            }

            await next(context);
        });
        return app;
    }

    public static IResult TurnedOff(Feature feature) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: $"{Name(feature)} are turned off on this server.");

    public static string Name(Feature feature) => feature switch
    {
        Feature.Docs => "Docs",
        Feature.LiveCursors => "Live cursors",
        Feature.Mcp => "AI assistants (MCP)",
        Feature.BugContext => "Bug context",
        Feature.IssueTrackers => "Issue trackers",
        Feature.Sharing => "Sharing",
        Feature.Boards => "Boards",
        Feature.Kanban => "Kanban boards",
        Feature.Sites => "Hosted sites",
        Feature.SiteMaps => "Site maps",
        Feature.DataSources => "Data sources and charts",
        Feature.Figma => "Figma",
        Feature.WelcomeGuide => "Welcome guide",
        _ => feature.ToString(),
    };

    /// <summary>/api/docs/{id}/{part} and below.</summary>
    private static bool IsDocPart(PathString path, string part)
    {
        var parts = (path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 4 && parts[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && parts[1].Equals("docs", StringComparison.OrdinalIgnoreCase) && parts[3].Equals(part, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>/api/annotations/{id}/{part}.</summary>
    private static bool IsCommentPart(PathString path, string part)
    {
        var parts = (path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 4 && parts[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && parts[1].Equals("annotations", StringComparison.OrdinalIgnoreCase) && parts[3].Equals(part, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>/api/projects/{id}/{part} and below.</summary>
    private static bool IsProjectPart(PathString path, string part)
    {
        var parts = (path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 4 && parts[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && parts[1].Equals("projects", StringComparison.OrdinalIgnoreCase) && parts[3].Equals(part, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>/api/orgs/{id}/{part} and below.</summary>
    private static bool IsOrgPart(PathString path, string part)
    {
        var parts = (path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 4 && parts[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && parts[1].Equals("orgs", StringComparison.OrdinalIgnoreCase) && parts[3].Equals(part, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>/api/orgs/{id}/docs and below.</summary>
    private static bool IsOrgDocs(PathString path)
    {
        var parts = (path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 4 && parts[0].Equals("api", StringComparison.OrdinalIgnoreCase)
            && parts[1].Equals("orgs", StringComparison.OrdinalIgnoreCase) && parts[3].Equals("docs", StringComparison.OrdinalIgnoreCase);
    }
}

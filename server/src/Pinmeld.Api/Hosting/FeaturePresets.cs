namespace Pinmeld.Api.Hosting;

/// <summary>A starting set of features for a kind of server: which are on, the rest off.</summary>
/// <param name="Id">What the server's configuration names it by (<c>Pinmeld:Features:Preset</c>).</param>
public sealed record FeaturePreset(string Id, string Name, string Description, IReadOnlySet<Feature> On)
{
    public bool IsOn(Feature feature) => On.Contains(feature);
}

/// <summary>
/// Ready-made feature sets, so a new server doesn't need each feature weighed up one by one. The server's configuration
/// starts from one (<c>Pinmeld:Features:Preset</c>, Everything when unset) and administrators can switch to one at any time
/// under Admin → Features. A single feature's own setting always beats the preset.
/// </summary>
public static class FeaturePresets
{
    private static readonly Feature[] All = Enum.GetValues<Feature>();

    /// <summary>Features that do nothing until someone sets up an app, an account or a connection for them.</summary>
    public static readonly IReadOnlySet<Feature> NeedSetup = new HashSet<Feature> { Feature.IssueTrackers, Feature.DataSources, Feature.Figma };

    /// <summary>Features that reach services elsewhere or let people outside in.</summary>
    public static readonly IReadOnlySet<Feature> ReachOutside = new HashSet<Feature>
    {
        Feature.Mcp, Feature.IssueTrackers, Feature.Sharing, Feature.DataSources, Feature.Figma,
    };

    public static readonly FeaturePreset Everything = new(
        "everything", "Everything",
        "Every feature on. Those that need setting up (issue trackers, data sources, Figma) show what to set up until someone does.",
        All.ToHashSet());

    public static readonly FeaturePreset Simple = new(
        "simple", "Simple",
        "Only features that work straight away, with nothing to set up: no issue trackers, data sources or Figma.",
        All.Where(f => !NeedSetup.Contains(f)).ToHashSet());

    public static readonly FeaturePreset Private = new(
        "private", "Private",
        "Nothing that connects to other services or lets people outside in: no AI assistants, issue trackers, share links, data sources or Figma.",
        All.Where(f => !ReachOutside.Contains(f)).ToHashSet());

    public static readonly FeaturePreset CommentsOnly = new(
        "comments", "Comments only",
        "Just comments on web pages, with screenshots, page details and live cursors. No docs, boards or anything built on them.",
        new HashSet<Feature> { Feature.LiveCursors, Feature.BugContext, Feature.WelcomeGuide });

    public static readonly IReadOnlyList<FeaturePreset> List = [Everything, Simple, Private, CommentsOnly];

    /// <summary>A preset by its id (any case), also as "default" or "all" for Everything; null for none or one that doesn't exist.</summary>
    public static FeaturePreset? Find(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        null or "" => null,
        "default" or "all" => Everything,
        "comments-only" or "commentsonly" => CommentsOnly,
        var name => List.FirstOrDefault(p => p.Id == name),
    };
}

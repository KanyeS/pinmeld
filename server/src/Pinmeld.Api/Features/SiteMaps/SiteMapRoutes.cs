namespace Pinmeld.Api.Features.SiteMaps;

/// <param name="Parent">A route, like <c>/c</c> or <c>/</c>: the rule is about the part of the address after it.</param>
/// <param name="Group">
/// True: what comes after <paramref name="Parent"/> is a slug, so its pages are one route (<c>/c/:slug</c>). False: each is
/// its own route, whatever the crawl learned.
/// </param>
public sealed record SiteMapRouteRule(string Parent, bool Group);

/// <summary>
/// Which pages are one route. The extension works a route out as it crawls, but it learns which parts of the site's
/// addresses are slugs as it goes (see <c>RouteLearner</c> in the extension), and people can say so too: both are applied
/// to the stored routes whenever a run is read, so early pages and older runs group the same way.
/// </summary>
internal sealed class SiteMapRoutes
{
    public const string Slug = ":slug";
    public const int MaxParentLength = 500;

    private readonly HashSet<string> groups;
    private readonly Dictionary<string, bool> rules;

    public SiteMapRoutes(IEnumerable<string> learned, IEnumerable<SiteMapRouteRule> rules)
    {
        groups = new HashSet<string>(learned, StringComparer.Ordinal);
        this.rules = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            this.rules[rule.Parent] = rule.Group;
        }
    }

    public bool IsEmpty => groups.Count == 0 && rules.Count == 0;

    /// <summary>
    /// <paramref name="route"/> (of the page at <paramref name="url"/>) with the groups and rules applied, left to right, so
    /// a slug makes the parts after it fall under <c>…/:slug</c>.
    /// </summary>
    public string Apply(string url, string route)
    {
        if (IsEmpty || !route.StartsWith('/'))
        {
            return route;
        }

        var hash = route.IndexOf('#', StringComparison.Ordinal);
        var path = hash < 0 ? route : route[..hash];
        var segments = path.Split('/');
        var raw = Uri.TryCreate(url, UriKind.Absolute, out var parsed) ? parsed.AbsolutePath.Split('/') : [];
        for (var i = 1; i < segments.Length; i++)
        {
            if (segments[i].Length == 0)
            {
                continue;
            }

            var parent = i == 1 ? "/" : string.Join('/', segments[..i]);
            if (rules.TryGetValue(parent, out var group))
            {
                if (!group)
                {
                    // Each its own: the address's own text, even where the extension saw an id.
                    segments[i] = i < raw.Length && raw[i].Length > 0 ? raw[i] : segments[i];
                }
                else if (!segments[i].Contains(':', StringComparison.Ordinal))
                {
                    segments[i] = Slug;
                }
            }
            else if (groups.Contains(parent) && !segments[i].Contains(':', StringComparison.Ordinal))
            {
                segments[i] = Slug;
            }
        }

        return string.Join('/', segments) + (hash < 0 ? "" : route[hash..]);
    }

    /// <summary>Rules as kept: each parent once (the last wins), a route of at most <see cref="MaxParentLength"/> characters.</summary>
    public static List<SiteMapRouteRule> Clean(IEnumerable<SiteMapRouteRule> rules) =>
        [.. rules.Where(r => IsParent(r.Parent)).Reverse().DistinctBy(r => r.Parent, StringComparer.Ordinal).Reverse()];

    /// <summary>Learned groups as kept.</summary>
    public static IEnumerable<string> CleanGroups(IEnumerable<string>? groups) => (groups ?? []).Where(g => g != "/" && IsParent(g));

    private static bool IsParent(string? parent) =>
        parent is { Length: > 0 and <= MaxParentLength } && parent.StartsWith('/') && (parent == "/" || !parent.EndsWith('/'))
        && !parent.Contains('#', StringComparison.Ordinal) && !parent.Any(char.IsWhiteSpace);
}

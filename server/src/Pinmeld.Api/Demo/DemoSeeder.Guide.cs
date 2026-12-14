using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Projects;

namespace Pinmeld.Api.Demo;

/// <summary>
/// The feature guide: a doc for each feature, saying how it works, in a product of its own where visitors are Viewers, so
/// it stays as written while the rest of the demo is theirs to change. Its docs keep the same ids across resets, so links
/// to them (from the README, or shared with someone) keep working. The text is <c>Demo/Guide/*.md</c>, embedded; each
/// file's first line is its title, and its pictures are in <c>Demo/Guide/images</c>.
/// </summary>
internal sealed partial class DemoSeeder
{
    /// <summary>The guide's docs, in order: their file, their fixed id, and their icon and colour.</summary>
    internal static readonly (string File, Guid Id, string Icon, string Color)[] GuideDocs =
    [
        ("00-pinmeld-guide.md", GuideId(0x40), "book-open", "#7c3aed"),
        ("01-commenting.md", GuideId(0x41), "message-square", "#2563eb"),
        ("02-captures.md", GuideId(0x42), "camera", "#dc2626"),
        ("03-docs.md", GuideId(0x43), "file-text", "#0891b2"),
        ("04-graph.md", GuideId(0x44), "waypoints", "#7c3aed"),
        ("05-presence.md", GuideId(0x45), "mouse-pointer-2", "#ea580c"),
        ("06-boards.md", GuideId(0x46), "layout-dashboard", "#16a34a"),
        ("07-kanban.md", GuideId(0x47), "square-kanban", "#2563eb"),
        ("08-sites.md", GuideId(0x48), "globe", "#0d9488"),
        ("09-sharing.md", GuideId(0x49), "share-2", "#db2777"),
        ("10-trackers.md", GuideId(0x4a), "git-pull-request", "#475569"),
        ("11-notifications.md", GuideId(0x4b), "bell", "#e8a100"),
        ("12-claude.md", GuideId(0x4c), "bot", "#c2410c"),
        ("13-access.md", GuideId(0x4d), "shield-check", "#16a34a"),
        ("14-look.md", GuideId(0x4e), "palette", "#db2777"),
        ("15-admin.md", GuideId(0x4f), "settings", "#475569"),
        ("16-site-maps.md", GuideId(0x50), "map", "#ea580c"),
        ("17-data-sources.md", GuideId(0x51), "chart-line", "#0891b2"),
        ("18-figma.md", GuideId(0x52), "frame", "#a855f7"),
        ("19-vault.md", GuideId(0x53), "lock-keyhole", "#475569"),
        ("20-desktop-app.md", GuideId(0x54), "monitor", "#2563eb"),
    ];

    /// <summary>
    /// The sample docs the guide links to keep fixed ids too, so the guide's files can link to them on the demo (and the
    /// links work from GitHub).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, Guid> SampleDocIds = new Dictionary<string, Guid>(StringComparer.Ordinal)
    {
        ["Welcome to the Pinmeld demo"] = GuideId(0x30),
        ["Run your own Pinmeld"] = GuideId(0x31),
        ["Checkout bugs"] = GuideId(0x32),
        ["Demo roadmap"] = GuideId(0x33),
        ["Everything a doc can do"] = GuideId(0x34),
        ["Demo map"] = GuideId(0x35),
        [DashboardTitle] = GuideId(0x36),
        [ReportTitle] = GuideId(0x37),
    };

    private static Guid GuideId(int n) => Guid.Parse($"0193d000-0000-7000-8000-00000000de{n:x2}");

    /// <summary>The guide's product, which visitors can read but not change.</summary>
    private void AddGuideProduct(DateTime now)
    {
        db.Projects.Add(new Project { Id = DemoPolicy.GuideProductId, OrganizationId = DemoPolicy.OrganizationId, Name = "Pinmeld guide", CreatedAt = now });
        db.AccessGrants.Add(new AccessGrant
        {
            OrganizationId = DemoPolicy.OrganizationId, ResourceType = AccessResourceType.Project, ResourceId = DemoPolicy.GuideProductId,
            PrincipalType = AccessPrincipalType.Team, PrincipalId = DemoPolicy.VisitorsTeamId, Role = Role.Viewer, CreatedAt = now,
        });
    }

    /// <summary>Adds the guide's docs (not saved yet).</summary>
    private List<Doc> AddGuideDocs(DateTime now) =>
        [.. GuideDocs.Select(g =>
        {
            var (title, text) = GuideText(g.File);
            return AddDoc(DemoPolicy.GuideProductId, "", title, now, ToWikiLinks(text), icon: g.Icon, color: g.Color, id: g.Id);
        })];

    /// <summary>
    /// The guide's files link with Markdown, so they read properly on GitHub: <c>[Docs](03-docs.md)</c> to another guide
    /// doc, or a link to a sample doc on the demo. In Pinmeld they're <c>[[links]]</c>, so they show as links between docs
    /// (backlinks, the graph). An error for a link to a file or sample doc that isn't there.
    /// </summary>
    internal static string ToWikiLinks(string text)
    {
        var titles = GuideDocs.ToDictionary(g => g.File, g => GuideTitle(g.File), StringComparer.Ordinal);
        var samples = SampleDocIds.ToDictionary(p => p.Value, p => p.Key);
        return GuideLink().Replace(text, m =>
        {
            var shown = m.Groups["text"].Value;
            var title = m.Groups["file"].Success
                ? titles.GetValueOrDefault(m.Groups["file"].Value)
                : Guid.TryParse(m.Groups["id"].Value, out var id) ? samples.GetValueOrDefault(id) : null;
            if (title is null)
            {
                throw new InvalidOperationException($"The guide links to {m.Value}, which isn't a guide file or sample doc.");
            }

            return shown == title ? $"[[{title}]]" : $"[[{title}|{shown}]]";
        });
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\[(?<text>[^\[\]]+)\]\((?:(?<file>\d\d-[a-z-]+\.md)|https://demo\.pinmeld\.online/orgs/[0-9a-f-]+/docs/(?<id>[0-9a-f-]+))\)")]
    private static partial System.Text.RegularExpressions.Regex GuideLink();

    private static string GuideTitle(string file) => GuideText(file).Title;

    /// <summary>A guide doc's title (its first line, a heading) and its text.</summary>
    internal static (string Title, string Text) GuideText(string file)
    {
        using var stream = typeof(DemoSeeder).Assembly.GetManifestResourceStream($"Pinmeld.Api.Demo.Guide.{file}")
            ?? throw new InvalidOperationException($"The guide's {file} isn't embedded.");
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd().ReplaceLineEndings("\n");
        var first = text.Split('\n', 2)[0];
        if (!first.StartsWith("# ", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"The guide's {file} must start with a # heading: its title.");
        }

        // Pictures are beside the files (images/…), for reading them on GitHub; the server serves them for the docs.
        return (first[2..].Trim(), text.Replace("](images/", "](/api/demo/guide/", StringComparison.Ordinal));
    }
}

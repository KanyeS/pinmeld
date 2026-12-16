using System.ComponentModel.DataAnnotations;
using Pinmeld.Domain.Projects;

namespace Pinmeld.Api.Features.SiteMaps;

/// <summary>A link on a crawled page: where it goes, that address as a route, and its text.</summary>
/// <param name="Opens">
/// The page's full addresses the links to it had, with their query (<c>/watch?v=…</c>), when they had one: pages are kept
/// without it. At most <see cref="MaxOpens"/>; null when none had a query.
/// </param>
public sealed record SiteMapLink(string Url, string Route, string Text, IReadOnlyList<string>? Opens = null)
{
    public const int MaxOpens = 5;
}

/// <summary>Something on a page that looks clickable but can't be reached with the keyboard.</summary>
/// <param name="Text">Its text, shortened.</param>
/// <param name="Element">What it is, like <c>div.card-title</c>.</param>
public sealed record SiteMapClickable(string Text, string Element);

/// <summary>A problem a run found.</summary>
/// <param name="Kind">
/// broken (a page that didn't load or answered with an error), leaves (a page that sends visitors to another site),
/// deep (more than <see cref="SiteMapFindings.DeepClicks"/> clicks from the start), keyboard (looks clickable, but
/// keyboard users can't reach it), sitemap (in sitemap.xml, but no link leads there) or feature (a feature's pages that
/// no link leads to), accessibility (an axe-core rule broken), structure (headings, labels and landmarks, for pages
/// axe-core couldn't check, and what axe doesn't cover) or slow (a page that took long to load).
/// </param>
/// <param name="Link">More about the problem and how to fix it.</param>
/// <param name="Url">The page it's about, when it's about one.</param>
/// <param name="Pages">The pages involved: those linking to a broken page, or those a keyboard problem is on.</param>
/// <param name="SiteWide">
/// An accessibility problem with the same elements on most pages (a shared header, footer or pop-up): reported once, apart
/// from the rule's problems on single pages.
/// </param>
public sealed record SiteMapFindingResponse(
    [property: AllowedValues("broken", "leaves", "deep", "keyboard", "sitemap", "feature", "accessibility", "structure", "slow")] string Kind,
    [property: AllowedValues("error", "warning", "info")] string Severity,
    string Title, string? Detail, string? Url, IReadOnlyList<string> Pages, string? Link = null, string? Rule = null, bool SiteWide = false);

/// <summary>A visited page as the findings need it.</summary>
internal sealed record CrawledPage(
    string Url, string Route, string? FinalUrl, int? Status, int Depth, string? Error, IReadOnlyList<SiteMapLink> Links, IReadOnlyList<SiteMapClickable> Clickables)
{
    public SiteMapTiming? Timing { get; init; }

    /// <summary>What axe-core found; null when it didn't check the page.</summary>
    public IReadOnlyList<AxeViolation>? Axe { get; init; }

    public SiteMapSkeleton? Skeleton { get; init; }
}

/// <summary>What a finished (or running) crawl found, worked out from its pages. Pure, so it's tested on its own.</summary>
internal static class SiteMapFindings
{
    /// <summary>Pages more clicks than this from the start are reported as hard to find.</summary>
    public const int DeepClicks = 4;

    /// <summary>Pages that took longer than this (milliseconds to load) are reported as slow.</summary>
    public const int SlowMs = 5000;

    /// <summary>The most pages listed with one finding.</summary>
    private const int MaxPagesPerFinding = 20;

    public static List<SiteMapFindingResponse> Compute(
        string startUrl, IReadOnlyList<CrawledPage> pages, IReadOnlyList<string> sitemapUrls, IReadOnlyList<ProductFeature> features, bool capped)
    {
        var findings = new List<SiteMapFindingResponse>();
        var start = Uri.TryCreate(startUrl, UriKind.Absolute, out var s) ? s : null;
        var linkedFrom = pages
            .SelectMany(p => p.Links.Select(l => (Target: Key(l.Url), From: p.Url)))
            .GroupBy(x => x.Target, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(x => x.From).Distinct(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        List<string> From(string url) => [.. (linkedFrom.GetValueOrDefault(Key(url)) ?? []).Take(MaxPagesPerFinding)];

        foreach (var page in pages.OrderBy(p => p.Depth).ThenBy(p => p.Url, StringComparer.Ordinal))
        {
            if (page.Error is { } error)
            {
                findings.Add(new("broken", "error", "Page didn't load", error, page.Url, From(page.Url)));
            }
            else if (page.Status is >= 400 and var status)
            {
                findings.Add(new("broken", "error", $"Broken link: the page answers {status}", null, page.Url, From(page.Url)));
            }
            else if (start is not null && page.FinalUrl is { } final && Uri.TryCreate(final, UriKind.Absolute, out var to) && !SameSite(start, to))
            {
                findings.Add(new("leaves", "info", $"Sends visitors to {to.Host}", $"Redirects to {final}. Often a sign-in page.", page.Url, From(page.Url)));
            }
        }

        // One per route: the shallowest of its pages.
        foreach (var route in pages.Where(p => p.Error is null && p.Status is not >= 400).GroupBy(p => p.Route, StringComparer.Ordinal)
            .Select(g => g.MinBy(p => p.Depth)!).Where(p => p.Depth > DeepClicks).OrderByDescending(p => p.Depth))
        {
            findings.Add(new("deep", "warning", $"{route.Depth} clicks from the start page",
                $"Pages more than {DeepClicks} clicks deep are hard to find, and harder still for keyboard and screen-reader users.", route.Url, From(route.Url)));
        }

        // Shared parts of the layout repeat on every page: one finding per thing, listing the pages it's on.
        foreach (var group in pages.SelectMany(p => p.Clickables.Select(c => (Clickable: c, p.Url)))
            .GroupBy(x => (x.Clickable.Element, x.Clickable.Text))
            .OrderByDescending(g => g.Count()))
        {
            var on = group.Select(x => x.Url).Distinct(StringComparer.Ordinal).ToList();
            var label = group.Key.Text.Length > 0 ? $"“{group.Key.Text}”" : group.Key.Element;
            findings.Add(new("keyboard", "warning", $"{label} can't be reached with the keyboard",
                $"A {group.Key.Element} that looks clickable, but isn't a link or button and has no tabindex, so keyboard and screen-reader users can't use it."
                + (on.Count > 1 ? $" On {on.Count} pages." : ""),
                on[0], [.. on.Take(MaxPagesPerFinding)]));
        }

        Accessibility(pages, findings);
        Structure(pages, findings);

        foreach (var page in pages.Where(p => p.Timing?.Load > SlowMs).OrderByDescending(p => p.Timing!.Load).Take(10))
        {
            findings.Add(new("slow", "info", $"Took {page.Timing!.Load / 1000.0:0.#} s to load",
                "Measured in your browser during the crawl, so your connection counts too. A PageSpeed Insights audit says more.", page.Url, []));
        }

        var reached = pages.Select(p => Key(p.Url)).Concat(linkedFrom.Keys).ToHashSet(StringComparer.Ordinal);
        var cappedNote = capped ? " The crawl stopped at its page limit, so a link may be on a page it didn't visit." : "";
        foreach (var url in sitemapUrls.Where(u => !reached.Contains(Key(u))).Take(100))
        {
            findings.Add(new("sitemap", "warning", "In sitemap.xml, but no link leads there",
                "Search engines know about this page, but visitors can't get to it by clicking." + cappedNote, url, []));
        }

        if (start is not null)
        {
            var addresses = pages.Select(p => p.Url).Concat(pages.SelectMany(p => p.Links.Select(l => l.Url))).Distinct(StringComparer.Ordinal).ToList();
            foreach (var feature in features)
            {
                foreach (var pattern in feature.UrlPatterns.Where(p => IsOnSite(p, start)))
                {
                    if (!addresses.Any(a => FeaturePatterns.Matches(pattern, a)))
                    {
                        findings.Add(new("feature", "warning", $"No link leads to {feature.Name}",
                            $"None of the pages reached match {pattern}." + cappedNote, null, []));
                    }
                }
            }
        }

        return [.. findings.OrderBy(f => f.Severity switch { "error" => 0, "warning" => 1, _ => 2 })];
    }

    /// <summary>
    /// Elements are site-wide when they break the same rule on at least this share of the pages axe-core checked (and on at
    /// least <see cref="SiteWideMinPages"/>): a shared header, footer or pop-up, reported once rather than on every page.
    /// </summary>
    internal const double SiteWideShare = 0.5;

    internal const int SiteWideMinPages = 3;

    /// <summary>
    /// One finding per axe-core rule, listing the pages that break it, most serious first. A rule's site-wide elements (see
    /// <see cref="SiteWideShare"/>) get a finding of their own, and the rule's other finding counts only what's left on each page.
    /// </summary>
    private static void Accessibility(IReadOnlyList<CrawledPage> pages, List<SiteMapFindingResponse> findings)
    {
        var checkedPages = pages.Where(p => p.Axe is not null).ToList();
        var wide = SiteWideElements(checkedPages);
        var rows = checkedPages.SelectMany(p => p.Axe!.Select(v => (Violation: v, p.Url,
            Shared: Math.Min(v.Count, v.Nodes.Select(n => n.S).Distinct(StringComparer.Ordinal).Count(s => wide.Contains((v.Id, s))))))).ToList();
        var found = new List<(SiteMapFindingResponse Finding, int Rank, int Pages)>();

        foreach (var rule in rows.Where(r => r.Shared > 0).GroupBy(x => x.Violation.Id, StringComparer.Ordinal))
        {
            var first = rule.First().Violation;
            var on = rule.Select(x => x.Url).Distinct(StringComparer.Ordinal).ToList();
            var elements = wide.Count(w => w.Rule == rule.Key);
            found.Add((new("accessibility", SeverityOf(first.Impact), first.Help,
                $"{Capitalise(first.Impact)}: the same {elements} {(elements == 1 ? "element" : "elements")} on {on.Count} of {checkedPages.Count} pages, "
                + "so likely a shared header, footer or pop-up. Fixing it once fixes every page.",
                on[0], [.. on.Take(MaxPagesPerFinding)], first.Url.Length > 0 ? first.Url : null, rule.Key, SiteWide: true),
                ImpactRank(first.Impact), on.Count));
        }

        foreach (var rule in rows.Where(r => r.Violation.Count > r.Shared).GroupBy(x => x.Violation.Id, StringComparer.Ordinal))
        {
            var first = rule.First().Violation;
            var on = rule.Select(x => x.Url).Distinct(StringComparer.Ordinal).ToList();
            var elements = rule.Sum(x => x.Violation.Count - x.Shared);
            found.Add((new("accessibility", SeverityOf(first.Impact), first.Help,
                $"{Capitalise(first.Impact)}: {elements} {(elements == 1 ? "element" : "elements")}"
                + (on.Count > 1 ? $" on {on.Count} pages." : "."),
                on[0], [.. on.Take(MaxPagesPerFinding)], first.Url.Length > 0 ? first.Url : null, rule.Key), ImpactRank(first.Impact), on.Count));
        }

        findings.AddRange(found.OrderBy(f => f.Rank).ThenByDescending(f => f.Pages).Select(f => f.Finding));
    }

    /// <summary>The (rule, element selector) pairs found on most of the checked pages: see <see cref="SiteWideShare"/>.</summary>
    internal static HashSet<(string Rule, string Selector)> SiteWideElements(IReadOnlyList<CrawledPage> checkedPages)
    {
        var need = Math.Max(SiteWideMinPages, (int)Math.Ceiling(checkedPages.Count * SiteWideShare));
        if (checkedPages.Count < need)
        {
            return [];
        }

        return checkedPages
            .SelectMany(p => p.Axe!.SelectMany(v => v.Nodes.Where(n => n.S.Length > 0).Select(n => (Rule: v.Id, Selector: n.S))).Distinct())
            .GroupBy(x => x)
            .Where(g => g.Count() >= need)
            .Select(g => g.Key)
            .ToHashSet();
    }

    private static string SeverityOf(string impact) => impact is "critical" or "serious" ? "error" : impact == "moderate" ? "warning" : "info";

    private static readonly Dictionary<string, (string Severity, string Title, string Detail)> StructureIssues = new(StringComparer.Ordinal)
    {
        ["no-label"] = ("error", "A form field has no label", "Screen readers can't say what to type in it."),
        ["placeholder-label"] = ("warning", "A form field is labelled only by its placeholder",
            "The placeholder disappears once someone types, and many screen readers skip it."),
        ["no-name"] = ("error", "A button has no name", "Screen readers announce it only as “button”."),
        ["no-text"] = ("error", "A link has no text", "Screen readers can't say where it goes."),
        ["no-alt"] = ("error", "An image has no alt text", "Screen readers can't describe it. Give decorative images alt=\"\"."),
        ["skipped-level"] = ("warning", "A heading skips a level", "Screen-reader users move between headings by level, so a gap looks like missing content."),
        ["empty-heading"] = ("warning", "A heading is empty", "Screen readers announce a heading with nothing in it."),
        ["no-h1"] = ("warning", "The page has no main heading (h1)", "A main heading tells visitors, and screen readers, what the page is."),
        ["many-h1"] = ("info", "The page has more than one main heading (h1)", "One h1 makes the page's subject clear."),
        ["no-main"] = ("warning", "The page has no main region", "A <main> lets keyboard and screen-reader users skip straight to the content."),
        ["no-lang"] = ("warning", "The page doesn't say its language", "Without lang on <html>, screen readers may read it with the wrong voice."),
        ["no-title"] = ("error", "The page has no title", "The title is what tabs, bookmarks and screen readers call the page."),
    };

    /// <summary>What axe-core already reports for checked pages.</summary>
    private static readonly HashSet<string> AxeCovers = ["no-label", "no-name", "no-text", "no-alt", "skipped-level", "empty-heading", "no-h1", "no-main", "no-lang", "no-title"];

    /// <summary>
    /// One finding per kind of structure problem in the skeletons, listing the pages it's on. Problems axe-core reports
    /// itself are left out for pages it checked, so nothing is listed twice.
    /// </summary>
    private static void Structure(IReadOnlyList<CrawledPage> pages, List<SiteMapFindingResponse> findings)
    {
        var issues = pages.Where(p => p.Skeleton is not null)
            .SelectMany(p => p.Skeleton!.Issues.Concat(p.Skeleton.Blocks.SelectMany(b => b.I ?? []))
                .Where(i => StructureIssues.ContainsKey(i) && (p.Axe is null || !AxeCovers.Contains(i)))
                .Select(i => (Issue: i, p.Url)))
            .GroupBy(x => x.Issue, StringComparer.Ordinal);
        foreach (var group in issues.OrderBy(g => StructureIssues[g.Key].Severity switch { "error" => 0, "warning" => 1, _ => 2 }))
        {
            var (severity, title, detail) = StructureIssues[group.Key];
            var on = group.Select(x => x.Url).Distinct(StringComparer.Ordinal).ToList();
            findings.Add(new("structure", severity, title, detail + (on.Count > 1 ? $" On {on.Count} pages." : ""), on[0],
                [.. on.Take(MaxPagesPerFinding)], null, group.Key));
        }
    }

    private static int ImpactRank(string impact) => impact switch { "critical" => 0, "serious" => 1, "moderate" => 2, _ => 3 };

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>An address compared without a trailing slash, its query or its case in the host.</summary>
    internal static string Key(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return url;
        }

        var path = uri.AbsolutePath.Length > 1 ? uri.AbsolutePath.TrimEnd('/') : uri.AbsolutePath;
        var fragment = uri.Fragment.StartsWith("#/", StringComparison.Ordinal) || uri.Fragment.StartsWith("#!/", StringComparison.Ordinal) ? uri.Fragment : "";
        return $"{uri.Scheme}://{uri.Authority.ToLowerInvariant()}{path}{fragment}";
    }

    internal static bool SameSite(Uri a, Uri b) =>
        string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Authority, b.Authority, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a feature's page pattern is about the site being mapped: it starts with its host.</summary>
    internal static bool IsOnSite(string pattern, Uri start)
    {
        var at = pattern.IndexOf("://", StringComparison.Ordinal);
        var rest = at >= 0 ? pattern[(at + 3)..] : pattern;
        return rest.StartsWith(start.Authority + "/", StringComparison.OrdinalIgnoreCase) || rest.Equals(start.Authority, StringComparison.OrdinalIgnoreCase)
            || rest.Equals(start.Authority + "*", StringComparison.OrdinalIgnoreCase);
    }
}

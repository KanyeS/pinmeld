using System.ComponentModel.DataAnnotations;

namespace Pinmeld.Api.Features.SiteMaps;

/// <summary>One box of a page's skeleton (see <see cref="SiteMapSkeleton"/>).</summary>
/// <param name="K">
/// What it is: landmark, heading, text, image, media, button, link, form, field or clickable. Boxes of other kinds are
/// dropped (not refused), so a newer extension still works with an older server.
/// </param>
/// <param name="R">Where it was, in document pixels: x, y, width, height.</param>
/// <param name="T">A short label: the landmark's name, the heading's or button's text, a field's label and type.</param>
/// <param name="L">A heading's level.</param>
/// <param name="I">
/// Problems with it: no-label, placeholder-label (a field), no-name (a button), no-text (a link), no-alt (an image),
/// keyboard (looks clickable, can't be reached), skipped-level, empty-heading (a heading).
/// </param>
/// <param name="S">
/// A CSS selector for it, to pin a comment or a checklist to it and show it on the live page. Older extensions sent one
/// only for headings, buttons, forms, fields, images, clickables and boxes with problems.
/// </param>
public sealed record SkeletonBlock(
    string K,
    IReadOnlyList<int> R, string? T = null, int? L = null, IReadOnlyList<string>? I = null, string? S = null);

/// <summary>A page reduced to the boxes of what's on it: no styles, no text but short labels, never form values.</summary>
/// <param name="W">The page's width.</param>
/// <param name="H">Its height (pages are cut off at 8000 pixels).</param>
/// <param name="Issues">Problems with the page as a whole: no-h1, many-h1, no-main, no-lang, no-title.</param>
public sealed record SiteMapSkeleton(int W, int H, IReadOnlyList<SkeletonBlock> Blocks, IReadOnlyList<string> Issues);

/// <summary>How the page loaded in the crawl's tab.</summary>
/// <param name="Ttfb">Milliseconds to the first byte.</param>
/// <param name="Dcl">Milliseconds to DOMContentLoaded.</param>
/// <param name="Load">Milliseconds to the load event.</param>
/// <param name="Bytes">Bytes transferred, the page and what it loaded.</param>
/// <param name="Requests">Requests made, the page included.</param>
public sealed record SiteMapTiming(int? Ttfb, int? Dcl, int? Load, long? Bytes, int Requests);

/// <summary>An element that breaks an accessibility rule.</summary>
/// <param name="S">Its CSS selector.</param>
/// <param name="Html">The start of its HTML.</param>
/// <param name="R">Where it was, when it could be found: x, y, width, height.</param>
public sealed record AxeNode(string S, string Html, IReadOnlyList<int>? R);

/// <summary>An accessibility rule (WCAG 2 A/AA or best practice) axe-core found broken on a page.</summary>
/// <param name="Impact">minor, moderate, serious or critical (rules with another impact are dropped).</param>
/// <param name="Url">axe's explanation of the rule and how to fix it.</param>
/// <param name="Count">Elements that break it.</param>
/// <param name="Nodes">Up to five of them.</param>
public sealed record AxeViolation(
    string Id, string Impact, string Help, string Url, int Count,
    IReadOnlyList<AxeNode> Nodes);

/// <summary>Keeps what the extension sends within bounds, dropping what isn't well formed.</summary>
internal static class SiteMapDetails
{
    public const int MaxBlocks = 600;
    public const int MaxRules = 40;
    public const int MaxNodes = 5;

    private static readonly HashSet<string> Kinds = ["landmark", "heading", "text", "image", "media", "button", "link", "form", "field", "clickable"];
    private static readonly HashSet<string> BlockIssues = ["no-label", "placeholder-label", "no-name", "no-text", "no-alt", "keyboard", "skipped-level", "empty-heading"];
    private static readonly HashSet<string> PageIssues = ["no-h1", "many-h1", "no-main", "no-lang", "no-title"];
    private static readonly HashSet<string> Impacts = ["minor", "moderate", "serious", "critical"];

    public static SiteMapSkeleton? Clean(SiteMapSkeleton? skeleton)
    {
        if (skeleton is null)
        {
            return null;
        }

        var blocks = (skeleton.Blocks ?? [])
            .Where(b => b is not null && Kinds.Contains(b.K) && Box(b.R) is not null)
            .Take(MaxBlocks)
            .Select(b => new SkeletonBlock(
                b.K, Box(b.R)!, Text(b.T, 100), b.L is >= 1 and <= 6 ? b.L : null,
                b.I?.Where(BlockIssues.Contains).Distinct().ToList() is { Count: > 0 } issues ? issues : null, Text(b.S, 500)))
            .ToList();
        return new SiteMapSkeleton(Math.Clamp(skeleton.W, 0, 20_000), Math.Clamp(skeleton.H, 0, 20_000), blocks,
            [.. (skeleton.Issues ?? []).Where(PageIssues.Contains).Distinct()]);
    }

    public static SiteMapTiming? Clean(SiteMapTiming? timing) =>
        timing is null ? null : new SiteMapTiming(Ms(timing.Ttfb), Ms(timing.Dcl), Ms(timing.Load), timing.Bytes is >= 0 ? timing.Bytes : null, Math.Max(0, timing.Requests));

    public static List<AxeViolation>? Clean(IReadOnlyList<AxeViolation>? axe) =>
        axe?.Where(v => v is not null && v.Id is { Length: > 0 and <= 100 } && Impacts.Contains(v.Impact))
            .Take(MaxRules)
            .Select(v => new AxeViolation(v.Id, v.Impact, Text(v.Help, 300) ?? v.Id, SafeLink(v.Url), Math.Max(0, v.Count),
                [.. (v.Nodes ?? []).Take(MaxNodes).Select(n => new AxeNode(Text(n.S, 500) ?? "", Text(n.Html, 300) ?? "", Box(n.R)))]))
            .ToList();

    /// <summary>Only axe's own documentation is linked to.</summary>
    private static string SafeLink(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "dequeuniversity.com" ? uri.AbsoluteUri : "";

    private static IReadOnlyList<int>? Box(IReadOnlyList<int>? r) =>
        r is { Count: 4 } && r[2] > 0 && r[3] > 0 ? [Math.Clamp(r[0], -20_000, 20_000), Math.Clamp(r[1], 0, 20_000), Math.Min(r[2], 20_000), Math.Min(r[3], 20_000)] : null;

    private static int? Ms(int? value) => value is >= 0 and < 600_000 ? value : null;

    private static string? Text(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];
}

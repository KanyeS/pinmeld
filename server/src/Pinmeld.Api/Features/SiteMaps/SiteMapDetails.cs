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

/// <summary>
/// One thing on a page a person can use: a link, button, field, tab, menu item, anything focusable, or something that
/// looks clickable.
/// </summary>
/// <param name="K">
/// Its role: link, button, textbox, searchbox, spinbutton, checkbox, radio, switch, combobox, listbox, option, slider,
/// tab, menuitem, menuitemcheckbox, menuitemradio, treeitem, file, disclosure, editable, media, focusable or clickable.
/// Others are dropped.
/// </param>
/// <param name="N">Its accessible name, or a field's label.</param>
/// <param name="T">The element: its tag, or an input's type.</param>
/// <param name="S">A CSS selector for it; inside a shadow root, the host's selector, <c> &gt;&gt;&gt; </c>, then its own.</param>
/// <param name="R">Where it was, when it was showing: x, y, width, height.</param>
/// <param name="St">Its states: disabled, hidden, expanded, collapsed, checked, mixed, pressed, selected, required, readonly.</param>
/// <param name="I">Problems: no-name, no-label, placeholder-label, keyboard, positive-tabindex.</param>
public sealed record PageControl(
    string K, string N, string S, string? T = null, IReadOnlyList<int>? R = null, IReadOnlyList<string>? St = null, IReadOnlyList<string>? I = null);

/// <summary>A page reduced to the boxes of what's on it: no styles, no text but short labels, never form values.</summary>
/// <param name="W">The page's width.</param>
/// <param name="H">Its height (pages are cut off at 8000 pixels).</param>
/// <param name="Issues">Problems with the page as a whole: no-h1, many-h1, no-main, no-lang, no-title.</param>
/// <param name="Controls">
/// Everything on the page a person can use, in page order, hidden ones included (at most 1000). Null from extensions and
/// crawlers older than the list.
/// </param>
/// <param name="ControlsCapped">Whether the page had more than that.</param>
public sealed record SiteMapSkeleton(
    int W, int H, IReadOnlyList<SkeletonBlock> Blocks, IReadOnlyList<string> Issues, IReadOnlyList<PageControl>? Controls = null, bool ControlsCapped = false);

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
    public const int MaxControls = 1000;

    private static readonly HashSet<string> Kinds = ["landmark", "heading", "text", "image", "media", "button", "link", "form", "field", "clickable"];
    private static readonly HashSet<string> BlockIssues = ["no-label", "placeholder-label", "no-name", "no-text", "no-alt", "keyboard", "skipped-level", "empty-heading"];
    private static readonly HashSet<string> ControlKinds =
    [
        "link", "button", "textbox", "searchbox", "spinbutton", "checkbox", "radio", "switch", "combobox", "listbox", "option", "slider", "tab",
        "menuitem", "menuitemcheckbox", "menuitemradio", "treeitem", "file", "disclosure", "editable", "media", "focusable", "clickable",
    ];

    private static readonly HashSet<string> ControlStates = ["disabled", "hidden", "expanded", "collapsed", "checked", "mixed", "pressed", "selected", "required", "readonly"];
    private static readonly HashSet<string> ControlIssues = ["no-name", "no-label", "placeholder-label", "keyboard", "positive-tabindex"];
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
        var controls = skeleton.Controls?
            .Where(c => c is not null && ControlKinds.Contains(c.K) && c.S is { Length: > 0 })
            .ToList();
        return new SiteMapSkeleton(Math.Clamp(skeleton.W, 0, 20_000), Math.Clamp(skeleton.H, 0, 20_000), blocks,
            [.. (skeleton.Issues ?? []).Where(PageIssues.Contains).Distinct()],
            controls?.Take(MaxControls)
                .Select(c => new PageControl(
                    c.K, Text(c.N, 100) ?? "", Text(c.S, 500)!, Text(c.T, 30), Box(c.R),
                    Only(c.St, ControlStates), Only(c.I, ControlIssues)))
                .ToList(),
            controls is not null && (skeleton.ControlsCapped || controls.Count > MaxControls));
    }

    /// <summary>The kind of element a checklist on a control is kept as: field, button, link, media or clickable.</summary>
    public static string CheckKind(string role) => role switch
    {
        "link" => "link",
        "textbox" or "searchbox" or "spinbutton" or "checkbox" or "radio" or "switch" or "combobox" or "listbox" or "slider" or "file" or "editable" => "field",
        "media" => "media",
        "focusable" or "clickable" => "clickable",
        _ when ControlKinds.Contains(role) => "button",
        _ => role,
    };

    private static List<string>? Only(IReadOnlyList<string>? values, HashSet<string> allowed) =>
        values?.Where(allowed.Contains).Distinct().ToList() is { Count: > 0 } kept ? kept : null;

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

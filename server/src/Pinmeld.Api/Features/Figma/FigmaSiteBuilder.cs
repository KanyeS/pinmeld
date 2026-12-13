using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json.Nodes;

namespace Pinmeld.Api.Features.Figma;

/// <summary>A page of a site built from Figma: the frame it shows and the file it's in.</summary>
/// <param name="X">Where the frame is on its Figma page (left), for comments Figma places by page position.</param>
/// <param name="Y">Where the frame is on its Figma page (top).</param>
public sealed record FigmaScreen(string Path, string NodeId, string Name, double Width, double Height, double X = 0, double Y = 0)
{
    /// <summary>What links to the page: the start is the site's own address (<c>./</c>), so it's one page, not two.</summary>
    public string Href => Path == "index.html" ? "./" : Path;
}

/// <summary>Something to click on a screen: where it is in the frame, and where it goes.</summary>
/// <param name="Href">A page of the site, or an https address (opened in a new tab).</param>
internal sealed record FigmaHotspot(double X, double Y, double Width, double Height, string Href, string Label, bool External);

/// <summary>Text of a frame, laid over its picture so it can be selected, found and commented on.</summary>
internal sealed record FigmaText(double X, double Y, double Width, double Height, double FontSize, string Text);

/// <summary>What a built site is: the file, its version, and its pages (the first is index.html).</summary>
internal sealed record FigmaSite(string FileName, string Version, IReadOnlyList<FigmaScreen> Screens, IReadOnlyList<string> Notes);

/// <summary>
/// Builds a hosted site from a Figma file's prototype: one static page per top-level frame of one Figma page, each showing
/// the frame's picture with its prototype links (navigate, back, open a link) as real links over it, and its text laid
/// over the picture, see-through. The pages have no script at all, so the site runs under the same sandbox and CSP as any
/// uploaded site, and nothing about how sites are kept apart from Pinmeld changes.
/// <para>Figma counts file reads per account and View/Collab seats get very few, so a build asks Figma three times: the
/// file's pages, the frames' contents, and their pictures (once per size, in practice once).</para>
/// </summary>
internal sealed class FigmaSiteBuilder(FigmaClient figma)
{
    public const int MaxScreens = 60;
    private const int MaxHotspots = 400;
    private const int MaxTexts = 1500;
    private const int MaxTextLength = 2000;

    /// <summary>Figma renders at most 32 megapixels; frames are drawn at 2x where that fits, else smaller.</summary>
    private const double MaxPixels = 30_000_000;

    private static readonly HashSet<string> ClickTriggers = ["ON_CLICK", "ON_PRESS"];

    /// <summary>Builds the site's files into <paramref name="folder"/>.</summary>
    /// <param name="startNodeId">The frame to start at, or null for the prototype's starting point (else the page's first frame).</param>
    public async Task<FigmaSite> BuildAsync(FigmaAuth auth, string fileKey, string? startNodeId, string folder, CancellationToken ct)
    {
        var file = await figma.PagesAsync(auth, fileKey, ct);
        var fileName = file["name"]?.GetValue<string>() ?? fileKey;
        var version = file["version"]?.GetValue<string>() ?? "";
        var notes = new List<string>();
        var (frames, start) = ChooseFrames(file, startNodeId, notes);
        if (frames.Count == 0)
        {
            throw new FigmaException("That Figma page has no frames to make pages from.");
        }

        var screens = Screens(frames, start);
        var nodes = await figma.NodesAsync(auth, fileKey, [.. screens.Select(s => s.NodeId)], version, ct);

        // Rendered in as few requests as the sizes allow: 2x, or smaller for very big frames.
        var byScale = screens.GroupBy(s => Scale(s.Width, s.Height));
        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var group in byScale)
        {
            var urls = await figma.RenderAsync(auth, fileKey, [.. group.Select(s => s.NodeId)], group.Key, version, ct);
            foreach (var screen in group)
            {
                if (urls.GetValueOrDefault(screen.NodeId) is { } url)
                {
                    var bytes = await figma.DownloadAsync(url, ct);
                    if (bytes is [0x89, 0x50, 0x4E, 0x47, ..])
                    {
                        images[screen.NodeId] = bytes;
                    }
                }
            }
        }

        Directory.CreateDirectory(Path.Combine(folder, "figma"));
        await File.WriteAllTextAsync(Path.Combine(folder, "figma", "site.css"), Css, ct);
        var backs = BackTargets(screens, nodes);
        foreach (var screen in screens)
        {
            var (hotspots, texts) = nodes.TryGetValue(screen.NodeId, out var node) ? Contents(node, screens, backs.GetValueOrDefault(screen.NodeId)) : ([], []);
            string? image = null;
            if (images.TryGetValue(screen.NodeId, out var png))
            {
                image = $"figma/{Safe(screen.NodeId)}.png";
                await File.WriteAllBytesAsync(Path.Combine(folder, image), png, ct);
            }
            else
            {
                notes.Add($"Figma couldn't draw the frame “{screen.Name}”; its page shows only its text and links.");
            }

            await File.WriteAllTextAsync(Path.Combine(folder, screen.Path), Page(screen, fileName, image, hotspots, texts), Encoding.UTF8, ct);
        }

        return new FigmaSite(fileName, version, screens, notes);
    }

    /// <summary>
    /// The frames to make pages of, and the one to start at: the frames at the top of the Figma page that has
    /// <paramref name="startNodeId"/> (or is it), else of the first page with a prototype starting point, else of the first
    /// page with frames.
    /// </summary>
    internal static (List<JsonNode> Frames, string? Start) ChooseFrames(JsonNode file, string? startNodeId, List<string> notes)
    {
        var pages = file["document"]?["children"]?.AsArray().OfType<JsonNode>().ToList() ?? [];
        static List<JsonNode> FramesOf(JsonNode page) => [.. (page["children"]?.AsArray() ?? []).OfType<JsonNode>()
            .Where(n => n["type"]?.GetValue<string>() is "FRAME" or "COMPONENT" && n["visible"]?.GetValue<bool>() != false)];
        static string? Id(JsonNode n) => n["id"]?.GetValue<string>();
        static string? FlowStart(JsonNode page) => page["flowStartingPoints"]?.AsArray().FirstOrDefault()?["nodeId"]?.GetValue<string>();

        var page = (startNodeId is null ? null : pages.FirstOrDefault(p => Id(p) == startNodeId || FramesOf(p).Any(f => Id(f) == startNodeId)))
            ?? pages.FirstOrDefault(p => FlowStart(p) is not null && FramesOf(p).Count > 0)
            ?? pages.FirstOrDefault(p => FramesOf(p).Count > 0);
        if (page is null)
        {
            return ([], null);
        }

        var frames = FramesOf(page);
        if (frames.Count > MaxScreens)
        {
            notes.Add($"The Figma page has {frames.Count} frames; the site has the first {MaxScreens}.");
        }

        var start = new[] { startNodeId, FlowStart(page) }.FirstOrDefault(id => id is not null && frames.Any(f => Id(f) == id));
        var kept = frames.Take(MaxScreens).ToList();
        if (start is not null && !kept.Any(f => Id(f) == start))
        {
            kept[^1] = frames.First(f => Id(f) == start);
        }

        return (kept, start ?? Id(kept[0]));
    }

    /// <summary>A page per frame: the start is index.html, the others are named by their node id, which stays the same when a frame is renamed.</summary>
    internal static List<FigmaScreen> Screens(IReadOnlyList<JsonNode> frames, string? start) =>
    [
        .. frames
            .Select(f => (Node: f, Id: f["id"]!.GetValue<string>()))
            .OrderByDescending(f => f.Id == start)
            .Select(f => new FigmaScreen(
                f.Id == start ? "index.html" : $"{Safe(f.Id)}.html",
                f.Id,
                Clip(f.Node["name"]?.GetValue<string>() ?? f.Id, 200),
                Math.Max(1, f.Node["absoluteBoundingBox"]?["width"]?.GetValue<double>() ?? 1),
                Math.Max(1, f.Node["absoluteBoundingBox"]?["height"]?.GetValue<double>() ?? 1),
                f.Node["absoluteBoundingBox"]?["x"]?.GetValue<double>() ?? 0,
                f.Node["absoluteBoundingBox"]?["y"]?.GetValue<double>() ?? 0)),
    ];

    /// <summary>
    /// Where Back goes from each screen. Pages have no script to remember the way they came, so it's the one screen that
    /// leads there, if only one does; otherwise the start.
    /// </summary>
    internal static Dictionary<string, FigmaScreen> BackTargets(IReadOnlyList<FigmaScreen> screens, IReadOnlyDictionary<string, JsonNode> nodes)
    {
        var from = screens.ToDictionary(s => s.NodeId, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var screen in screens)
        {
            if (nodes.TryGetValue(screen.NodeId, out var node))
            {
                foreach (var target in Destinations(node))
                {
                    if (from.TryGetValue(target, out var sources) && target != screen.NodeId)
                    {
                        sources.Add(screen.NodeId);
                    }
                }
            }
        }

        return screens.ToDictionary(
            s => s.NodeId,
            s => from[s.NodeId].Count == 1 ? screens.First(x => x.NodeId == from[s.NodeId].First()) : screens[0],
            StringComparer.Ordinal);
    }

    /// <summary>What a frame's links and text are, placed in the frame's own pixels.</summary>
    internal static (List<FigmaHotspot> Hotspots, List<FigmaText> Texts) Contents(JsonNode frame, IReadOnlyList<FigmaScreen> screens, FigmaScreen? back)
    {
        var origin = Box(frame) ?? (0, 0, 0, 0);
        var hotspots = new List<FigmaHotspot>();
        var texts = new List<FigmaText>();
        var byId = screens.ToDictionary(s => s.NodeId, StringComparer.Ordinal);

        void Walk(JsonNode node, bool top)
        {
            if (node["visible"]?.GetValue<bool>() == false)
            {
                return;
            }

            if (!top && Box(node) is { } box && hotspots.Count < MaxHotspots && Link(node, byId, back) is { } link)
            {
                // Named by its text; layer names ("Rectangle 12") rarely say anything, so otherwise by where it goes.
                var label = Clip(Words(node), 120);
                var (x, y, w, h) = Within(box, origin);
                if (w > 0 && h > 0)
                {
                    hotspots.Add(new FigmaHotspot(x, y, w, h, link.Href, link.Describe(label), link.External));
                }
            }

            if (node["type"]?.GetValue<string>() == "TEXT" && Box(node) is { } textBox && texts.Count < MaxTexts
                && node["characters"]?.GetValue<string>() is { Length: > 0 } characters)
            {
                var (x, y, w, h) = Within(textBox, origin);
                if (w > 0 && h > 0)
                {
                    texts.Add(new FigmaText(x, y, w, h, node["style"]?["fontSize"]?.GetValue<double>() ?? 14, Clip(characters, MaxTextLength)));
                }
            }

            foreach (var child in node["children"]?.AsArray().OfType<JsonNode>() ?? [])
            {
                Walk(child, false);
            }
        }

        Walk(frame, true);
        return (hotspots, texts);
    }

    private sealed record Target(string Href, bool External, string Verb)
    {
        public string Describe(string label) => label.Length > 0 ? label : Verb;
    }

    /// <summary>Where clicking a node goes in the prototype: the first action of its first click interaction that the site can do.</summary>
    private static Target? Link(JsonNode node, IReadOnlyDictionary<string, FigmaScreen> screens, FigmaScreen? back)
    {
        foreach (var interaction in node["interactions"]?.AsArray().OfType<JsonNode>() ?? [])
        {
            if (!ClickTriggers.Contains(interaction["trigger"]?["type"]?.GetValue<string>() ?? ""))
            {
                continue;
            }

            foreach (var action in interaction["actions"]?.AsArray().OfType<JsonNode>() ?? [])
            {
                switch (action["type"]?.GetValue<string>())
                {
                    case "NODE" when action["navigation"]?.GetValue<string>() is "NAVIGATE" or "SWAP" or "OVERLAY"
                        && action["destinationId"]?.GetValue<string>() is { } id && screens.TryGetValue(id, out var screen):
                        return new Target(screen.Href, false, $"Go to {screen.Name}");
                    case "BACK" when back is not null:
                        return new Target(back.Href, false, "Back");
                    case "URL" when action["url"]?.GetValue<string>() is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                        && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp):
                        return new Target(uri.AbsoluteUri, true, $"Open {uri.Host}");
                }
            }
        }

        // Prototypes made before interactions were in the API.
        return node["transitionNodeID"]?.GetValue<string>() is { } legacy && screens.TryGetValue(legacy, out var old)
            ? new Target(old.Href, false, $"Go to {old.Name}")
            : null;
    }

    /// <summary>The frames a frame's links go to.</summary>
    private static IEnumerable<string> Destinations(JsonNode node)
    {
        foreach (var interaction in node["interactions"]?.AsArray().OfType<JsonNode>() ?? [])
        {
            foreach (var action in interaction?["actions"]?.AsArray().OfType<JsonNode>() ?? [])
            {
                if (action["type"]?.GetValue<string>() == "NODE" && action["destinationId"]?.GetValue<string>() is { } id)
                {
                    yield return id;
                }
            }
        }

        if (node["transitionNodeID"]?.GetValue<string>() is { } legacy)
        {
            yield return legacy;
        }

        foreach (var child in node["children"]?.AsArray().OfType<JsonNode>() ?? [])
        {
            foreach (var id in Destinations(child))
            {
                yield return id;
            }
        }
    }

    /// <summary>The text inside a node, for a link's name.</summary>
    private static string Words(JsonNode node)
    {
        var words = new StringBuilder();
        void Collect(JsonNode n)
        {
            if (words.Length > 200 || n["visible"]?.GetValue<bool>() == false)
            {
                return;
            }

            if (n["type"]?.GetValue<string>() == "TEXT" && n["characters"]?.GetValue<string>() is { } text)
            {
                words.Append(' ').Append(text);
            }

            foreach (var child in n["children"]?.AsArray().OfType<JsonNode>() ?? [])
            {
                Collect(child);
            }
        }

        Collect(node);
        return string.Join(' ', words.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static (double X, double Y, double W, double H)? Box(JsonNode node) =>
        node["absoluteBoundingBox"] is { } b && b["x"] is not null && b["y"] is not null
            ? (b["x"]!.GetValue<double>(), b["y"]!.GetValue<double>(), b["width"]?.GetValue<double>() ?? 0, b["height"]?.GetValue<double>() ?? 0)
            : null;

    /// <summary>A box in the frame's own pixels, cut to the frame.</summary>
    private static (double X, double Y, double W, double H) Within((double X, double Y, double W, double H) box, (double X, double Y, double W, double H) frame)
    {
        var left = Math.Max(0, box.X - frame.X);
        var top = Math.Max(0, box.Y - frame.Y);
        var right = Math.Min(frame.W, box.X - frame.X + box.W);
        var bottom = Math.Min(frame.H, box.Y - frame.Y + box.H);
        return (Round(left), Round(top), Round(Math.Max(0, right - left)), Round(Math.Max(0, bottom - top)));
    }

    internal static double Scale(double width, double height) =>
        width * height * 4 <= MaxPixels ? 2 : width * height <= MaxPixels ? 1 : 0.5;

    internal static string Page(FigmaScreen screen, string fileName, string? image, IReadOnlyList<FigmaHotspot> hotspots, IReadOnlyList<FigmaText> texts)
    {
        var html = HtmlEncoder.Default;
        string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        string Place(double x, double y, double w, double h) => $"left:{N(x)}px;top:{N(y)}px;width:{N(w)}px;height:{N(h)}px";

        var page = new StringBuilder();
        page.Append("<!doctype html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n")
            .Append(CultureInfo.InvariantCulture, $"<meta name=\"viewport\" content=\"width={N(Math.Ceiling(screen.Width))}\">\n")
            .Append(CultureInfo.InvariantCulture, $"<title>{html.Encode(screen.Name)} · {html.Encode(fileName)}</title>\n")
            .Append("<link rel=\"stylesheet\" href=\"figma/site.css\">\n</head>\n<body>\n")
            .Append(CultureInfo.InvariantCulture, $"<main class=\"frame\" style=\"width:{N(screen.Width)}px;height:{N(screen.Height)}px\" data-figma-node=\"{html.Encode(screen.NodeId)}\">\n");
        if (image is not null)
        {
            page.Append(CultureInfo.InvariantCulture, $"<img src=\"{html.Encode(image)}\" alt=\"{html.Encode(screen.Name)}\" width=\"{N(screen.Width)}\" height=\"{N(screen.Height)}\">\n");
        }

        foreach (var text in texts)
        {
            page.Append(CultureInfo.InvariantCulture, $"<p class=\"t\" style=\"{Place(text.X, text.Y, text.Width, text.Height)};font-size:{N(text.FontSize)}px\">{html.Encode(text.Text)}</p>\n");
        }

        foreach (var spot in hotspots)
        {
            var external = spot.External ? " target=\"_blank\" rel=\"noopener noreferrer\"" : "";
            page.Append(CultureInfo.InvariantCulture, $"<a class=\"hot\" href=\"{html.Encode(spot.Href)}\"{external} style=\"{Place(spot.X, spot.Y, spot.Width, spot.Height)}\" aria-label=\"{html.Encode(spot.Label)}\" title=\"{html.Encode(spot.Label)}\"></a>\n");
        }

        page.Append("</main>\n</body>\n</html>\n");
        return page.ToString();
    }

    internal const string Css = """
        html, body { margin: 0; background: #e8e8e8; }
        .frame { position: relative; margin: 0 auto; background: #fff; overflow: hidden; }
        .frame > img { display: block; width: 100%; height: 100%; }
        .t { position: absolute; margin: 0; color: transparent; line-height: 1.2; white-space: pre-wrap; overflow: hidden; font-family: system-ui, sans-serif; }
        .t::selection { background: rgba(37, 99, 235, 0.3); color: transparent; }
        .hot { position: absolute; display: block; border-radius: 2px; }
        .hot:hover, .hot:focus-visible { outline: 2px solid rgba(37, 99, 235, 0.7); background: rgba(37, 99, 235, 0.08); }

        """;

    /// <summary>A node id as a file name: <c>12:34</c> is <c>12-34</c>.</summary>
    internal static string Safe(string nodeId) => nodeId.Replace(':', '-').Replace(';', '_');

    private static double Round(double v) => Math.Round(v, 2);

    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;
}

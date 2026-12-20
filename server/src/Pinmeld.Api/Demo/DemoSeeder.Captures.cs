using System.Text.Json;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Media;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Storage;

namespace Pinmeld.Api.Demo;

/// <summary>
/// The sample comments' captures: what the extension takes with a comment on your own server (a screenshot, the page
/// details with console errors and failed requests, a full-page screenshot and a recording), so the demo shows them
/// off even though visitors can't make their own. The pictures and recording are of the practice page, kept in
/// Demo/Samples.
/// </summary>
internal sealed partial class DemoSeeder
{
    private static readonly JsonSerializerOptions CaptureJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// A sample from Demo/Samples. It's read straight from the loaded assembly, so it takes no room in the server's small
    /// heap: copying the recording into memory is where a daily reset once ran out of it.
    /// </summary>
    private static Stream OpenSample(string name) =>
        typeof(DemoSeeder).Assembly.GetManifestResourceStream($"Pinmeld.Api.Demo.Samples.{name}")
            ?? throw new InvalidOperationException($"The demo sample {name} is missing from the build.");

    /// <summary>A small sample's bytes, for the ones kept in the database.</summary>
    private static byte[] SampleBytes(string name)
    {
        using var stream = OpenSample(name);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>
    /// The broken "Add to basket" button gets everything: a screenshot, page details with the error behind it, the whole
    /// page and a recording of the clicks doing nothing. The price gets a screenshot and page details.
    /// </summary>
    private async Task AddCapturesAsync(Annotation buy, Annotation price, CancellationToken ct)
    {
        db.AnnotationScreenshots.Add(Screenshot(buy, "screenshot-buy.jpg", 804, 196));
        db.AnnotationContexts.Add(Context(buy, "#practice-buy", """<button class="btn primary" id="practice-buy" type="button">Add to basket</button>""",
            [
                new ConsoleEntry("warning", "[basket] No session yet: starting an empty basket", buy.CreatedAt.AddSeconds(-14)),
                new ConsoleEntry("error", "Uncaught TypeError: Cannot read properties of undefined (reading 'sku')\n    at addToBasket (shop.4f1c2a.js:42:18)\n    at HTMLButtonElement.<anonymous> (shop.4f1c2a.js:88:5)", buy.CreatedAt.AddSeconds(-9)),
                new ConsoleEntry("error", "Uncaught TypeError: Cannot read properties of undefined (reading 'sku')\n    at addToBasket (shop.4f1c2a.js:42:18)\n    at HTMLButtonElement.<anonymous> (shop.4f1c2a.js:88:5)", buy.CreatedAt.AddSeconds(-7)),
            ],
            [
                new NetworkEntry("GET", "https://pinmeld.online/api/basket", 404, 87, buy.CreatedAt.AddSeconds(-15)),
                new NetworkEntry("POST", "https://pinmeld.online/api/basket/items", 500, 312, buy.CreatedAt.AddSeconds(-9)),
            ]));
        await AddMediaAsync(buy, MediaKinds.FullPage, "fullpage.jpg", "image/jpeg", 1280, 2142, ct);
        await AddMediaAsync(buy, MediaKinds.Video, "recording.webm", "video/webm", 1280, 720, ct);

        db.AnnotationScreenshots.Add(Screenshot(price, "screenshot-price.jpg", 804, 195));
        db.AnnotationContexts.Add(Context(price, "#practice-price", """<p class="price" id="practice-price">$129</p>""", [], []));
        await db.SaveChangesAsync(ct);
    }

    private static AnnotationScreenshot Screenshot(Annotation a, string file, int width, int height) => new()
    {
        AnnotationId = a.Id, ContentType = "image/jpeg", Bytes = SampleBytes(file), Width = width, Height = height, CreatedAt = a.CreatedAt,
    };

    private static AnnotationContext Context(Annotation a, string selector, string html, List<ConsoleEntry> console, List<NetworkEntry> network) => new()
    {
        AnnotationId = a.Id, Browser = "Chrome 131", Os = "macOS 15",
        UserAgent = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36",
        ViewportWidth = 1280, ViewportHeight = 720, DevicePixelRatio = 2, Zoom = 1, Selector = selector, ElementHtml = html,
        Console = JsonSerializer.Serialize(console, CaptureJson), Network = JsonSerializer.Serialize(network, CaptureJson),
        CapturedAt = a.CreatedAt, TimeZone = "Europe/London", UtcOffsetMinutes = 0, Scripts = "shop.4f1c2a.js\nvendor.9b7e01.js",
        IpNetwork = "Sample Broadband", IpCountry = "GB",
    };

    /// <summary>A full-page screenshot or recording, in the media store as an upload would be (so the reset deletes it).</summary>
    private async Task AddMediaAsync(Annotation a, string kind, string file, string type, int width, int height, CancellationToken ct)
    {
        await using var content = OpenSample(file);
        var size = content.Length;
        var key = $"{a.Id}/{kind}-{Guid.CreateVersion7()}.{MediaFiles.Extension(type)}";
        await media.PutAsync(key, content, type, ct);

        db.StoredObjects.Add(new StoredObject
        {
            StorageKey = key, Kind = StoredObjectKinds.ForComment(kind), Size = size, ContentType = type,
            OrganizationId = a.OrganizationId, ProjectId = a.ProjectId, AnnotationId = a.Id, UploadedByUserId = a.AuthorUserId, CreatedAt = a.CreatedAt,
        });
        db.AnnotationMedia.Add(new AnnotationMedia
        {
            AnnotationId = a.Id, Kind = kind, ContentType = type, StorageKey = key, Size = size, Width = width, Height = height, CreatedAt = a.CreatedAt,
        });
    }
}

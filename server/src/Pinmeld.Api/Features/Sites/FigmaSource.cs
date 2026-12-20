using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Domain.Figma;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Sites;

/// <summary>A page of a site built from Figma: the frame it shows and the file it's in.</summary>
/// <param name="X">Where the frame is on its Figma page (left), for comments Figma places by page position.</param>
/// <param name="Y">Where the frame is on its Figma page (top).</param>
public sealed record FigmaScreen(string Path, string NodeId, string Name, double Width, double Height, double X = 0, double Y = 0)
{
    /// <summary>What links to the page: the start is the site's own address (<c>./</c>), so it's one page, not two.</summary>
    public string Href => Path == "index.html" ? "./" : Path;
}

/// <param name="Screens">The site's pages and the Figma frames they show; the first is index.html.</param>
/// <param name="SyncComments">The site's comments are kept in step with the Figma file's, both ways.</param>
/// <param name="Webhook">Figma tells Pinmeld about new comments straight away; without it, they're checked every minute.</param>
/// <param name="SyncError">Why the last sync didn't work; null when it did.</param>
/// <param name="CanSync">The site is in a product's space, which comments brought from Figma need.</param>
public sealed record FigmaSiteSourceResponse(
    string FileKey, string FileName, string FigmaUrl, string? StartNodeId, string? Version, DateTime ImportedAt, IReadOnlyList<FigmaScreen> Screens,
    bool SyncComments, bool Webhook, DateTime? CommentsSyncedAt, string? SyncError, bool CanSync);

/// <summary>The Figma file a hosted site was built from.</summary>
internal static class FigmaSource
{
    internal static async Task<FigmaSiteSourceResponse?> OfAsync(PinmeldDbContext db, Guid docId, CancellationToken ct)
    {
        if (await db.FigmaSiteSources.AsNoTracking().SingleOrDefaultAsync(s => s.DocId == docId, ct) is not { } source)
        {
            return null;
        }

        var inProduct = await db.Docs.AnyAsync(d => d.Id == docId && d.ProjectId != null, ct);
        return ToResponse(source, inProduct);
    }

    internal static List<FigmaScreen> Screens(FigmaSiteSource source) => JsonSerializer.Deserialize<List<FigmaScreen>>(source.Screens, JsonSerializerOptions.Web) ?? [];

    internal static FigmaSiteSourceResponse ToResponse(FigmaSiteSource s, bool inProduct) => new(
        s.FileKey, s.FileName, FigmaLinks.File(s.FileKey), s.StartNodeId, s.Version, s.ImportedAt, Screens(s),
        s.SyncComments, s.WebhookId is not null, s.CommentsSyncedAt, s.SyncError, inProduct);
}

using Microsoft.EntityFrameworkCore;
using Pinmeld.Domain.Figma;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Annotations;

/// <param name="FrameId">The linked frame, while it stays linked; its picture is at /api/figma/frames/{frameId}/image.</param>
/// <param name="FigmaUrl">The frame in Figma.</param>
/// <param name="FigmaCommentId">The comment in Figma it was posted as, if it was.</param>
public sealed record CommentDesignResponse(
    Guid? FrameId, string FileKey, string NodeId, string FrameName, string? Version, double X, double Y, string FigmaUrl, string? FigmaCommentId);

/// <summary>What a comment has to do with Figma: the design it was made against, and who wrote it there.</summary>
internal static class CommentDesigns
{
    /// <summary>The designs comments were made against, by comment.</summary>
    internal static async Task<Dictionary<Guid, CommentDesignResponse>> ForAsync(PinmeldDbContext db, IReadOnlyCollection<Guid> annotationIds, CancellationToken ct) =>
        annotationIds.Count == 0
            ? []
            : (await db.FigmaDesignRefs.AsNoTracking().Where(d => annotationIds.Contains(d.AnnotationId)).ToListAsync(ct))
                .ToDictionary(d => d.AnnotationId, ToResponse);

    /// <summary>
    /// Who wrote comments and replies brought from Figma by people with no Pinmeld account linked to theirs: their Figma name
    /// and picture, by comment or reply id. (In Pinmeld they belong to whoever built the site, who isn't who wrote them.)
    /// </summary>
    internal static async Task<Dictionary<Guid, AuthorSummary>> FigmaAuthorsAsync(PinmeldDbContext db, IReadOnlyCollection<Guid> annotationIds, CancellationToken ct)
    {
        if (annotationIds.Count == 0)
        {
            return [];
        }

        var rows = await db.FigmaComments.AsNoTracking()
            .Where(c => annotationIds.Contains(c.AnnotationId) && c.Origin == FigmaComment.FromFigma && c.AuthorName != null)
            .Select(c => new { c.AnnotationId, c.ReplyId, c.AuthorName, c.AuthorAvatarUrl }).ToListAsync(ct);
        var authors = new Dictionary<Guid, AuthorSummary>();
        foreach (var row in rows)
        {
            // An id that's no Pinmeld person's, so it's never taken for the reader's own.
            authors[row.ReplyId ?? row.AnnotationId] = new AuthorSummary(Guid.Empty, row.AuthorName!, row.AuthorAvatarUrl, $"{row.AuthorName} in Figma");
        }

        return authors;
    }

    internal static CommentDesignResponse ToResponse(FigmaDesignRef d) => new(
        d.FrameId, d.FileKey, d.NodeId, d.FrameName, d.Version, d.X, d.Y,
        FigmaLinks.Frame(d.FileKey, d.NodeId), d.FigmaCommentId);
}

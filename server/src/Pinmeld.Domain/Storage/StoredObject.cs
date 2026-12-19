namespace Pinmeld.Domain.Storage;

/// <summary>
/// A file in the media store (an S3 bucket or the media folder), with what it belongs to and how big it is, so administrators
/// can see what takes up space, cap it and free it. Written whenever a file is stored and removed when it's deleted. No foreign
/// keys: the row must outlive whatever it belonged to, or its file could never be found again to be deleted.
/// </summary>
public sealed class StoredObject
{
    public const int MaxKeyLength = 300;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    /// <summary>The key in the media store, e.g. <c>boards/{boardId:N}/{id}.png</c>.</summary>
    public required string StorageKey { get; init; }

    /// <summary>What it is (<see cref="StoredObjectKinds"/>).</summary>
    public required string Kind { get; set; }

    public long Size { get; set; }

    public string ContentType { get; set; } = "";

    /// <summary>Null only for <see cref="StoredObjectKinds.Unattached"/> files nothing could be found for.</summary>
    public Guid? OrganizationId { get; set; }

    public Guid? ProjectId { get; set; }

    /// <summary>For a board's picture: the board.</summary>
    public Guid? DocId { get; set; }

    /// <summary>For a comment's file: the comment.</summary>
    public Guid? AnnotationId { get; set; }

    public Guid? UploadedByUserId { get; set; }

    public DateTime CreatedAt { get; init; }
}

public static class StoredObjectKinds
{
    public const string CommentFullPage = "comment.fullpage";
    public const string CommentVideo = "comment.video";
    public const string CommentThumbnail = "comment.thumbnail";
    public const string BoardImage = "board.image";

    /// <summary>A picture in a doc's text (pasted, dropped or imported), at <c>/api/docs/{docId}/pictures/{id}</c>.</summary>
    public const string DocImage = "doc.image";

    /// <summary>A video in a doc's text (dropped in, or uploaded by an AI assistant), at <c>/api/docs/{docId}/videos/{id}</c>.</summary>
    public const string DocVideo = "doc.video";

    /// <summary>A full-page screenshot of a site map's page, taken by a run (see <c>SiteMapPage.ScreenshotKey</c>).</summary>
    public const string SiteMapScreenshot = "sitemap.screenshot";

    /// <summary>A Figma frame rendered for Pinmeld (see <c>FigmaFrame</c>). Rendered again from Figma when needed.</summary>
    public const string FigmaFrame = "figma.frame";

    /// <summary>A file of a hosted site's upload (see <c>HostedSite</c>).</summary>
    public const string SiteFile = "site.file";

    /// <summary>A file in the store that nothing refers to any more (left by an upload that failed half-way, or by older versions).</summary>
    public const string Unattached = "unattached";

    /// <summary>The kind for a comment's media kind (<c>fullpage</c>, <c>video</c>, <c>thumbnail</c>).</summary>
    public static string ForComment(string mediaKind) => mediaKind switch
    {
        "video" => CommentVideo,
        "thumbnail" => CommentThumbnail,
        _ => CommentFullPage,
    };
}

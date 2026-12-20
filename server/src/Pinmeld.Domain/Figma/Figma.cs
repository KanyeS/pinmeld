namespace Pinmeld.Domain.Figma;

/// <summary>
/// An organisation's link to Figma: the shared account Pinmeld reads files and renders frames with. Figma counts file reads
/// and renders per account, and View or Collab seats get only a handful a month, so renders go through one account with a
/// Full or Dev seat: a personal access token pasted here (<see cref="ProtectedToken"/>), else the connected Figma account of
/// <see cref="RenderUserId"/>. People still post comments to Figma as their own connected accounts. One per organisation,
/// used by every project in it (<see cref="AllProjects"/>) or by the ones chosen (<see cref="ProjectIds"/>).
/// </summary>
public sealed class FigmaConnection
{
    public const int MaxProjects = 500;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OrganizationId { get; init; }

    /// <summary>A Figma personal access token, encrypted. Null when renders go through <see cref="RenderUserId"/>'s account.</summary>
    public string? ProtectedToken { get; set; }

    /// <summary>The Figma account the token belongs to (its handle), as Figma gave it when the token was saved.</summary>
    public string? TokenLogin { get; set; }

    /// <summary>When the token stops working, as the Admin entered it (Figma doesn't say). Admins are warned before then.</summary>
    public DateTime? TokenExpiresAt { get; set; }

    /// <summary>Without a token: the person whose connected Figma account renders frames for everyone.</summary>
    public Guid? RenderUserId { get; set; }

    public bool AllProjects { get; set; } = true;

    /// <summary>The projects that can link Figma files, when not <see cref="AllProjects"/>.</summary>
    public IReadOnlyList<Guid> ProjectIds { get; set; } = [];

    public required Guid CreatedByUserId { get; init; }

    public DateTime CreatedAt { get; init; }

    public DateTime UpdatedAt { get; set; }

    public string? LastError { get; set; }

    public DateTime? LastErrorAt { get; set; }

    public bool Covers(Guid projectId) => AllProjects || ProjectIds.Contains(projectId);
}

/// <summary>
/// A Figma file linked to a project, optionally to one of its product features (so the feature's pages are compared with the
/// file's frames). Only the frames chosen (<see cref="FigmaFrame"/>) are rendered and shown.
/// </summary>
public sealed class FigmaFileLink
{
    public const int MaxKeyLength = 64;
    public const int MaxNameLength = 200;
    public const int MaxFrames = 100;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OrganizationId { get; init; }

    public required Guid ProjectId { get; init; }

    public Guid? FeatureId { get; set; }

    /// <summary>The file's key, from its address (<c>figma.com/design/&lt;key&gt;/…</c>).</summary>
    public required string FileKey { get; init; }

    /// <summary>The file's name in Figma, kept up to date when it's checked.</summary>
    public required string Name { get; set; }

    /// <summary>The file's version when it was last checked; frames rendered at another version are rendered again.</summary>
    public string? Version { get; set; }

    /// <summary>When the file last changed in Figma.</summary>
    public DateTime? LastModified { get; set; }

    public required Guid CreatedByUserId { get; init; }

    public DateTime CreatedAt { get; init; }

    public DateTime? CheckedAt { get; set; }

    public string? LastError { get; set; }

    public List<FigmaFrame> Frames { get; init; } = [];
}

/// <summary>A frame of a linked Figma file, chosen to be shown in Pinmeld, with its rendered picture.</summary>
public sealed class FigmaFrame
{
    public const int MaxNodeIdLength = 64;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid FileLinkId { get; init; }

    /// <summary>The frame's node id in the file, such as <c>12:34</c>.</summary>
    public required string NodeId { get; init; }

    public required string Name { get; set; }

    /// <summary>The frame's size in Figma, in its own pixels.</summary>
    public double Width { get; set; }

    public double Height { get; set; }

    /// <summary>
    /// The page addresses the frame is a design for, with <c>*</c> for any run of characters (as a feature's patterns are).
    /// Empty: those of the file link's feature, if it has one.
    /// </summary>
    public IReadOnlyList<string> PagePatterns { get; set; } = [];

    /// <summary>The order frames are listed in.</summary>
    public int Position { get; set; }

    /// <summary>Where the rendered picture is in the media store; null until it has been rendered.</summary>
    public string? ImageKey { get; set; }

    /// <summary>The file version the picture was rendered at.</summary>
    public string? RenderedVersion { get; set; }

    public DateTime? RenderedAt { get; set; }
}

/// <summary>
/// The design a page comment was made against: the extension's design view was showing this frame over the page, and the
/// comment's point fell at (<see cref="X"/>, <see cref="Y"/>) in the frame's own pixels. What the frame was is copied, so
/// the comment still says what it was compared with once the frame is unlinked.
/// </summary>
public sealed class FigmaDesignRef
{
    public required Guid AnnotationId { get; init; }

    /// <summary>The linked frame, while it stays linked.</summary>
    public Guid? FrameId { get; set; }

    public required string FileKey { get; init; }

    public required string NodeId { get; init; }

    public required string FrameName { get; init; }

    /// <summary>The file's version the comparison was made with.</summary>
    public string? Version { get; init; }

    public double X { get; init; }

    public double Y { get; init; }

    /// <summary>The Figma comment it was posted as, when the file link posts design comments to Figma.</summary>
    public string? FigmaCommentId { get; set; }

    public DateTime CreatedAt { get; init; }
}

/// <summary>
/// A hosted site built from a Figma file's prototype: one page per top-level frame of a Figma page, with the prototype's
/// links as real links. Kept so the site can be built again from the file, and so a site page's comments know their frame.
/// </summary>
public sealed class FigmaSiteSource
{
    /// <summary>The site's doc.</summary>
    public required Guid DocId { get; init; }

    public required Guid OrganizationId { get; init; }

    public required string FileKey { get; set; }

    public required string FileName { get; set; }

    /// <summary>The frame the site starts at (its index.html), as asked for; null to use the prototype's own starting point.</summary>
    public string? StartNodeId { get; set; }

    /// <summary>The file's version the site was last built from.</summary>
    public string? Version { get; set; }

    /// <summary>The site's pages and the frames they show, as JSON (<c>[{"path":"index.html","nodeId":"1:2","name":"Cart"}]</c>).</summary>
    public string Screens { get; set; } = "[]";

    public required Guid ImportedByUserId { get; set; }

    public DateTime ImportedAt { get; set; }

    /// <summary>Where the site's pages are served (<c>https://pinmeld.example</c>), for the addresses of comments brought from Figma.</summary>
    public string? SiteOrigin { get; set; }

    /// <summary>
    /// The site's comments are kept in step with the Figma file's: comments in Figma show on the site's pages, and comments
    /// made on the site (since <see cref="SyncSince"/>) are posted to Figma, with their replies, both ways.
    /// </summary>
    public bool SyncComments { get; set; }

    public DateTime? SyncSince { get; set; }

    public DateTime? CommentsSyncedAt { get; set; }

    /// <summary>Why the last sync didn't work; null when it did.</summary>
    public string? SyncError { get; set; }

    /// <summary>Figma's webhook telling Pinmeld about new comments, when it could be registered; without it, comments are checked every minute.</summary>
    public string? WebhookId { get; set; }

    /// <summary>The webhook's passcode, encrypted: Figma sends it with each event, which proves the event came from Figma.</summary>
    public string? ProtectedWebhookPasscode { get; set; }
}

/// <summary>
/// A comment or reply kept in step between a site built from Figma (<see cref="DocId"/>) and its Figma file: the Pinmeld
/// comment (or reply) and the Figma comment are the same thing. Its id is how a comment already brought over is known, so
/// nothing is copied twice, including comments Pinmeld itself posted to Figma.
/// </summary>
public sealed class FigmaComment
{
    public const string FromFigma = "figma";
    public const string FromPinmeld = "pinmeld";

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid DocId { get; init; }

    public required Guid OrganizationId { get; init; }

    /// <summary>Figma's id for the comment.</summary>
    public required string FigmaId { get; init; }

    /// <summary>The Pinmeld comment, or the comment the reply is in.</summary>
    public required Guid AnnotationId { get; init; }

    /// <summary>The Pinmeld reply; null for a comment.</summary>
    public Guid? ReplyId { get; init; }

    /// <summary>Where it was first written: <see cref="FromFigma"/> or <see cref="FromPinmeld"/>.</summary>
    public required string Origin { get; init; }

    /// <summary>From Figma, by someone without a Pinmeld account linked to theirs: their Figma name and picture, shown as its author.</summary>
    public string? AuthorName { get; init; }

    public string? AuthorAvatarUrl { get; init; }

    /// <summary>From Pinmeld: whose connected Figma account posted it; null when it went through the organisation's shared token.</summary>
    public Guid? PostedWithUserId { get; init; }

    /// <summary>Resolving it in Pinmeld was told to Figma (Figma's API can't resolve comments, so it's said in a reply).</summary>
    public bool ResolvedNoted { get; set; }

    /// <summary>Deleted on one side and dealt with on the other.</summary>
    public bool Deleted { get; set; }

    public DateTime CreatedAt { get; init; }
}

/// <summary>Where files and frames are in Figma itself.</summary>
public static class FigmaLinks
{
    public static string File(string fileKey) => $"https://www.figma.com/design/{fileKey}";

    public static string Frame(string fileKey, string nodeId) => $"{File(fileKey)}?node-id={Uri.EscapeDataString(nodeId.Replace(':', '-'))}";
}

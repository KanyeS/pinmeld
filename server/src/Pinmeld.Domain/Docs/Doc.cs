namespace Pinmeld.Domain.Docs;

/// <summary>
/// A markdown note in an organisation's knowledge base, in its General space (<see cref="ProjectId"/> null: everyone in the
/// organisation) or in a product's space (people with access to that product). Commenters and above edit it.
/// <para>The text is co-edited live as a Yjs document. The server never interprets Yjs: it stores the merged
/// <see cref="State"/> and the plain <see cref="Content"/> that editors send in snapshots, plus the updates made since
/// (<see cref="DocUpdate"/>). <see cref="Content"/> is what search, links, tags and history use.</para>
/// </summary>
public sealed class Doc
{
    public const int MaxTitleLength = 200;
    public const int MaxFolderLength = 500;
    public const int MaxContentLength = 1_000_000;
    public const int MaxIconLength = 64;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OrganizationId { get; init; }

    /// <summary>The product whose space it's in, or null for the organisation's General space. Paths are unique per space.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>For a doc in a product's space: the feature of that product it's about, or null.</summary>
    public Guid? FeatureId { get; set; }

    /// <summary>What it is: a markdown doc or a board (<see cref="DocKinds"/>). A board's Yjs document holds cards and arrows
    /// instead of text, and its <see cref="Content"/> is a markdown summary its editors write (the docs on it as links, and its notes'
    /// text), so links, backlinks and search work for boards too.</summary>
    public string Kind { get; init; } = DocKinds.Doc;

    /// <summary>Folder path, e.g. <c>Research/Interviews</c>; empty for the top level.</summary>
    public string Folder { get; private set; } = "";

    public string Title { get; private set; } = "";

    /// <summary>Lowercase <c>folder/title</c>, unique per space (<see cref="ProjectId"/>) among docs that aren't deleted.</summary>
    public string PathKey { get; private set; } = "";

    /// <summary>Lowercase title, for resolving <c>[[Title]]</c> links.</summary>
    public string TitleKey { get; private set; } = "";

    /// <summary>The markdown as of the last snapshot.</summary>
    public string Content { get; set; } = "";

    /// <summary>The Yjs document as of the last snapshot (an encoded state update); null for a new, empty doc.</summary>
    public byte[]? State { get; set; }

    /// <summary>The last <see cref="DocUpdate.Seq"/> included in <see cref="State"/>.</summary>
    public long SnapshotSeq { get; set; }

    /// <summary>The last <see cref="DocUpdate.Seq"/> given out. Updates are numbered 1, 2, 3… per doc with no gaps, so an
    /// editor knows it has every update up to a number before it sends a snapshot that replaces them.</summary>
    public long LastSeq { get; set; }

    public required Guid CreatedByUserId { get; init; }

    public DateTime CreatedAt { get; init; }

    public Guid UpdatedByUserId { get; set; }

    public DateTime UpdatedAt { get; set; }

    /// <summary>Goes up on every rename, move, delete or saved edit. Rename and move send it back to detect conflicts.</summary>
    public int Version { get; set; } = 1;

    public DateTime? DeletedAt { get; set; }

    /// <summary>When the last <see cref="DocRevision"/> for an edit was written, so editing adds at most one every few minutes.</summary>
    public DateTime? LastRevisionAt { get; set; }

    /// <summary>A Lucide icon name (e.g. <c>book-open</c>) to show for the doc in the graph and lists; null for the default.</summary>
    public string? Icon { get; set; }

    /// <summary>The colour for the doc's icon, <c>#rrggbb</c>; null for the theme's.</summary>
    public string? Color { get; set; }

    /// <summary>
    /// Locked: only Managers and above in its own space (product Managers, organisation Admins and Owners) can edit, rename,
    /// move, delete or share it, or unlock it. Everyone else who can open it only reads it, whatever their role.
    /// </summary>
    public bool IsLocked { get; set; }

    /// <summary>
    /// A template: offered under "From template" when adding a doc, and copied (text, icon and colour) into a new doc
    /// each time. Only markdown docs and boards can be templates (<see cref="DocKinds.CanCopy"/>).
    /// </summary>
    public bool IsTemplate { get; set; }

    public void Place(string folder, string title)
    {
        Folder = folder;
        Title = title;
        PathKey = DocPaths.Key(folder, title);
        TitleKey = title.ToLowerInvariant();
    }
}

/// <summary>A folder, so empty folders can exist. Folders that contain docs exist whether or not they have a row.</summary>
public sealed class DocFolder
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OrganizationId { get; init; }

    /// <summary>The product whose space it's in, or null for General.</summary>
    public Guid? ProjectId { get; init; }

    public required string Path { get; set; }

    public required string PathKey { get; set; }
}

/// <summary>A Yjs update made since the doc's last snapshot. Deleted once a snapshot includes it.</summary>
public sealed class DocUpdate
{
    public required Guid DocId { get; init; }

    /// <summary>1, 2, 3… within the doc (see <see cref="Doc.LastSeq"/>).</summary>
    public required long Seq { get; init; }

    public required byte[] Bytes { get; init; }

    public required Guid UserId { get; init; }

    public DateTime At { get; init; }
}

public static class DocKinds
{
    public const string Doc = "doc";
    public const string Board = "board";

    /// <summary>A Jira-style board of tasks in columns (<see cref="KanbanBoard"/>).</summary>
    public const string Kanban = "kanban";

    /// <summary>A built prototype site, uploaded as a zip and served sandboxed for comments (<see cref="HostedSite"/>).</summary>
    public const string Site = "site";

    /// <summary>The pages of a site reachable by its links, found by the extension (<see cref="Pinmeld.Domain.Docs.SiteMap"/>).</summary>
    public const string SiteMap = "sitemap";

    public static bool IsValid(string? kind) => kind is Doc or Board or Kanban or Site or SiteMap;

    /// <summary>Kinds whose <see cref="Doc.Content"/> is written by the server, not typed: there's no text to edit live.</summary>
    public static bool HasNoText(string? kind) => kind is Site or SiteMap;

    /// <summary>Kinds whose Yjs document holds maps, not text: any edit is a change, and history keeps the whole state.</summary>
    public static bool HasCards(string? kind) => kind is Board or Kanban;

    /// <summary>Kinds that can be duplicated and made templates: all they are is their Yjs document (and a board's pictures).
    /// A kanban's tasks and a site's files live elsewhere.</summary>
    public static bool CanCopy(string? kind) => kind is Doc or Board;
}

public static class DocActions
{
    public const string Created = "created";
    public const string Edited = "edited";
    public const string Renamed = "renamed";
    public const string Moved = "moved";
    public const string Deleted = "deleted";
    public const string Restored = "restored";
}

/// <summary>History: the doc's title, folder and text after a change, and who made it.</summary>
public sealed class DocRevision
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid DocId { get; init; }

    public required Guid OrganizationId { get; init; }

    public required int Version { get; init; }

    public required string Action { get; init; }

    public required Guid ActorUserId { get; init; }

    public DateTime OccurredAt { get; init; }

    public required string Folder { get; init; }

    public required string Title { get; init; }

    public required string Content { get; init; }

    /// <summary>For a board: its whole Yjs document at this point (cards, arrows, notes), so it can be shown and restored.
    /// Null for docs, whose <see cref="Content"/> is all there is.</summary>
    public byte[]? State { get; init; }

    /// <summary>For a doc created as a copy (duplicated, or from a template): the doc it was copied from. Not a foreign key:
    /// history outlives the original.</summary>
    public Guid? CopiedFromDocId { get; init; }

    /// <summary>That doc's title when it was copied, so history can name it even after it's renamed or deleted.</summary>
    public string? CopiedFromTitle { get; init; }

    /// <summary>Whether that doc was a template (<see cref="Doc.IsTemplate"/>) when it was copied, rather than duplicated.</summary>
    public bool FromTemplate { get; init; }

    /// <summary>The revision that records <paramref name="doc"/> as it is now, after <paramref name="action"/>.</summary>
    /// <param name="copiedFrom">For a doc created as a copy: the doc it was copied from (duplicated, or a template).</param>
    public static DocRevision Of(Doc doc, string action, Guid actorUserId, DateTime now, Doc? copiedFrom = null) => new()
    {
        DocId = doc.Id, OrganizationId = doc.OrganizationId, Version = doc.Version, Action = action, ActorUserId = actorUserId,
        OccurredAt = now, Folder = doc.Folder, Title = doc.Title, Content = doc.Content,
        State = DocKinds.HasCards(doc.Kind) ? doc.State : null,
        CopiedFromDocId = copiedFrom?.Id, CopiedFromTitle = copiedFrom?.Title, FromTemplate = copiedFrom?.IsTemplate ?? false,
    };
}

/// <summary>
/// A link found in a doc or a comment: to a doc (<c>[[Title]]</c>) or to a comment (<c>[[comment:id]]</c>). Rebuilt
/// whenever the source changes. Links to docs that don't exist yet keep <see cref="TargetKey"/> and are resolved when such a
/// doc is created. Backlinks, the graph and "mentioned in" all read this table.
/// </summary>
public sealed class DocLink
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OrganizationId { get; init; }

    public Guid? SourceDocId { get; init; }

    public Guid? SourceAnnotationId { get; init; }

    public Guid? TargetDocId { get; set; }

    public Guid? TargetAnnotationId { get; init; }

    /// <summary>For doc links: the lowercase target as written, <c>title</c> or <c>folder/title</c>.</summary>
    public string TargetKey { get; init; } = "";

    /// <summary>The target as written, for showing unresolved links.</summary>
    public string Text { get; init; } = "";
}

/// <summary>A <c>#tag</c> in a doc, lowercase.</summary>
public sealed class DocTag
{
    public required Guid DocId { get; init; }

    public required string Tag { get; init; }

    public required Guid OrganizationId { get; init; }
}

/// <summary>
/// How a <c>#tag</c> looks, across the organisation: an optional icon and colour. Tags themselves live in docs' text
/// (<see cref="DocTag"/>); this only styles them, and no row means the defaults.
/// </summary>
public sealed class DocTagStyle
{
    public const int MaxTagLength = 100;

    public required Guid OrganizationId { get; init; }

    /// <summary>The tag, lowercase and without the <c>#</c>.</summary>
    public required string Tag { get; init; }

    public string? Icon { get; set; }

    public string? Color { get; set; }
}

/// <summary>Rules for a doc's icon and colour. Any well-formed name is accepted: the icon set lives in the browser.</summary>
public static partial class DocAppearance
{
    /// <summary>Lowercase words joined by dashes, like Lucide's names (<c>file-text</c>, <c>bar-chart-3</c>). Null or blank clears it.</summary>
    public static string? NormalizeIcon(string? icon, out string? error)
    {
        var trimmed = icon?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(trimmed))
        {
            error = null;
            return null;
        }

        error = trimmed.Length > Doc.MaxIconLength || !IconName().IsMatch(trimmed) ? "That isn't an icon name." : null;
        return error is null ? trimmed : null;
    }

    /// <summary>A <c>#rrggbb</c> colour, stored lowercase. Null or blank clears it.</summary>
    public static string? NormalizeColor(string? color, out string? error)
    {
        var trimmed = color?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(trimmed))
        {
            error = null;
            return null;
        }

        error = HexColor().IsMatch(trimmed) ? null : "Colours are written as #rrggbb.";
        return error is null ? trimmed : null;
    }

    /// <summary>A tag as <c>#tag</c> extraction finds it (letters, digits, _ / -, not only digits and symbols), lowercase, without the <c>#</c>.</summary>
    public static string? NormalizeTag(string? tag, out string? error)
    {
        var trimmed = (tag ?? "").Trim().TrimStart('#').TrimEnd('/').ToLowerInvariant();
        error = trimmed.Length == 0 || trimmed.Length > DocTagStyle.MaxTagLength || !TagName().IsMatch(trimmed) || !HasLetter().IsMatch(trimmed)
            ? "That isn't a tag." : null;
        return error is null ? trimmed : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[\p{L}\p{N}_/-]+$")]
    private static partial System.Text.RegularExpressions.Regex TagName();

    [System.Text.RegularExpressions.GeneratedRegex(@"[\p{L}_]")]
    private static partial System.Text.RegularExpressions.Regex HasLetter();

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial System.Text.RegularExpressions.Regex IconName();

    [System.Text.RegularExpressions.GeneratedRegex("^#[0-9a-f]{6}$")]
    private static partial System.Text.RegularExpressions.Regex HexColor();
}

/// <summary>Rules for folder paths and titles.</summary>
public static class DocPaths
{
    public static string Key(string folder, string title) => (folder.Length > 0 ? folder + "/" + title : title).ToLowerInvariant();

    /// <summary>Trims and checks a title. Titles can't contain characters that would break links or paths.</summary>
    public static string? NormalizeTitle(string? title, out string? error)
    {
        var trimmed = (title ?? "").Trim();
        error = trimmed.Length == 0 ? "A title is required."
            : trimmed.Length > Doc.MaxTitleLength ? $"Titles can be at most {Doc.MaxTitleLength} characters."
            : trimmed.IndexOfAny(['[', ']', '|', '#', '/', '\\', '^']) >= 0 ? "Titles can't contain [ ] | # / \\ or ^."
            : trimmed.Any(char.IsControl) ? "Titles can't contain control characters."
            : null;
        return error is null ? trimmed : null;
    }

    /// <summary>Normalises <c>" a / b/ "</c> to <c>a/b</c>. Empty means the top level.</summary>
    public static string? NormalizeFolder(string? folder, out string? error)
    {
        var parts = (folder ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var joined = string.Join('/', parts);
        error = joined.Length > Doc.MaxFolderLength ? $"Folder paths can be at most {Doc.MaxFolderLength} characters."
            : parts.Any(p => p.IndexOfAny(['[', ']', '|', '#', '\\', '^']) >= 0 || p is "." or ".." || p.Any(char.IsControl))
                ? "Folder names can't contain [ ] | # \\ or ^."
            : null;
        return error is null ? joined : null;
    }

    /// <summary>True if <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    public static bool IsWithin(string path, string folder) =>
        folder.Length == 0 || path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
}

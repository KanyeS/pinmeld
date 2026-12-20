using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Docs;

/// <summary>Copies a doc into a new one: duplicating it, or starting a doc from a template.</summary>
/// <param name="Title">The new doc's title. Left out: the original's, with "(copy)" after it for a doc that isn't a template.
/// A number is added after it if another doc there already has it.</param>
/// <param name="Folder">The folder to put it in; empty for the top level.</param>
/// <param name="ProjectId">The product whose space it goes in, or null for General.</param>
public sealed record CopyDocRequest(string? Title, string? Folder, Guid? ProjectId);

/// <summary>Makes a doc a template, or an ordinary doc again.</summary>
public sealed record DocTemplateRequest(bool IsTemplate);

/// <summary>
/// Duplicating docs and templates. A copy is a new doc with the original's text (as it is now, live edits included), icon and
/// colour, and its pictures and videos too (a board's, or those in a doc's text, which then point at the copy's own). It starts with its own history, unlocked and not a template.
/// </summary>
internal static class DocCopyEndpoints
{
    public static void Map(RouteGroupBuilder docs)
    {
        docs.MapPost("/{docId:guid}/copy", CopyAsync).Produces<DocSummaryResponse>(StatusCodes.Status201Created)
            .WithSummary("Copy a doc or board into a new one in a space you can add to: to duplicate it, or to start a doc from a template");
        docs.MapPut("/{docId:guid}/template", SetTemplateAsync).Produces<DocResponse>()
            .WithSummary("Make a doc or board a template, or an ordinary one again (Commenter and above in its own organisation)");
    }

    internal static async Task<IResult> CopyAsync(
        Guid docId, CopyDocRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, DocEditBuffer edits,
        IMediaStore store, Storage.StorageMeter meter, FeatureSwitches features, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        // Live edits are saved first, so the copy has every word typed so far.
        await edits.FlushAsync(ct);
        var source = await db.Docs.AsNoTracking().SingleAsync(d => d.Id == docId, ct);
        if (!DocKinds.CanCopy(source.Kind))
        {
            return Invalid("docId", "Only docs and boards can be copied.");
        }

        if (source.Kind == DocKinds.Board && !await features.IsEnabledAsync(Feature.Boards, ct))
        {
            return FeatureSwitchExtensions.TurnedOff(Feature.Boards);
        }

        // Into the doc's own organisation, in a space there the caller can add docs to.
        var target = await access.CheckSpaceAsync(source.OrganizationId.AsOrganization(), request.ProjectId.AsProduct(), Permission.Comment, ct);
        if (!target.IsAllowed)
        {
            return target.Denied!;
        }

        var folder = DocPaths.NormalizeFolder(request.Folder, out var folderError);
        if (folder is null)
        {
            return Invalid("folder", folderError!);
        }

        var wanted = string.IsNullOrWhiteSpace(request.Title)
            ? source.IsTemplate ? source.Title : CopyTitle(source.Title)
            : request.Title;
        var title = DocPaths.NormalizeTitle(wanted, out var titleError);
        if (title is null)
        {
            return Invalid("title", titleError!);
        }

        title = await FreeTitleAsync(db, source.OrganizationId, request.ProjectId, folder, title, ct);

        string[] fileKinds = source.Kind switch
        {
            DocKinds.Board => [StoredObjectKinds.BoardImage],
            DocKinds.Doc => [StoredObjectKinds.DocImage, StoredObjectKinds.DocVideo],
            _ => [],
        };
        var pictures = fileKinds.Length == 0
            ? []
            : await db.StoredObjects.AsNoTracking().Where(o => o.DocId == source.Id && fileKinds.Contains(o.Kind)).ToListAsync(ct);
        if (pictures.Count > 0 && await meter.RefusalAsync(source.OrganizationId, pictures.Sum(p => p.Size), ct) is { } full)
        {
            return StorageMeter.Full(full);
        }

        var updates = await db.DocUpdates.AsNoTracking().Where(u => u.DocId == source.Id && u.Seq > source.SnapshotSeq).OrderBy(u => u.Seq)
            .Select(u => u.Bytes).ToListAsync(ct);
        var copyId = Guid.CreateVersion7();
        // A doc's pictures and videos are addressed under it: the copy's text points at the copy's own.
        var repoint = pictures.Count > 0 && source.Kind == DocKinds.Doc
            ? new (string From, string To)[]
            {
                (DocPictureEndpoints.UrlPrefix(source.Id), DocPictureEndpoints.UrlPrefix(copyId)),
                (DocVideoEndpoints.UrlPrefix(source.Id), DocVideoEndpoints.UrlPrefix(copyId)),
            }
            : [];
        var (state, text) = Merged(source.State, updates, source.Kind == DocKinds.Doc, repoint);

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var copy = new Doc
        {
            Id = copyId, OrganizationId = source.OrganizationId, ProjectId = request.ProjectId,
            FeatureId = request.ProjectId == source.ProjectId ? source.FeatureId : null,
            Kind = source.Kind, CreatedByUserId = userId, CreatedAt = now, UpdatedByUserId = userId, UpdatedAt = now,
            Icon = source.Icon, Color = source.Color, State = state,
            // A board's markdown is the summary its editors last wrote; a doc's is its text.
            Content = source.Kind == DocKinds.Doc ? text : source.Content,
        };
        copy.Place(folder, title);

        // A board's pictures are kept under the board, so the copy gets its own of each, with the same names its cards use.
        long copied = 0;
        foreach (var picture in pictures)
        {
            var mediaId = picture.StorageKey[(picture.StorageKey.LastIndexOf('/') + 1)..];
            await using var file = await store.GetAsync(picture.StorageKey, null, null, ct);
            if (file is null)
            {
                continue;
            }

            // Through a temporary file: a video can be too big to hold in memory.
            await using var buffer = DocVideoEndpoints.TempFile();
            await file.Content.CopyToAsync(buffer, ct);
            buffer.Position = 0;
            var size = buffer.Length;
            var key = picture.Kind switch
            {
                StoredObjectKinds.DocImage => DocPictureEndpoints.Key(copy.Id, mediaId),
                StoredObjectKinds.DocVideo => DocVideoEndpoints.Key(copy.Id, mediaId),
                _ => BoardEndpoints.MediaKey(copy.Id, mediaId),
            };
            await store.PutAsync(key, buffer, picture.ContentType, ct);
            db.StoredObjects.Add(new StoredObject
            {
                StorageKey = key, Kind = picture.Kind, Size = size, ContentType = picture.ContentType,
                OrganizationId = copy.OrganizationId, DocId = copy.Id, UploadedByUserId = userId, CreatedAt = now,
            });
            copied += size;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Docs.Add(copy);
        // History says where it came from: "created from template X", or "created as a copy of X".
        db.DocRevisions.Add(DocRevision.Of(copy, DocActions.Created, userId, now, source));
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(copy, ct);
        await indexer.RelinkAsync(copy.OrganizationId, [copy.PathKey, copy.TitleKey], ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (copied > 0)
        {
            meter.Added(copy.OrganizationId, copied);
        }

        var tags = await db.DocTags.AsNoTracking().Where(t => t.DocId == copy.Id).Select(t => t.Tag).OrderBy(t => t).ToListAsync(ct);
        return TypedResults.Created($"/api/docs/{copy.Id}", new DocSummaryResponse(
            copy.Id, copy.Folder, copy.Title, copy.UpdatedAt, tags, copy.Icon, copy.Color, copy.Kind, copy.ProjectId, copy.FeatureId));
    }

    internal static async Task<IResult> SetTemplateAsync(
        Guid docId, DocTemplateRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var doc = await db.Docs.SingleOrDefaultAsync(d => d.Id == docId && d.DeletedAt == null, ct);
        if (doc is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckDocHomeAsync(doc.Id.AsDoc(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (request.IsTemplate && !DocKinds.CanCopy(doc.Kind))
        {
            return Invalid("isTemplate", "Only docs and boards can be templates.");
        }

        // Only this column: the doc's text and version are left alone.
        await db.Docs.Where(d => d.Id == doc.Id).ExecuteUpdateAsync(u => u.SetProperty(d => d.IsTemplate, request.IsTemplate), ct);
        doc.IsTemplate = request.IsTemplate;
        return TypedResults.Ok(await DocEndpoints.ResponseAsync(doc, check.Access!, currentUser, db, ct));
    }

    /// <summary>"Title (copy)", shortened to fit the longest title.</summary>
    internal static string CopyTitle(string title)
    {
        const string suffix = " (copy)";
        return (title.Length + suffix.Length > Doc.MaxTitleLength ? title[..(Doc.MaxTitleLength - suffix.Length)].TrimEnd() : title) + suffix;
    }

    /// <summary><paramref name="title"/>, or with " 2", " 3"… after it if a doc in that folder of that space already has it.</summary>
    private static async Task<string> FreeTitleAsync(PinmeldDbContext db, Guid orgId, Guid? projectId, string folder, string title, CancellationToken ct)
    {
        var candidate = title;
        for (var n = 2; await DocEndpoints.PathTakenAsync(db, orgId, projectId, DocPaths.Key(folder, candidate), null, ct); n++)
        {
            var number = $" {n}";
            candidate = (title.Length + number.Length > Doc.MaxTitleLength ? title[..(Doc.MaxTitleLength - number.Length)].TrimEnd() : title) + number;
        }

        return candidate;
    }

    /// <summary>The doc's snapshot and the updates after it, as one Yjs state for a new doc, and (for a doc) its text.</summary>
    private static (byte[]? State, string Text) Merged(byte[]? state, IReadOnlyList<byte[]> updates, bool hasText, IReadOnlyList<(string From, string To)> repoint)
    {
        if (state is null && updates.Count == 0)
        {
            return (null, "");
        }

        using var ydoc = DocText.Load(state, updates);
        if (hasText)
        {
            foreach (var (from, to) in repoint)
            {
                Repoint(ydoc, from, to);
            }
        }

        var text = hasText ? DocText.TextOf(ydoc) : "";
        using var read = ydoc.ReadTransaction();
        using var empty = new YDotNet.Document.Doc();
        byte[] nothing;
        using (var emptyRead = empty.ReadTransaction())
        {
            nothing = emptyRead.StateVectorV1();
        }

        return (read.StateDiffV1(nothing), text);
    }

    /// <summary>Every <paramref name="from"/> in the text becomes <paramref name="to"/>, last first so earlier offsets stay put.</summary>
    internal static void Repoint(YDotNet.Document.Doc ydoc, string from, string to)
    {
        var text = DocText.TextOf(ydoc);
        var at = new List<int>();
        for (var i = text.IndexOf(from, StringComparison.Ordinal); i >= 0; i = text.IndexOf(from, i + from.Length, StringComparison.Ordinal))
        {
            at.Add(i);
        }

        if (at.Count == 0)
        {
            return;
        }

        var content = ydoc.Text("content");
        using var write = ydoc.WriteTransaction();
        foreach (var i in Enumerable.Reverse(at))
        {
            content.RemoveRange(write, (uint)i, (uint)from.Length);
            content.Insert(write, (uint)i, to);
        }

        write.Commit();
    }

    private static IResult Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Figma;
using Pinmeld.Domain.Issues;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Figma;

/// <summary>
/// Keeps a site built from Figma and its Figma file's comments in step (see <see cref="FigmaComment"/>), one site at a time:
/// <list type="bullet">
/// <item>Figma → Pinmeld: new comments become comments on the site page of their frame, "via Figma"; replies become replies.
/// A comment resolved in Figma is resolved in Pinmeld.</item>
/// <item>Pinmeld → Figma: comments made on the site's pages (since sync was turned on) and replies to synced comments are
/// posted to Figma, as their author's own connected Figma account, else through the organisation's account with their name.
/// Figma's API can't resolve comments, so resolving one in Pinmeld adds a reply saying so. Deleting one in Pinmeld deletes
/// it in Figma when Pinmeld posted it (Figma lets only the account that wrote a comment delete it).</item>
/// </list>
/// What was brought over is remembered by Figma's ids, so nothing is copied twice and Pinmeld's own posts never come back.
/// </summary>
internal sealed partial class FigmaCommentSync(
    PinmeldDbContext db, FigmaService figma, FigmaClient client, NotificationService notifications, DocIndexer indexer, TimeProvider clock)
{
    /// <summary>In one sync, at most this many comments are brought over each way; the rest wait for the next.</summary>
    private const int MaxPerRun = 200;

    public const string Via = "Figma";

    private static readonly string[] FramePath = ["main.frame"];

    /// <summary>Brings the site's comments and its Figma file's into step. Returns how many things changed.</summary>
    public async Task<int> SyncAsync(FigmaSiteSource source, CancellationToken ct)
    {
        var doc = await db.Docs.AsNoTracking().Where(d => d.Id == source.DocId && d.DeletedAt == null).Select(d => new { d.ProjectId }).SingleOrDefaultAsync(ct);
        var slug = await db.HostedSites.AsNoTracking().Where(s => s.DocId == source.DocId).Select(s => s.Slug).SingleOrDefaultAsync(ct);
        if (doc is null || slug is null)
        {
            return 0;
        }

        if (doc.ProjectId is not { } projectId)
        {
            source.SyncError = "Comments are kept in step only for sites in a product's space: move the site into a product.";
            await db.SaveChangesAsync(ct);
            return 0;
        }

        var screens = FigmaSource.Screens(source);
        if (screens.Count == 0)
        {
            return 0;
        }

        var shared = await figma.RenderAuthAsync(source.OrganizationId, source.ImportedByUserId, ct);
        var comments = await figma.WithAsync(shared, a => client.CommentsAsync(a, source.FileKey, ct), ct);
        var links = await db.FigmaComments.Where(c => c.DocId == source.DocId).ToListAsync(ct);
        var changed = await InboundAsync(source, projectId, slug, screens, comments, links, ct);
        changed += await OutboundAsync(source, slug, screens, comments, links, ct);
        source.CommentsSyncedAt = clock.GetUtcNow().UtcDateTime;
        source.SyncError = null;
        await db.SaveChangesAsync(ct);
        return changed;
    }

    /* ------------------------------------------------------------------ Figma → Pinmeld */

    private async Task<int> InboundAsync(
        FigmaSiteSource source, Guid projectId, string slug, List<FigmaScreen> screens, IReadOnlyList<FigmaCommentInfo> comments, List<FigmaComment> links,
        CancellationToken ct)
    {
        var changed = 0;
        var known = links.ToDictionary(l => l.FigmaId, StringComparer.Ordinal);
        var people = await PeopleAsync(source.OrganizationId, comments.Select(c => c.UserId), ct);
        var features = await db.ProductFeatures.AsNoTracking().Where(f => f.ProjectId == projectId).ToListAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;

        foreach (var comment in comments.Where(c => c.ParentId is null))
        {
            if (known.TryGetValue(comment.Id, out var link))
            {
                // Resolved in Figma: resolved here too (it's never reopened from Figma, which can't say so).
                if (comment.ResolvedAt is not null && await db.Annotations.SingleOrDefaultAsync(a => a.Id == link.AnnotationId, ct) is
                    { Status: AnnotationStatus.Open, DeletedAt: null } open)
                {
                    var actor = people.GetValueOrDefault(comment.UserId) ?? source.ImportedByUserId;
                    open.Status = AnnotationStatus.Resolved;
                    open.ResolvedAt = comment.ResolvedAt;
                    open.ResolvedByUserId = actor;
                    open.Version++;
                    open.UpdatedAt = now;
                    link.ResolvedNoted = true; // it was Figma's doing: nothing to say back
                    db.AnnotationRevisions.Add(AnnotationRevision.Of(open, AnnotationActions.Resolved, actor, now));
                    await db.SaveChangesAsync(ct);
                    await notifications.ResolvedAsync(open, actor, ct);
                    changed++;
                }

                continue;
            }

            if (changed >= MaxPerRun)
            {
                break;
            }

            var (screen, x, y) = Place(comment, screens);
            var url = $"{(source.SiteOrigin ?? "").TrimEnd('/')}{HostedSite.PathOf(slug).TrimEnd('/')}" + (screen.Path == "index.html" ? "" : "/" + screen.Path);
            var author = people.GetValueOrDefault(comment.UserId);
            var annotation = new Annotation
            {
                PageUrl = url,
                ProjectId = projectId,
                FeatureId = Domain.Projects.FeaturePatterns.Best(features, url)?.Id,
                OrganizationId = source.OrganizationId,
                AuthorUserId = author ?? source.ImportedByUserId,
                Kind = AnnotationKind.Pin,
                Body = Clip(comment.Message, AnnotationReply.MaxBodyLength),
                Anchor = FrameAnchor(screen),
                Geometry = JsonSerializer.Serialize(new { kind = "Pin", point = new { x = Fraction(x, screen.Width), y = Fraction(y, screen.Height) } }),
                ViewportWidth = (int)Math.Ceiling(screen.Width),
                Via = Via,
                CreatedAt = comment.CreatedAt,
                UpdatedAt = now,
                Status = comment.ResolvedAt is null ? AnnotationStatus.Open : AnnotationStatus.Resolved,
                ResolvedAt = comment.ResolvedAt,
                ResolvedByUserId = comment.ResolvedAt is null ? null : author ?? source.ImportedByUserId,
            };
            db.Annotations.Add(annotation);
            db.AnnotationRevisions.Add(AnnotationRevision.Of(annotation, AnnotationActions.Created, annotation.AuthorUserId, now));
            link = NewLink(source, comment, annotation.Id, null, author is null);
            link.ResolvedNoted = comment.ResolvedAt is not null;
            db.FigmaComments.Add(link);
            known[comment.Id] = link;
            await db.SaveChangesAsync(ct);
            await indexer.IndexCommentAsync(annotation, ct);
            await db.SaveChangesAsync(ct);
            if (annotation.Status == AnnotationStatus.Open)
            {
                await notifications.CommentCreatedAsync(annotation, ct);
            }

            changed++;
        }

        foreach (var reply in comments.Where(c => c.ParentId is not null && !known.ContainsKey(c.Id)))
        {
            if (changed >= MaxPerRun || !known.TryGetValue(reply.ParentId!, out var parent) || parent.ReplyId is not null)
            {
                continue;
            }

            var annotation = await db.Annotations.SingleOrDefaultAsync(a => a.Id == parent.AnnotationId && a.DeletedAt == null, ct);
            if (annotation is null)
            {
                continue;
            }

            var author = people.GetValueOrDefault(reply.UserId);
            var added = new AnnotationReply
            {
                AnnotationId = annotation.Id,
                AuthorUserId = author ?? source.ImportedByUserId,
                Body = Clip(reply.Message, AnnotationReply.MaxBodyLength),
                CreatedAt = reply.CreatedAt,
                UpdatedAt = now,
            };
            db.AnnotationReplies.Add(added);
            var link = NewLink(source, reply, annotation.Id, added.Id, author is null);
            db.FigmaComments.Add(link);
            known[reply.Id] = link;
            await db.SaveChangesAsync(ct);
            await notifications.ReplyAsync(annotation, added, ct);
            changed++;
        }

        return changed;
    }

    /// <summary>The Pinmeld people who connected these Figma accounts and are in the organisation, by Figma id.</summary>
    private async Task<Dictionary<string, Guid?>> PeopleAsync(Guid organizationId, IEnumerable<string> figmaIds, CancellationToken ct)
    {
        var ids = figmaIds.Where(i => i.Length > 0).Distinct().ToList();
        return (await db.TrackerAccounts.AsNoTracking()
                .Where(a => a.Kind == TrackerKinds.Figma && ids.Contains(a.ExternalUserId)
                    && db.OrganizationMembers.Any(m => m.OrganizationId == organizationId && m.UserId == a.UserId))
                .Select(a => new { a.ExternalUserId, a.UserId }).ToListAsync(ct))
            .GroupBy(a => a.ExternalUserId).ToDictionary(g => g.Key, g => (Guid?)g.First().UserId, StringComparer.Ordinal);
    }

    private FigmaComment NewLink(FigmaSiteSource source, FigmaCommentInfo comment, Guid annotationId, Guid? replyId, bool showFigmaAuthor) => new()
    {
        DocId = source.DocId,
        OrganizationId = source.OrganizationId,
        FigmaId = comment.Id,
        AnnotationId = annotationId,
        ReplyId = replyId,
        Origin = FigmaComment.FromFigma,
        AuthorName = showFigmaAuthor ? Clip(comment.UserHandle, 200) : null,
        AuthorAvatarUrl = showFigmaAuthor && comment.UserAvatar is { } avatar && avatar.StartsWith("https://", StringComparison.Ordinal) ? Clip(avatar, 1000) : null,
        CreatedAt = clock.GetUtcNow().UtcDateTime,
    };

    /// <summary>
    /// The page a Figma comment goes on, and where in the frame: the frame it's pinned to; else the frame its point on the
    /// Figma page is in; else the start page's top-left.
    /// </summary>
    internal static (FigmaScreen Screen, double X, double Y) Place(FigmaCommentInfo comment, IReadOnlyList<FigmaScreen> screens)
    {
        if (comment.NodeId is { } node && screens.FirstOrDefault(s => s.NodeId == node) is { } pinned)
        {
            return (pinned, comment.X ?? 0, comment.Y ?? 0);
        }

        if (comment.NodeId is null && comment.X is { } x && comment.Y is { } y
            && screens.FirstOrDefault(s => x >= s.X && x <= s.X + s.Width && y >= s.Y && y <= s.Y + s.Height) is { } inside)
        {
            return (inside, x - inside.X, y - inside.Y);
        }

        return (screens[0], 0, 0);
    }

    /// <summary>A site page's frame (<c>main.frame</c>), as the extension anchors marks to elements.</summary>
    private static string FrameAnchor(FigmaScreen screen) => JsonSerializer.Serialize(new
    {
        element = new
        {
            path = FramePath,
            xpath = "/html/body/main",
            tag = "main",
            text = "",
            box = new { x = 0, y = 0, width = screen.Width, height = screen.Height },
        },
    });

    /* ------------------------------------------------------------------ Pinmeld → Figma */

    private async Task<int> OutboundAsync(
        FigmaSiteSource source, string slug, List<FigmaScreen> screens, IReadOnlyList<FigmaCommentInfo> comments, List<FigmaComment> links, CancellationToken ct)
    {
        var changed = 0;
        var since = source.SyncSince ?? DateTime.MaxValue;
        var root = HostedSite.PathOf(slug).TrimEnd('/');

        // New comments on the site's pages.
        var fresh = await db.Annotations.AsNoTracking().InOrganization(db, source.OrganizationId)
            .Where(a => a.DeletedAt == null && a.CreatedAt >= since && a.Via != Via
                && (a.PageUrl.EndsWith(root) || a.PageUrl.Contains(root + "/"))
                && !db.FigmaComments.Any(c => c.DocId == source.DocId && c.AnnotationId == a.Id && c.ReplyId == null))
            .OrderBy(a => a.CreatedAt).Take(MaxPerRun).ToListAsync(ct);
        foreach (var annotation in fresh)
        {
            var path = PagePath(annotation.PageUrl, root);
            if (path is null || screens.FirstOrDefault(s => s.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is not { } screen)
            {
                continue;
            }

            var (x, y) = PointIn(annotation, screen);
            var (auth, postedWith, signature) = await PostingAuthAsync(source, annotation.AuthorUserId, ct);
            var message = await MessageAsync(annotation.Body, signature, ct);
            var posted = await figma.WithAsync(auth, a => client.PostCommentAsync(a, source.FileKey, message, null, (screen.NodeId, x, y), ct), ct);
            var row = Posted(source, posted.Id, annotation.Id, null, postedWith);
            db.FigmaComments.Add(row);
            links.Add(row);
            await db.SaveChangesAsync(ct);
            changed++;
        }

        var figmaIdOf = links.Where(l => l.ReplyId is null && !l.Deleted).GroupBy(l => l.AnnotationId).ToDictionary(g => g.Key, g => g.First().FigmaId);

        // New replies in synced threads.
        var threadIds = figmaIdOf.Keys.ToList();
        var replies = await db.AnnotationReplies.AsNoTracking()
            .Where(r => threadIds.Contains(r.AnnotationId) && r.DeletedAt == null && r.CreatedAt >= since
                && !db.FigmaComments.Any(c => c.DocId == source.DocId && c.ReplyId == r.Id))
            .OrderBy(r => r.CreatedAt).Take(MaxPerRun).ToListAsync(ct);
        foreach (var reply in replies)
        {
            var (auth, postedWith, signature) = await PostingAuthAsync(source, reply.AuthorUserId, ct);
            var message = await MessageAsync(reply.Body, signature, ct);
            var posted = await figma.WithAsync(auth, a => client.PostCommentAsync(a, source.FileKey, message, figmaIdOf[reply.AnnotationId], null, ct), ct);
            db.FigmaComments.Add(Posted(source, posted.Id, reply.AnnotationId, reply.Id, postedWith));
            await db.SaveChangesAsync(ct);
            changed++;
        }

        // Resolved here and not in Figma: said in a reply, as Figma's API can't resolve.
        var stillOpen = comments.Where(c => c.ParentId is null && c.ResolvedAt is null).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var unnoted = links.Where(l => l.ReplyId is null && !l.ResolvedNoted && !l.Deleted && stillOpen.Contains(l.FigmaId)).ToList();
        var unnotedIds = unnoted.Select(l => l.AnnotationId).ToList();
        var resolved = await db.Annotations.AsNoTracking()
            .Where(a => unnotedIds.Contains(a.Id) && a.Status == AnnotationStatus.Resolved && a.DeletedAt == null).ToListAsync(ct);
        foreach (var annotation in resolved)
        {
            var link = await db.FigmaComments.FirstAsync(l => l.DocId == source.DocId && l.AnnotationId == annotation.Id && l.ReplyId == null && !l.Deleted, ct);
            var actor = annotation.ResolvedByUserId ?? annotation.AuthorUserId;
            var (auth, postedWith, _) = await PostingAuthAsync(source, actor, ct);
            var name = await NameAsync(actor, ct);
            var posted = await figma.WithAsync(auth, a => client.PostCommentAsync(a, source.FileKey, $"Resolved in Pinmeld by {name}.", link.FigmaId, null, ct), ct);
            link.ResolvedNoted = true;
            db.FigmaComments.Add(Posted(source, posted.Id, annotation.Id, null, postedWith, note: true));
            await db.SaveChangesAsync(ct);
            changed++;
        }

        // Deleted here: deleted in Figma too, when Pinmeld posted it.
        var mine = await db.FigmaComments.Where(c => c.DocId == source.DocId && c.Origin == FigmaComment.FromPinmeld && !c.Deleted).ToListAsync(ct);
        var deletedAnnotations = await db.Annotations.AsNoTracking()
            .Where(a => mine.Select(m => m.AnnotationId).Contains(a.Id) && a.DeletedAt != null).Select(a => a.Id).ToListAsync(ct);
        var replyIds = mine.Where(m => m.ReplyId != null).Select(m => m.ReplyId!.Value).ToList();
        var deletedReplies = await db.AnnotationReplies.AsNoTracking().Where(r => replyIds.Contains(r.Id) && r.DeletedAt != null).Select(r => r.Id).ToListAsync(ct);
        foreach (var link in mine.Where(m => m.ReplyId is { } r ? deletedReplies.Contains(r) : deletedAnnotations.Contains(m.AnnotationId)))
        {
            var auth = link.PostedWithUserId is { } userId ? await figma.OwnAsync(userId, ct) : await figma.RenderAuthAsync(source.OrganizationId, null, ct);
            if (auth is not null)
            {
                try
                {
                    await figma.WithAsync(auth, async a =>
                    {
                        await client.DeleteCommentAsync(a, source.FileKey, link.FigmaId, ct);
                        return true;
                    }, ct);
                }
                catch (FigmaException ex) when (ex.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)
                {
                    // Gone already, or no longer ours to delete.
                }
            }

            link.Deleted = true;
            await db.SaveChangesAsync(ct);
            changed++;
        }

        return changed;
    }

    private FigmaComment Posted(FigmaSiteSource source, string figmaId, Guid annotationId, Guid? replyId, Guid? postedWith, bool note = false) => new()
    {
        DocId = source.DocId,
        OrganizationId = source.OrganizationId,
        FigmaId = figmaId,
        AnnotationId = annotationId,
        ReplyId = replyId,
        Origin = FigmaComment.FromPinmeld,
        PostedWithUserId = postedWith,

        // A "resolved" note isn't a Pinmeld reply: it's marked so it's never brought back, or deleted with anything.
        Deleted = note,
        CreatedAt = clock.GetUtcNow().UtcDateTime,
    };

    /// <summary>
    /// The account to post as: the person's own connected Figma account; else the organisation's, signed with their name
    /// (null signature when it's their own).
    /// </summary>
    private async Task<(FigmaAuth Auth, Guid? PostedWith, string? Signature)> PostingAuthAsync(FigmaSiteSource source, Guid userId, CancellationToken ct)
    {
        if (await figma.OwnAsync(userId, ct) is { } own)
        {
            return (own, userId, null);
        }

        return (await figma.RenderAuthAsync(source.OrganizationId, null, ct), null, $"— {await NameAsync(userId, ct)} via Pinmeld");
    }

    private async Task<string> NameAsync(Guid userId, CancellationToken ct) =>
        await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.PreferredName ?? u.DisplayName).SingleOrDefaultAsync(ct) ?? "Someone";

    /// <summary>A Pinmeld comment as Figma shows it: @mentions as names, and who wrote it when it's posted for them.</summary>
    private async Task<string> MessageAsync(string body, string? signature, CancellationToken ct)
    {
        var ids = Domain.Notifications.Mentions.Extract(body);
        var names = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.PreferredName ?? u.DisplayName, ct);
        var text = MentionToken().Replace(body, m => Guid.TryParse(m.Groups["id"].Value, out var id) && names.TryGetValue(id, out var name) ? "@" + name : m.Value);
        return signature is null ? text : $"{text}\n\n{signature}";
    }

    /// <summary>The page of the site a comment's address is (index.html for the site's own address); null if it isn't the site's.</summary>
    internal static string? PagePath(string pageUrl, string root)
    {
        var at = pageUrl.IndexOf(root, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var rest = pageUrl[(at + root.Length)..].TrimStart('/');
        return rest.Length == 0 ? "index.html" : rest;
    }

    /// <summary>
    /// Where a comment's mark is in its page's frame, in the frame's pixels: from where its element was when it was made and
    /// the mark's place in it. A frame is centred in a window wider than it.
    /// </summary>
    internal static (double X, double Y) PointIn(Annotation annotation, FigmaScreen screen)
    {
        try
        {
            var box = JsonNode.Parse(annotation.Anchor)?["element"]?["box"];
            var geometry = JsonNode.Parse(annotation.Geometry);
            double bx = box?["x"]?.GetValue<double>() ?? 0, by = box?["y"]?.GetValue<double>() ?? 0;
            double bw = box?["width"]?.GetValue<double>() ?? 0, bh = box?["height"]?.GetValue<double>() ?? 0;
            var point = geometry?["point"] ?? geometry?["from"];
            var (fx, fy) = point is null ? (0.5, 0.5) : (point["x"]?.GetValue<double>() ?? 0.5, point["y"]?.GetValue<double>() ?? 0.5);
            var frameLeft = Math.Max(0, (annotation.ViewportWidth - screen.Width) / 2);
            var x = Math.Clamp(bx + fx * bw - frameLeft, 0, screen.Width);
            var y = Math.Clamp(by + fy * bh, 0, screen.Height);
            return (Math.Round(x, 1), Math.Round(y, 1));
        }
        catch (JsonException)
        {
            return (0, 0);
        }
    }

    private static double Fraction(double value, double of) => of <= 0 ? 0 : Math.Round(Math.Clamp(value / of, 0, 1), 4);

    private static string Clip(string text, int max) => text.Length > max ? text[..max] : text;

    [GeneratedRegex(@"<@(?<id>[0-9a-fA-F-]{36})>", RegexOptions.None, matchTimeoutMilliseconds: 2000)]
    private static partial Regex MentionToken();
}

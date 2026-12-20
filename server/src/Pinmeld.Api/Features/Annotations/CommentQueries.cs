using System.Text.Json;
using System.Text.RegularExpressions;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Annotations;

/// <summary>
/// Reading comments, with everything shown with one: its replies, authors, links, issues, files and designs.
/// </summary>
internal static class CommentQueries
{
    internal static async Task<IResult> GetAsync(
        Guid annotationId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct, Issues.IssueSyncService? sync = null)
    {
        var annotation = await db.Annotations.AsNoTracking().SingleOrDefaultAsync(a => a.Id == annotationId && a.DeletedAt == null, ct);
        if (annotation is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckCommentAsync(annotation.ProjectId.AsProduct(), annotation.FeatureId.AsFeature(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        // Someone has the comment open: its issues are checked soon.
        if (sync is not null)
        {
            await sync.WantForCommentsAsync(db, [annotation.Id], ct);
        }

        var projectName = await db.Projects.Where(p => p.Id == annotation.ProjectId).Select(p => p.Name).SingleAsync(ct);
        var authors = await AuthorsAsync(db, [annotation.AuthorUserId], ct);
        var (links, mentions) = await DocLinksAsync(db, new() { [annotation.Id] = annotation.Body }, currentUser.Id!.Value, ct);
        var (contexts, screenshots) = await CommentContext.ForAsync(db, [annotation.Id], ct);
        return TypedResults.Ok(new AnnotationDetailResponse(
            annotation.Id, annotation.OrganizationId, annotation.ProjectId, projectName, annotation.PageUrl, annotation.Body, annotation.Status,
            authors.GetValueOrDefault(annotation.AuthorUserId) ?? new AuthorSummary(annotation.AuthorUserId, "", null), annotation.CreatedAt,
            links.GetValueOrDefault(annotation.Id, []), mentions.GetValueOrDefault(annotation.Id, []),
            (await RepliesAsync(db, [annotation.Id], _ => check.Role, currentUser.Id!.Value, ct)).GetValueOrDefault(annotation.Id, []),
            check.Role.Grants(Permission.Comment), contexts.GetValueOrDefault(annotation.Id), screenshots.Contains(annotation.Id),
            await MentionedPeople.ForAsync(db, [annotation.Body, .. await db.AnnotationReplies.Where(r => r.AnnotationId == annotation.Id && r.DeletedAt == null).Select(r => r.Body).ToListAsync(ct)], ct),
            (await Issues.IssueService.ForAsync(db, [annotation.Id], ct)).GetValueOrDefault(annotation.Id, []),
            (await Issues.IssueService.CommentsForAsync(db, [annotation.Id], ct)).GetValueOrDefault(annotation.Id, []),
            (await CommentContext.MediaAsync(db, [annotation.Id], ct)).GetValueOrDefault(annotation.Id, []))
        { Via = annotation.Via, FeatureId = annotation.FeatureId, Version = annotation.Version });
    }

    internal static bool CanChangeReply(AnnotationReply reply, Role role, Guid userId) =>
        (reply.AuthorUserId == userId && role.Grants(Permission.Comment)) || role.Grants(Permission.ManageAccess);

    internal static ReplyResponse ToReply(AnnotationReply r, Dictionary<Guid, AuthorSummary> authors, Role role, Guid userId) => new(
        r.Id, r.Body, authors.GetValueOrDefault(r.AuthorUserId) ?? new AuthorSummary(r.AuthorUserId, "", null), r.CreatedAt, r.UpdatedAt, r.Version,
        CanChangeReply(r, role, userId), CanChangeReply(r, role, userId)) { Via = r.Via };

    /// <summary>The replies of each comment, oldest first. <paramref name="roleOf"/> gives the caller's role in a comment's project.</summary>
    private static async Task<Dictionary<Guid, List<ReplyResponse>>> RepliesAsync(
        PinmeldDbContext db, List<Guid> annotationIds, Func<Guid, Role> roleOf, Guid userId, CancellationToken ct)
    {
        var rows = await (from r in db.AnnotationReplies.AsNoTracking()
                          where annotationIds.Contains(r.AnnotationId) && r.DeletedAt == null
                          join a in db.Annotations on r.AnnotationId equals a.Id
                          orderby r.CreatedAt
                          select new { Reply = r, a.ProjectId }).ToListAsync(ct);
        var authors = await AuthorsAsync(db, rows.Select(x => x.Reply.AuthorUserId), ct);
        return rows.GroupBy(x => x.Reply.AnnotationId)
            .ToDictionary(g => g.Key, g => g.Select(x => ToReply(x.Reply, authors, roleOf(x.ProjectId), userId)).ToList());
    }

    /// <summary>Adds each comment's replies, doc links and the docs that mention it. <paramref name="roleOf"/> gives the caller's role in a project.</summary>
    internal static async Task<List<AnnotationResponse>> EnrichAsync(
        PinmeldDbContext db, IReadOnlyList<AnnotationResponse> responses, Func<Guid, Role> roleOf, Guid userId, CancellationToken ct)
    {
        var replies = await RepliesAsync(db, [.. responses.Select(r => r.Id)], roleOf, userId, ct);

        // Each author's role in the comment's organisation, for "Real Name · Role" on hover.
        var orgIds = responses.Select(r => r.OrganizationId).Distinct().ToList();
        var people = responses.Select(r => r.Author.Id).Concat(replies.Values.SelectMany(l => l.Select(x => x.Author.Id))).Distinct().ToList();
        var memberRoles = (await db.OrganizationMembers.AsNoTracking()
                .Where(m => orgIds.Contains(m.OrganizationId) && people.Contains(m.UserId))
                .Select(m => new { m.OrganizationId, m.UserId, m.Role }).ToListAsync(ct))
            .ToDictionary(m => (m.OrganizationId, m.UserId), m => m.Role);
        AuthorSummary WithRole(AuthorSummary a, Guid orgId) => a with { Role = memberRoles.TryGetValue((orgId, a.Id), out var r) ? r : null };
        replies = replies.ToDictionary(kv => kv.Key, kv =>
        {
            var orgId = responses.First(r => r.Id == kv.Key).OrganizationId;
            return kv.Value.Select(x => x with { Author = WithRole(x.Author, orgId) }).ToList();
        });
        var (contexts, screenshots) = await CommentContext.ForAsync(db, [.. responses.Select(r => r.Id)], ct);
        var issues = await Issues.IssueService.ForAsync(db, [.. responses.Select(r => r.Id)], ct);
        var issueComments = await Issues.IssueService.CommentsForAsync(db, [.. responses.Select(r => r.Id)], ct);
        var media = await CommentContext.MediaAsync(db, [.. responses.Select(r => r.Id)], ct);
        var designs = await CommentDesigns.ForAsync(db, [.. responses.Select(r => r.Id)], ct);
        var figmaAuthors = await CommentDesigns.FigmaAuthorsAsync(db, [.. responses.Select(r => r.Id)], ct);
        var mentioned = await MentionedPeople.ForAsync(db, responses.Select(r => r.Body).Concat(replies.Values.SelectMany(l => l.Select(x => x.Body))), ct);
        replies = replies.ToDictionary(kv => kv.Key, kv => kv.Value.Select(x => figmaAuthors.TryGetValue(x.Id, out var f) ? x with { Author = f } : x).ToList());
        responses = [.. responses.Select(r => r with
        {
            Author = figmaAuthors.TryGetValue(r.Id, out var fromFigma) ? fromFigma : WithRole(r.Author, r.OrganizationId), Context = contexts.GetValueOrDefault(r.Id), HasScreenshot = screenshots.Contains(r.Id),
            Issues = issues.GetValueOrDefault(r.Id, []),
            IssueComments = issueComments.GetValueOrDefault(r.Id, []),
            Media = media.GetValueOrDefault(r.Id, []),
            Design = designs.GetValueOrDefault(r.Id),
            People = [.. mentioned.Where(p => Domain.Notifications.Mentions.Extract(r.Body).Contains(p.Id)
                || replies.GetValueOrDefault(r.Id, []).Any(x => Domain.Notifications.Mentions.Extract(x.Body).Contains(p.Id)))],
        })];
        // Links are matched against the comment and its replies together.
        var texts = responses.ToDictionary(r => r.Id, r => string.Join('\n', [r.Body, .. replies.GetValueOrDefault(r.Id, []).Select(x => x.Body)]));
        var (links, mentions) = await DocLinksAsync(db, texts, userId, ct);
        return [.. responses.Select(r => r with
        {
            DocLinks = links.GetValueOrDefault(r.Id, []), MentionedIn = mentions.GetValueOrDefault(r.Id, []), Replies = replies.GetValueOrDefault(r.Id, []),
        })];
    }

    private static async Task<(Dictionary<Guid, List<AnnotationDocLink>> Links, Dictionary<Guid, List<AnnotationMention>> Mentions)> DocLinksAsync(
        PinmeldDbContext db, Dictionary<Guid, string> bodies, Guid userId, CancellationToken ct)
    {
        var ids = bodies.Keys.ToList();
        var outgoing = await (from l in db.DocLinks.AsNoTracking()
                              where l.SourceAnnotationId != null && ids.Contains(l.SourceAnnotationId.Value)
                              join d in db.Docs.Where(d => d.DeletedAt == null) on l.TargetDocId equals d.Id into target
                              from d in target.DefaultIfEmpty()
                              select new { AnnotationId = l.SourceAnnotationId!.Value, l.Text, DocId = d == null ? (Guid?)null : d.Id, Title = d == null ? null : d.Title })
            .ToListAsync(ct);
        var incoming = await (from l in db.DocLinks.AsNoTracking()
                              where l.TargetAnnotationId != null && ids.Contains(l.TargetAnnotationId.Value) && l.SourceDocId != null
                              join d in db.Docs.Where(d => d.DeletedAt == null) on l.SourceDocId equals d.Id
                              select new { AnnotationId = l.TargetAnnotationId!.Value, DocId = d.Id, d.Title })
            .ToListAsync(ct);

        // Docs the reader can't open (in a product's space they can't see) show as links to nothing, and don't mention it.
        var visible = await Pinmeld.Api.Access.DocAccess.VisibleAsync(db, userId, [.. outgoing.Select(l => l.DocId).OfType<Guid>().Concat(incoming.Select(l => l.DocId)).Distinct()], ct);
        outgoing = [.. outgoing.Select(l => l.DocId is { } id && !visible.Contains(id) ? l with { DocId = null, Title = null } : l)];
        incoming = [.. incoming.Where(l => visible.Contains(l.DocId))];
        return (
            // In the order they appear in the comment.
            outgoing.GroupBy(l => l.AnnotationId).ToDictionary(g => g.Key, g => g
                .OrderBy(l => bodies[g.Key].IndexOf(l.Text, StringComparison.OrdinalIgnoreCase) is var at and >= 0 ? at : int.MaxValue)
                .Select(l => new AnnotationDocLink(l.Text, l.DocId, l.Title)).ToList()),
            incoming.GroupBy(l => l.AnnotationId).ToDictionary(g => g.Key, g => g.DistinctBy(l => l.DocId).OrderBy(l => l.Title).Select(l => new AnnotationMention(l.DocId, l.Title)).ToList()));
    }

    internal static async Task<IResult> HistoryAsync(Guid annotationId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var owner = await db.Annotations.Where(a => a.Id == annotationId).Select(a => new { a.ProjectId, a.FeatureId }).SingleOrDefaultAsync(ct);
        if (owner is null)
        {
            return TypedResults.NotFound();
        }

        var projectId = owner.ProjectId;
        var check = await access.CheckCommentAsync(owner.ProjectId.AsProduct(), owner.FeatureId.AsFeature(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var revisions = await db.AnnotationRevisions.AsNoTracking().Where(r => r.AnnotationId == annotationId).OrderBy(r => r.Version).ToListAsync(ct);
        var actors = await AuthorsAsync(db, revisions.Select(r => r.ActorUserId), ct);
        return TypedResults.Ok(revisions.Select(r => new AnnotationRevisionResponse(
            r.Version, r.Action, actors.GetValueOrDefault(r.ActorUserId) ?? new AuthorSummary(r.ActorUserId, "", null), r.OccurredAt, Parse(r.State))).ToList());
    }

    internal static bool CanEdit(Annotation annotation, Role role, Guid userId) =>
        (annotation.AuthorUserId == userId && role.Grants(Permission.Comment)) || role.Grants(Permission.ManageAccess);

    internal static async Task<Dictionary<Guid, AuthorSummary>> AuthorsAsync(PinmeldDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        return await db.Users.AsNoTracking().Where(u => distinct.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new AuthorSummary(u.Id, u.PreferredName ?? u.DisplayName, u.AvatarUrl, u.DisplayName), ct);
    }

    internal static AnnotationResponse ToResponse(Annotation a, Dictionary<Guid, AuthorSummary> authors, Role role, Guid userId) => new(
        a.Id, a.ProjectId, a.PageUrl, a.Kind, a.Status, a.Body, a.Color, new RawJson(a.Anchor), new RawJson(a.Geometry), a.ViewportWidth, a.Version,
        authors.GetValueOrDefault(a.AuthorUserId) ?? new AuthorSummary(a.AuthorUserId, "", null),
        a.CreatedAt, a.UpdatedAt, a.ResolvedAt, a.ResolvedByUserId,
        CanEdit(a, role, userId), CanEdit(a, role, userId), a.OrganizationId) { Via = a.Via, FeatureId = a.FeatureId };

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

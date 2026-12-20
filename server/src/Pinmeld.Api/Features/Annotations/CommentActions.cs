using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Annotations;

/// <summary>
/// Adding, changing and deleting comments and their replies. Who can do what:
/// <list type="bullet">
/// <item>Commenters and above can create annotations, and resolve or reopen any annotation.</item>
/// <item>Authors can edit and delete their own; project Admins can edit and delete anyone's.</item>
/// </list>
/// Every change bumps <c>version</c> and appends a revision. Updates that send a stale version get 409, along with the current state.
/// </summary>
internal static partial class CommentActions
{
    private const int MaxAnchorBytes = 16 * 1024;
    private const int MaxGeometryBytes = 512 * 1024;

    /// <summary>Where a new annotation goes: a project, and the page's normalised URL.</summary>
    /// <param name="FeatureId">The feature picked for it; when null, the one whose URL patterns best match the page (if any).</param>
    /// <param name="Hidden">Features the author can't see: never picked for them, or they couldn't see their own comment.</param>
    internal readonly record struct AnnotationTarget(Guid ProjectId, Guid OrganizationId, string PageUrl, Guid? FeatureId = null, IReadOnlySet<Guid>? Hidden = null);

    /// <summary>Validates and saves a new annotation. The caller has already checked <see cref="Permission.Comment"/>.</summary>
    internal static async Task<IResult> CreateCoreAsync(
        AnnotationTarget target, AnnotationKind kind, string? body, string? requestedColor, JsonElement anchorJson, JsonElement geometryJson, int viewportWidth,
        Role role, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, NotificationService notifications, TimeProvider clock, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        var anchor = ValidateJson(anchorJson, "anchor", MaxAnchorBytes, errors);
        var geometry = ValidateJson(geometryJson, "geometry", MaxGeometryBytes, errors);
        var color = requestedColor ?? "#f59e0b";
        if (!ColorPattern().IsMatch(color))
        {
            errors["color"] = ["Must be a hex colour like #f59e0b."];
        }

        var features = (await db.ProductFeatures.AsNoTracking().Where(f => f.ProjectId == target.ProjectId).ToListAsync(ct))
            .Where(f => target.Hidden?.Contains(f.Id) != true).ToList();
        if (target.FeatureId is { } picked && !features.Any(f => f.Id == picked))
        {
            errors["featureId"] = ["That feature isn't in this product."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var userId = currentUser.Id!.Value;
        var annotation = new Annotation
        {
            PageUrl = target.PageUrl,
            ProjectId = target.ProjectId,
            FeatureId = target.FeatureId ?? Domain.Projects.FeaturePatterns.Best(features, target.PageUrl)?.Id,
            OrganizationId = target.OrganizationId,
            AuthorUserId = userId,
            Kind = kind,
            Body = body?.Trim() ?? "",
            Color = color.ToLowerInvariant(),
            Anchor = anchor!,
            Geometry = geometry!,
            ViewportWidth = viewportWidth,
            Via = Auth.FirstPartyClientSeeder.ViaFor(currentUser.ClientId),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Annotations.Add(annotation);
        db.AnnotationRevisions.Add(AnnotationRevision.Of(annotation, AnnotationActions.Created, userId, now));
        await db.SaveChangesAsync(ct);
        await indexer.IndexCommentAsync(annotation, ct);
        await db.SaveChangesAsync(ct);
        await notifications.CommentCreatedAsync(annotation, ct);

        var authors = await CommentQueries.AuthorsAsync(db, [userId], ct);
        return TypedResults.Created($"/api/annotations/{annotation.Id}", (await CommentQueries.EnrichAsync(db, [CommentQueries.ToResponse(annotation, authors, role, userId)], _ => role, userId, ct))[0]);
    }

    internal static async Task<IResult> UpdateAsync(
        Guid annotationId, UpdateAnnotationRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer,
        NotificationService notifications, Issues.IssueService issues, TimeProvider clock, CancellationToken ct)
    {
        var annotation = await db.Annotations.SingleOrDefaultAsync(a => a.Id == annotationId && a.DeletedAt == null, ct);
        if (annotation is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckCommentAsync(annotation.ProjectId.AsProduct(), annotation.FeatureId.AsFeature(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var userId = currentUser.Id!.Value;
        var editsContent = request.Body is not null || request.Color is not null || request.Anchor is not null || request.Geometry is not null || request.ViewportWidth is not null;
        if (editsContent && !CommentQueries.CanEdit(annotation, check.Role, userId))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only the author or a project Admin can edit this annotation.");
        }

        var authors = await CommentQueries.AuthorsAsync(db, [annotation.AuthorUserId, userId], ct);
        if (request.Version != annotation.Version)
        {
            return Conflict(annotation, authors, check.Role, userId);
        }

        var errors = new Dictionary<string, string[]>();
        var anchor = request.Anchor is { } a ? ValidateJson(a, "anchor", MaxAnchorBytes, errors) : null;
        var geometry = request.Geometry is { } g ? ValidateJson(g, "geometry", MaxGeometryBytes, errors) : null;
        if (request.Color is not null && !ColorPattern().IsMatch(request.Color))
        {
            errors["color"] = ["Must be a hex colour like #f59e0b."];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var action = AnnotationActions.Updated;
        var previousStatus = annotation.Status;
        if (request.Status is { } status && status != annotation.Status)
        {
            annotation.Status = status;
            annotation.ResolvedAt = status == AnnotationStatus.Resolved ? now : null;
            annotation.ResolvedByUserId = status == AnnotationStatus.Resolved ? userId : null;
            action = editsContent ? AnnotationActions.Updated : status == AnnotationStatus.Resolved ? AnnotationActions.Resolved : AnnotationActions.Reopened;
        }

        var bodyChanged = request.Body is not null && request.Body.Trim() != annotation.Body;
        var oldBody = annotation.Body;
        var resolvedNow = previousStatus != AnnotationStatus.Resolved && annotation.Status == AnnotationStatus.Resolved;
        annotation.Body = request.Body?.Trim() ?? annotation.Body;
        annotation.Color = request.Color?.ToLowerInvariant() ?? annotation.Color;
        annotation.Anchor = anchor ?? annotation.Anchor;
        annotation.Geometry = geometry ?? annotation.Geometry;
        annotation.ViewportWidth = request.ViewportWidth ?? annotation.ViewportWidth;
        annotation.Version++;
        annotation.UpdatedAt = now;
        db.AnnotationRevisions.Add(AnnotationRevision.Of(annotation, action, userId, now));

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Someone else saved between our read and write.
            db.ChangeTracker.Clear();
            var current = await db.Annotations.AsNoTracking().SingleAsync(x => x.Id == annotationId, ct);
            return Conflict(current, authors, check.Role, userId);
        }

        if (bodyChanged)
        {
            await indexer.IndexCommentAsync(annotation, ct);
            await db.SaveChangesAsync(ct);
            await notifications.CommentEditedAsync(annotation, oldBody, userId, ct);
        }

        if (resolvedNow)
        {
            await notifications.ResolvedAsync(annotation, userId, ct);
            await issues.CommentResolvedAsync(annotation, userId, ct);
        }
        else if (previousStatus == AnnotationStatus.Resolved && annotation.Status == AnnotationStatus.Open)
        {
            await issues.UpdateSummariesForAsync(annotation.Id, userId, ct);
        }

        return TypedResults.Ok((await CommentQueries.EnrichAsync(db, [CommentQueries.ToResponse(annotation, authors, check.Role, userId)], _ => check.Role, userId, ct))[0]);
    }

    internal static async Task<IResult> DeleteAsync(
        Guid annotationId, int? version, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, CancellationToken ct)
    {
        var annotation = await db.Annotations.SingleOrDefaultAsync(a => a.Id == annotationId && a.DeletedAt == null, ct);
        if (annotation is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckCommentAsync(annotation.ProjectId.AsProduct(), annotation.FeatureId.AsFeature(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var userId = currentUser.Id!.Value;
        if (!CommentQueries.CanEdit(annotation, check.Role, userId))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only the author or a project Admin can delete this annotation.");
        }

        if (version is { } expected && expected != annotation.Version)
        {
            return Conflict(annotation, await CommentQueries.AuthorsAsync(db, [annotation.AuthorUserId], ct), check.Role, userId);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        annotation.DeletedAt = now;
        annotation.Version++;
        annotation.UpdatedAt = now;
        db.AnnotationRevisions.Add(AnnotationRevision.Of(annotation, AnnotationActions.Deleted, userId, now));
        await db.SaveChangesAsync(ct);
        await indexer.IndexCommentAsync(annotation, ct); // a deleted comment links nothing
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /* ---------------------------------------------------------------- replies */

    internal static async Task<IResult> CreateReplyAsync(
        Guid annotationId, CreateReplyRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, NotificationService notifications,
        Issues.IssueService issues, TimeProvider clock, CancellationToken ct)
    {
        var annotation = await db.Annotations.SingleOrDefaultAsync(a => a.Id == annotationId && a.DeletedAt == null, ct);
        if (annotation is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckCommentAsync(annotation.ProjectId.AsProduct(), annotation.FeatureId.AsFeature(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (await db.Projects.AnyAsync(p => p.Id == annotation.ProjectId && p.IsArchived, ct))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This project is archived.");
        }

        if (request.Body?.Trim() is not { Length: > 0 } body)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["Write something to reply."] });
        }

        var userId = currentUser.Id!.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        // The review helper's tools write as Claude Code; otherwise the author's own app may say which model drafted it.
        var via = Auth.FirstPartyClientSeeder.ViaFor(currentUser.ClientId) is { Length: > 0 } app ? app : request.Via?.Trim() ?? "";
        var reply = new AnnotationReply { AnnotationId = annotation.Id, AuthorUserId = userId, Body = body, CreatedAt = now, UpdatedAt = now, Via = via };
        db.AnnotationReplies.Add(reply);
        await db.SaveChangesAsync(ct);
        await indexer.IndexCommentAsync(annotation, ct);
        await db.SaveChangesAsync(ct);
        await notifications.ReplyAsync(annotation, reply, ct);
        await issues.ReplyAddedAsync(annotation, reply, ct);

        var authors = await CommentQueries.AuthorsAsync(db, [userId], ct);
        return TypedResults.Created($"/api/replies/{reply.Id}", CommentQueries.ToReply(reply, authors, check.Role, userId));
    }

    internal static async Task<IResult> UpdateReplyAsync(
        Guid replyId, UpdateReplyRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, NotificationService notifications, TimeProvider clock, CancellationToken ct)
    {
        var (reply, annotation, role, denied) = await ReplyForChangeAsync(replyId, access, currentUser, db, ct);
        if (denied is not null || reply is null || annotation is null)
        {
            return denied ?? TypedResults.NotFound();
        }

        if (request.Version != reply.Version)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This reply was changed by someone else. Reload to see it.");
        }

        if (request.Body?.Trim() is not { Length: > 0 } body)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["A reply can't be empty. Delete it instead."] });
        }

        var userId = currentUser.Id!.Value;
        var oldBody = reply.Body;
        reply.Body = body;
        reply.Version++;
        reply.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This reply was changed by someone else. Reload to see it.");
        }

        await indexer.IndexCommentAsync(annotation, ct);
        await db.SaveChangesAsync(ct);
        await notifications.ReplyEditedAsync(annotation, reply, oldBody, userId, ct);
        return TypedResults.Ok(CommentQueries.ToReply(reply, await CommentQueries.AuthorsAsync(db, [reply.AuthorUserId], ct), role, userId));
    }

    internal static async Task<IResult> DeleteReplyAsync(
        Guid replyId, int? version, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, CancellationToken ct)
    {
        var (reply, annotation, _, denied) = await ReplyForChangeAsync(replyId, access, currentUser, db, ct);
        if (denied is not null || reply is null || annotation is null)
        {
            return denied ?? TypedResults.NotFound();
        }

        if (version is { } expected && expected != reply.Version)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This reply was changed by someone else. Reload to see it.");
        }

        reply.DeletedAt = clock.GetUtcNow().UtcDateTime;
        reply.Version++;
        await db.SaveChangesAsync(ct);
        await indexer.IndexCommentAsync(annotation, ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>The reply and its comment, if the caller may change the reply: its author (Commenter and above) or a project Admin.</summary>
    private static async Task<(AnnotationReply? Reply, Annotation? Annotation, Role Role, IResult? Denied)> ReplyForChangeAsync(
        Guid replyId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var reply = await db.AnnotationReplies.SingleOrDefaultAsync(r => r.Id == replyId && r.DeletedAt == null, ct);
        var annotation = reply is null ? null : await db.Annotations.SingleOrDefaultAsync(a => a.Id == reply.AnnotationId && a.DeletedAt == null, ct);
        if (reply is null || annotation is null)
        {
            return (null, null, default, TypedResults.NotFound());
        }

        var check = await access.CheckCommentAsync(annotation.ProjectId.AsProduct(), annotation.FeatureId.AsFeature(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return (null, null, default, check.Denied);
        }

        return CommentQueries.CanChangeReply(reply, check.Role, currentUser.Id!.Value)
            ? (reply, annotation, check.Role, null)
            : (null, null, default, TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only its author or a project Admin can change this reply."));
    }

    private static IResult Conflict(Annotation current, Dictionary<Guid, AuthorSummary> authors, Role role, Guid userId) =>
        TypedResults.Problem(
            statusCode: StatusCodes.Status409Conflict,
            title: "This annotation was changed by someone else.",
            extensions: new Dictionary<string, object?> { ["current"] = current.DeletedAt is null ? CommentQueries.ToResponse(current, authors, role, userId) : null });

    private static string? ValidateJson(JsonElement value, string field, int maxBytes, Dictionary<string, string[]> errors)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            errors[field] = ["Must be a JSON object."];
            return null;
        }

        var raw = value.GetRawText();
        if (raw.Length > maxBytes)
        {
            errors[field] = [$"Must be at most {maxBytes / 1024} KB."];
            return null;
        }

        return raw;
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex ColorPattern();
}

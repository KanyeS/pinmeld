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
/// Editing annotations; they're created and listed in <c>LiveEndpoints</c>. Who can do what:
/// <list type="bullet">
/// <item>Commenters and above can create annotations, and resolve or reopen any annotation.</item>
/// <item>Authors can edit and delete their own; project Admins can edit and delete anyone's.</item>
/// </list>
/// Every change bumps <c>version</c> and appends a revision. Updates that send a stale version get 409, along with the current state.
/// </summary>
internal static partial class AnnotationEndpoints
{
    public static IEndpointRouteBuilder MapAnnotationEndpoints(this IEndpointRouteBuilder app)
    {
        var annotations = app.MapGroup("/api/annotations").WithTags("Annotations").RequireAuthorization();
        annotations.MapGet("/{annotationId:guid}", CommentQueries.GetAsync).WithChangeStamp(ChangeAreas.Comments).Produces<AnnotationDetailResponse>().WithSummary("One comment, with its project, page and the docs that mention it");
        annotations.MapPatch("/{annotationId:guid}", CommentActions.UpdateAsync).Produces<AnnotationResponse>();
        annotations.MapDelete("/{annotationId:guid}", CommentActions.DeleteAsync).Produces(StatusCodes.Status204NoContent).WithSummary("Soft-delete; send ?version= to guard against deleting a changed annotation");
        annotations.MapGet("/{annotationId:guid}/history", CommentQueries.HistoryAsync).Produces<List<AnnotationRevisionResponse>>().WithSummary("Every revision, oldest first");
        annotations.MapPost("/{annotationId:guid}/replies", CommentActions.CreateReplyAsync).Produces<ReplyResponse>(StatusCodes.Status201Created).WithSummary("Reply in a comment's thread (Commenters and above)");

        var replies = app.MapGroup("/api/replies").WithTags("Annotations").RequireAuthorization();
        replies.MapPatch("/{replyId:guid}", CommentActions.UpdateReplyAsync).Produces<ReplyResponse>().WithSummary("Edit your reply (project Admins: anyone's)");
        replies.MapDelete("/{replyId:guid}", CommentActions.DeleteReplyAsync).Produces(StatusCodes.Status204NoContent).WithSummary("Delete a reply: ?version=");

        return app;
    }
}

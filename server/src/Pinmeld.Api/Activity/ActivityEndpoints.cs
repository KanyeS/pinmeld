using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Activity;

public static class ActivityKinds
{
    public const string Comments = "comments";
    public const string SignIns = "signins";
    public const string Errors = "errors";
    public const string Docs = "docs";
}

/// <param name="DisplayName">The name they chose to be shown as, or their real name.</param>
/// <param name="FullName">Their real name, from their sign-in provider (shown on hover).</param>
public sealed record ActivityActor(Guid Id, string DisplayName, string? Email, string? FullName = null);

/// <summary>
/// One line of the activity log.
/// <list type="bullet">
/// <item><c>comments</c>: <see cref="Action"/> is created, updated, resolved, reopened, deleted or replied, with the page and project.</item>
/// <item><c>signins</c>: <see cref="Action"/> is signed_in or sign_in_refused.</item>
/// <item><c>errors</c>: <see cref="Action"/> is error; <see cref="Detail"/> says which request failed and why.</item>
/// <item><c>docs</c>: <see cref="Action"/> is created, edited, renamed, moved or deleted, with the doc and its organisation.</item>
/// </list>
/// </summary>
public sealed record ActivityItemResponse(
    string Id, [property: AllowedValues(ActivityKinds.Comments, ActivityKinds.Docs, ActivityKinds.SignIns, ActivityKinds.Errors)] string Kind, string Action, DateTime OccurredAt, ActivityActor? Actor,
    Guid? ProjectId, string? ProjectName, string? PageUrl, Guid? AnnotationId, string? Detail,
    Guid? DocId = null, string? DocTitle = null, Guid? OrganizationId = null);

/// <param name="Kinds">The kinds the caller is allowed to see.</param>
/// <param name="NextBefore">Pass as <c>?before=</c> to get the next, older page; null when there's nothing older.</param>
public sealed record ActivityResponse(
    IReadOnlyList<ActivityItemResponse> Items,
    [property: AllowedValues(ActivityKinds.Comments, ActivityKinds.Docs, ActivityKinds.SignIns, ActivityKinds.Errors)] IReadOnlyList<string> Kinds, DateTime? NextBefore);

/// <summary>
/// The activity log. What each person sees depends on their roles:
/// <list type="bullet">
/// <item>Everyone: comment activity (who did what, on which page) in the projects they can view, and doc activity in their organisations.</item>
/// <item>Organisation Admins and Owners: also sign-ins by members of those organisations.</item>
/// <item>Instance administrators: also refused sign-ins and server errors, which aren't tied to one organisation.</item>
/// </list>
/// </summary>
internal static class ActivityEndpoints
{
    public static IEndpointRouteBuilder MapActivityEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/activity", ActivityFeed.ListAsync).Produces<ActivityResponse>().WithTags("Activity").RequireAuthorization()
            .WithSummary("Activity log, newest first. ?kind=comments|docs|signins|errors (default: all you can see), ?site=<origin> (comments on one site), ?before=<occurredAt>, ?limit=");
        return app;
    }
}

using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Kanban;

/// <param name="Count">How many keys to reserve, 1 to 100.</param>
public sealed record ReserveKeysRequest(int Count = 1);

/// <summary>Keys for new tasks: <c>{Prefix}-{First}</c> to <c>{Prefix}-{First + Count - 1}</c>, given to no one else.</summary>
public sealed record ReservedKeysResponse(string Prefix, long First, int Count);

/// <param name="Tracker">The tracker it syncs with, if any.</param>
public sealed record KanbanSettingsResponse(Guid Id, string KeyPrefix, bool CanManage, KanbanTrackerResponse? Tracker);

/// <param name="ConnectionId">The project's tracker connection.</param>
/// <param name="StatusMap">The tracker's status id → the kanban's column id.</param>
public sealed record KanbanTrackerResponse(
    Guid ConnectionId, Guid ProjectId, string ProjectName, string Kind, string Name, IReadOnlyDictionary<string, string> StatusMap,
    [property: AllowedValues(KanbanSyncDirections.Both, KanbanSyncDirections.FromTracker)] string Direction, DateTime? SyncedAt, string? SyncError);

/// <param name="KeyPrefix">The prefix of new tasks' keys. Tasks that have keys keep them.</param>
public sealed record UpdateKanbanSettingsRequest(string? KeyPrefix);

/// <summary>A task on a kanban, as the server last saw it.</summary>
/// <param name="Category">The kind of column it's in: todo, doing or done.</param>
/// <param name="Due">yyyy-mm-dd.</param>
public sealed record TaskSummaryResponse(
    Guid KanbanId, string KanbanTitle, Guid OrganizationId, string TaskId, string Key, string Title, string Column,
    [property: AllowedValues(KanbanCategories.Todo, KanbanCategories.Doing, KanbanCategories.Done)] string Category, string Type, string Priority,
    DateOnly? Due, IReadOnlyList<PersonResponse> Assignees, IReadOnlyList<string> Tags, string? ParentTaskId, Guid? LinkedDocId,
    string? ExternalKey, string? ExternalUrl, DateTime UpdatedAt);

/// <summary>A doc that links a task with <c>[[task:WEB-12]]</c>.</summary>
public sealed record TaskMentionResponse(Guid DocId, Guid OrganizationId, string Folder, string Title);

/// <summary>
/// What kanbans need beyond the docs hub: unique task keys, settings, the people tasks can be given to, and the tasks across
/// kanbans ("My tasks", links to a task from a doc). A kanban is a doc of kind "kanban"; its columns and tasks are in its Yjs
/// document (see <see cref="KanbanDoc"/>).
/// </summary>
internal static class KanbanEndpoints
{
    public static IEndpointRouteBuilder MapKanbanEndpoints(this IEndpointRouteBuilder app)
    {
        var kanbans = app.MapGroup("/api/kanbans").WithTags("Kanban").RequireAuthorization();
        kanbans.MapPost("/{kanbanId:guid}/keys", KanbanSettings.ReserveKeysAsync).Produces<ReservedKeysResponse>()
            .WithSummary("Reserve keys for new tasks (Commenter and above), so two people adding tasks at once never get the same key");
        kanbans.MapGet("/{kanbanId:guid}/settings", KanbanSettings.SettingsAsync).Produces<KanbanSettingsResponse>().WithSummary("The kanban's key prefix and tracker sync");
        kanbans.MapPut("/{kanbanId:guid}/settings", KanbanSettings.UpdateSettingsAsync).Produces<KanbanSettingsResponse>()
            .WithSummary("Change the prefix of new tasks' keys (Commenter and above in the kanban's organisation)");
        kanbans.MapGet("/{kanbanId:guid}/people", KanbanSettings.PeopleAsync).Produces<List<PersonResponse>>()
            .WithSummary("Everyone a task on the kanban can be assigned to: members of its organisation and of those it's shared with");
        kanbans.MapGet("/{kanbanId:guid}/tasks", KanbanTaskQueries.BoardTasksAsync).Produces<List<TaskSummaryResponse>>().WithSummary("The kanban's tasks, as of its last save");
        kanbans.MapGet("/{kanbanId:guid}/mentions", KanbanTaskQueries.MentionsAsync).Produces<List<TaskMentionResponse>>()
            .WithSummary("The docs (that the caller can open) that link one of the kanban's tasks with [[task:KEY]]: ?key=WEB-12");

        var orgs = app.MapGroup("/api/orgs/{orgId:guid}/tasks").WithTags("Kanban").RequireAuthorization();
        orgs.MapGet("", KanbanTaskQueries.TasksAsync).Produces<List<TaskSummaryResponse>>()
            .WithSummary("Tasks across the organisation's kanbans (and those shared with it): ?assignee=me|none|<userId>, ?status=open|done|all, ?tag=, ?due=overdue|week, ?q=. "
                + "For a vault, ?reach=true adds the tasks its owner can see in their organisations, after the vault's own.");
        orgs.MapGet("/{key}", KanbanTaskQueries.TaskByKeyAsync).Produces<TaskSummaryResponse>().WithSummary("A task by its key, e.g. WEB-12, for links to it from docs");
        return app;
    }
}

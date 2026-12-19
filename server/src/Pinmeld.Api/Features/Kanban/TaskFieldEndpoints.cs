using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Settings;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Kanban;

/// <param name="Fields">The organisation's task fields, in order.</param>
/// <param name="CanManage">Whether the caller can change them (Admin and above).</param>
public sealed record TaskFieldsResponse(IReadOnlyList<TaskField> Fields, bool CanManage);

/// <param name="Fields">All of the organisation's task fields, replacing those before. A field without an id is new.</param>
public sealed record UpdateTaskFieldsRequest(IReadOnlyList<TaskField> Fields);

/// <summary>
/// Task fields defined for a whole organisation, shown on every one of its kanbans beside each kanban's own fields (which
/// live in the kanban's document). Values are kept on the tasks, in the kanbans' documents.
/// </summary>
internal static class TaskFieldEndpoints
{
    public static IEndpointRouteBuilder MapTaskFieldEndpoints(this IEndpointRouteBuilder app)
    {
        var orgs = app.MapGroup("/api/orgs/{orgId:guid}/task-fields").WithTags("Kanban").RequireAuthorization();
        orgs.MapGet("", OrgFieldsAsync).Produces<TaskFieldsResponse>().WithSummary("The organisation's task fields (members)");
        orgs.MapPut("", UpdateAsync).Produces<TaskFieldsResponse>()
            .WithSummary("Replace the organisation's task fields (Admin and above). Values on tasks of a removed field are kept but no longer shown");

        app.MapGet("/api/kanbans/{kanbanId:guid}/org-fields", KanbanFieldsAsync).WithTags("Kanban").RequireAuthorization()
            .Produces<TaskFieldsResponse>().WithSummary("The task fields of the organisation a kanban belongs to (anyone who can open the kanban)");
        return app;
    }

    private static async Task<IResult> OrgFieldsAsync(Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var manage = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageMembers, ct);
        return TypedResults.Ok(await ReadAsync(db, orgId, manage.IsAllowed, ct));
    }

    private static async Task<IResult> KanbanFieldsAsync(Guid kanbanId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (await KanbanEndpoints.KanbanAsync(kanbanId, Permission.View, access, db, ct) is { } denied)
        {
            return denied;
        }

        var orgId = await db.Docs.AsNoTracking().Where(d => d.Id == kanbanId).Select(d => d.OrganizationId).SingleAsync(ct);
        var manage = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageMembers, ct);
        return TypedResults.Ok(await ReadAsync(db, orgId, manage.IsAllowed, ct));
    }

    private static async Task<IResult> UpdateAsync(
        Guid orgId, UpdateTaskFieldsRequest request, AccessService access, PinmeldDbContext db, AuditLog audit, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageMembers, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var fields = TaskFields.Normalize(request.Fields, out var error);
        if (fields is null)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: error);
        }

        var organization = await db.Organizations.SingleAsync(o => o.Id == orgId, ct);
        organization.TaskFields = fields.Fields.Count == 0 ? null : fields;
        audit.Record(AuditActions.TaskFieldsChanged, orgId, "organization", orgId, new { fields = fields.Fields.Select(f => new { f.Id, f.Name, f.Type }) });
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(new TaskFieldsResponse(fields.Fields, true));
    }

    private static async Task<TaskFieldsResponse> ReadAsync(PinmeldDbContext db, Guid orgId, bool canManage, CancellationToken ct)
    {
        var fields = await db.Organizations.AsNoTracking().Where(o => o.Id == orgId).Select(o => o.TaskFields).SingleAsync(ct);
        return new TaskFieldsResponse(fields?.Fields ?? [], canManage);
    }
}

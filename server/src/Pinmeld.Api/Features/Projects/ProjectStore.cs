using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Projects;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Projects;

/// <summary>
/// An organisation's projects (products, in the app).
/// </summary>
internal static class ProjectStore
{
    internal static async Task<IResult> ListAsync(Guid orgId, bool? includeArchived, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        // Every member sees every product's name, so they know what exists and can ask for access. What's inside a product
        // stays closed until they have a role in it.
        var roles = await access.GetProjectRolesAsync(orgId.AsOrganization(), ct);
        var requested = await access.GetPendingRequestsAsync(orgId.AsOrganization(), ct);
        var projects = await db.Projects.AsNoTracking()
            .Where(p => p.OrganizationId == orgId && (includeArchived == true || !p.IsArchived))
            .OrderBy(p => p.Name)
            .ToListAsync(ct);

        return TypedResults.Ok(projects
            .Select(p => roles.TryGetValue(p.Id, out var role) ? ToResponse(p, role) : ToResponse(p, null, requested.Contains(p.Id)))
            .ToList());
    }

    internal static async Task<IResult> CreateAsync(Guid orgId, CreateProjectRequest request, AccessService access, PinmeldDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var project = new Project { OrganizationId = orgId, Name = request.Name.Trim(), CreatedAt = clock.GetUtcNow().UtcDateTime };
        db.Projects.Add(project);
        audit.Record(AuditActions.ProjectCreated, orgId, "project", project.Id, new { project.Name });
        await db.SaveChangesAsync(ct);
        return TypedResults.CreatedAtRoute(ToResponse(project, check.Role), "GetProject", new { projectId = project.Id });
    }

    /// <summary>The product, for its members. Other members of the organisation get its name only, with no role, so they can ask for access.</summary>
    internal static async Task<IResult> GetAsync(Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(p => p.Id == projectId, ct);
        var caller = project is null ? null : await access.GetCallerAsync(project.OrganizationId.AsOrganization(), ct);
        if (project is null || caller?.OrganizationRole is null)
        {
            return TypedResults.NotFound();
        }

        return caller.ProjectRole(projectId) is { } role
            ? TypedResults.Ok(ToResponse(project, role))
            : TypedResults.Ok(ToResponse(project, null, (await access.GetPendingRequestsAsync(project.OrganizationId.AsOrganization(), ct)).Contains(projectId)));
    }

    internal static async Task<IResult> UpdateAsync(Guid projectId, UpdateProjectRequest request, AccessService access, PinmeldDbContext db, AuditLog audit, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var project = await db.Projects.SingleAsync(p => p.Id == projectId, ct);
        project.Name = request.Name?.Trim() ?? project.Name;
        project.IsArchived = request.IsArchived ?? project.IsArchived;

        audit.Record(AuditActions.ProjectUpdated, project.OrganizationId, "project", projectId, request);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToResponse(project, check.Role));
    }

    private static ProjectResponse ToResponse(Project p, Role? myRole, bool accessRequested = false) =>
        new(p.Id, p.OrganizationId, p.Name, p.IsArchived, p.CreatedAt, myRole, accessRequested);
}

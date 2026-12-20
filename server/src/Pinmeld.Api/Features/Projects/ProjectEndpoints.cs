using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Projects;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Projects;

public sealed record CreateProjectRequest([property: Required, StringLength(200, MinimumLength = 1)] string Name);

/// <summary>Only the fields that are present change.</summary>
public sealed record UpdateProjectRequest(
    [property: StringLength(200, MinimumLength = 1)] string? Name,
    bool? IsArchived);

/// <param name="MyRole">The caller's role in the product, or null if they can't open it (they can ask for access).</param>
/// <param name="AccessRequested">The caller has asked for access and is waiting for an answer.</param>
public sealed record ProjectResponse(
    Guid Id, Guid OrganizationId, string Name, bool IsArchived, DateTime CreatedAt, Role? MyRole, bool AccessRequested = false);

internal static class ProjectEndpoints
{
    public static IEndpointRouteBuilder MapProjectEndpoints(this IEndpointRouteBuilder app)
    {
        var byOrg = app.MapGroup("/api/orgs/{orgId:guid}/projects").WithTags("Projects").RequireAuthorization();
        byOrg.MapGet("/", ProjectStore.ListAsync).Produces<List<ProjectResponse>>();
        byOrg.MapPost("/", ProjectStore.CreateAsync).Produces<ProjectResponse>(StatusCodes.Status201Created);

        var projects = app.MapGroup("/api/projects").WithTags("Projects").RequireAuthorization();
        projects.MapGet("/{projectId:guid}", ProjectStore.GetAsync).Produces<ProjectResponse>().WithName("GetProject");
        projects.MapPatch("/{projectId:guid}", ProjectStore.UpdateAsync).Produces<ProjectResponse>();

        return app;
    }
}

using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Figma;
using Pinmeld.Domain.Issues;
using Pinmeld.Domain.Projects;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Figma;

/// <summary>
/// An organisation's connection to Figma.
/// </summary>
internal static class FigmaConnections
{
    internal static async Task<IResult> GetAsync(
        Guid orgId, AccessService access, PinmeldDbContext db, FigmaService figma, TrackerOAuth oauth, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        return check.IsAllowed ? TypedResults.Ok(await ResponseAsync(orgId, db, figma, oauth, clock, ct)) : check.Denied!;
    }

    internal static async Task<IResult> SaveAsync(
        Guid orgId, SaveFigmaConnectionRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, FigmaService figma,
        FigmaClient client, IntegrationSecrets secrets, TrackerOAuth oauth, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var projectIds = (request.ProjectIds ?? []).Distinct().ToList();
        if (projectIds.Count > FigmaConnection.MaxProjects)
        {
            return FigmaFiles.Invalid("projectIds", $"Choose at most {FigmaConnection.MaxProjects} projects.");
        }

        if (projectIds.Count > 0 && await db.Projects.CountAsync(p => p.OrganizationId == orgId && projectIds.Contains(p.Id), ct) != projectIds.Count)
        {
            return FigmaFiles.Invalid("projectIds", "Some of those projects aren't in this organisation.");
        }

        if (request.RenderUserId is { } renderUserId
            && (!await db.OrganizationMembers.AnyAsync(m => m.OrganizationId == orgId && m.UserId == renderUserId, ct)
                || !await db.TrackerAccounts.AnyAsync(a => a.UserId == renderUserId && a.Kind == TrackerKinds.Figma, ct)))
        {
            return FigmaFiles.Invalid("renderUserId", "Choose a member of the organisation who has connected their Figma account.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var connection = await figma.ConnectionAsync(orgId, ct);
        if (connection is null)
        {
            connection = new FigmaConnection { OrganizationId = orgId, CreatedByUserId = currentUser.Id!.Value, CreatedAt = now };
            db.FigmaConnections.Add(connection);
        }

        if (request.Token?.Trim() is { Length: > 0 } token)
        {
            try
            {
                var (_, handle) = await client.MeAsync(new FigmaAuth(token, PersonalAccessToken: true), ct);
                connection.ProtectedToken = secrets.Protect(token);
                connection.TokenLogin = handle.Length > 200 ? handle[..200] : handle;
            }
            catch (FigmaException ex)
            {
                return FigmaFiles.Invalid("token", ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden
                    ? "Figma didn't accept that token. Check it was copied whole and hasn't expired."
                    : ex.Message);
            }
        }
        else if (request.ClearToken)
        {
            connection.ProtectedToken = null;
            connection.TokenLogin = null;
        }

        connection.TokenExpiresAt = connection.ProtectedToken is null ? null : request.TokenExpiresAt?.ToUniversalTime();
        connection.RenderUserId = request.RenderUserId;
        connection.AllProjects = request.AllProjects;
        connection.ProjectIds = request.AllProjects ? [] : projectIds;
        connection.UpdatedAt = now;
        connection.LastError = null;
        audit.Record(AuditActions.FigmaConnectionSaved, orgId, "figma_connection", connection.Id, new
        {
            HasToken = connection.ProtectedToken is not null, connection.RenderUserId, connection.AllProjects, Projects = connection.ProjectIds.Count,
        });
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await ResponseAsync(orgId, db, figma, oauth, clock, ct));
    }

    internal static async Task<IResult> RemoveAsync(
        Guid orgId, AccessService access, PinmeldDbContext db, FigmaService figma, AuditLog audit, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.ManageProjects, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (await figma.ConnectionAsync(orgId, ct) is not { } connection)
        {
            return TypedResults.NotFound();
        }

        db.FigmaConnections.Remove(connection);
        audit.Record(AuditActions.FigmaConnectionRemoved, orgId, "figma_connection", connection.Id);
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<FigmaConnectionResponse> ResponseAsync(
        Guid orgId, PinmeldDbContext db, FigmaService figma, TrackerOAuth oauth, TimeProvider clock, CancellationToken ct)
    {
        var connection = await figma.ConnectionAsync(orgId, ct);
        var renderName = connection?.RenderUserId is { } userId
            ? await db.Users.Where(u => u.Id == userId).Select(u => u.PreferredName ?? u.DisplayName).SingleOrDefaultAsync(ct)
            : null;
        var soon = connection?.TokenExpiresAt is { } expires && expires < clock.GetUtcNow().UtcDateTime.AddDays(14);
        return new FigmaConnectionResponse(
            oauth.Available(TrackerKinds.Figma), connection is not null, connection?.ProtectedToken is not null, connection?.TokenLogin, connection?.TokenExpiresAt, soon,
            connection?.RenderUserId, renderName, connection?.AllProjects ?? true, [.. connection?.ProjectIds ?? []], connection?.LastError, connection?.UpdatedAt);
    }
}

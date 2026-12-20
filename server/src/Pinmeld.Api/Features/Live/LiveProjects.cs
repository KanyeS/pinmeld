using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Me;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Issues;
using Pinmeld.Domain.Projects;
using Pinmeld.Domain.Users;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Live;

/// <summary>
/// Which project a live page belongs to.
/// </summary>
internal static class LiveProjects
{
    internal static async Task<IResult> OriginsAsync(CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (await AccessService.VisibleProjectsAsync(currentUser, db, ct) is not { } visible)
        {
            return TypedResults.Unauthorized();
        }

        var ids = visible.Select(v => v.Project.Id).ToList();
        var pages = await db.Annotations.AsNoTracking().WithoutHidden(await AccessService.HiddenFeaturesAsync(currentUser, db, visible, ct))
            .Where(a => ids.Contains(a.ProjectId) && a.DeletedAt == null)
            .Select(a => a.PageUrl)
            .Distinct()
            .ToListAsync(ct);
        return TypedResults.Ok(pages.Select(LivePageUrl.OriginOf).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
    }

    internal static async Task<IResult> ProjectsAsync(CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (await AccessService.VisibleProjectsAsync(currentUser, db, ct) is not { } visible)
        {
            return TypedResults.Unauthorized();
        }

        var orgIds = visible.Select(v => v.Project.OrganizationId).Distinct().ToList();
        var vaults = (await db.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id) && o.PersonalUserId != null).Select(o => o.Id).ToListAsync(ct)).ToHashSet();
        return TypedResults.Ok(visible.Select(v => new LiveProjectResponse(
            v.Project.Id, v.Project.Name, v.Project.OrganizationId, v.OrganizationName, v.Role, v.Role.Grants(Permission.Comment),
            vaults.Contains(v.Project.OrganizationId))).ToList());
    }

    /// <summary>Where new comments go to be only yours: the oldest product in the caller's vault, made (with the vault) if there's none.</summary>
    internal static async Task<IResult> VaultProjectAsync(CurrentUser currentUser, PinmeldDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var user = await currentUser.GetAsync(ct);
        if (user is null || user.IsDisabled)
        {
            return TypedResults.Unauthorized();
        }

        if (await Vaults.IdOfAsync(db, user.Id, ct) is null)
        {
            await MyAccount.OpenVaultAsync(currentUser, db, audit, clock, ct);
        }

        var vault = await db.Organizations.AsNoTracking().Where(o => o.PersonalUserId == user.Id).Select(o => new { o.Id, o.Name }).SingleAsync(ct);
        var project = await db.Projects.AsNoTracking().Where(p => p.OrganizationId == vault.Id && !p.IsArchived).OrderBy(p => p.CreatedAt).FirstOrDefaultAsync(ct);
        if (project is null)
        {
            project = new Project { OrganizationId = vault.Id, Name = VaultProductName, CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.Projects.Add(project);
            audit.Record(AuditActions.ProjectCreated, vault.Id, "project", project.Id, new { project.Name });
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Ok(new LiveProjectResponse(project.Id, project.Name, vault.Id, vault.Name, Role.Owner, true, true));
    }

    /// <summary>The product made in a vault for comments on live pages, when the vault has none.</summary>
    internal const string VaultProductName = "My comments";
}

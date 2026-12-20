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
/// The live pages that have comments.
/// </summary>
internal static class LivePages
{
    internal static async Task<IResult> InProjectAsync(Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var info = await db.Projects.Where(p => p.Id == projectId).Select(p => new { p.Name, p.OrganizationId }).SingleAsync(ct);
        return TypedResults.Ok(await SummariesAsync(
            db, new() { [projectId] = (info.Name, "", info.OrganizationId) }, await access.GetHiddenFeaturesAsync(info.OrganizationId.AsOrganization(), ct), ct));
    }

    internal static async Task<IResult> AllAsync(CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (await AccessService.VisibleProjectsAsync(currentUser, db, ct) is not { } visible)
        {
            return TypedResults.Unauthorized();
        }

        return TypedResults.Ok(await SummariesAsync(
            db, visible.ToDictionary(v => v.Project.Id, v => (v.Project.Name, v.OrganizationName, v.Project.OrganizationId)),
            await AccessService.HiddenFeaturesAsync(currentUser, db, visible, ct), ct));
    }

    /// <summary>Pages with comments in <paramref name="projects"/> (id → project and organisation names, organisation id), most recently active first.</summary>
    private static async Task<List<LivePageSummaryResponse>> SummariesAsync(
        PinmeldDbContext db, Dictionary<Guid, (string Project, string Organization, Guid OrganizationId)> projects, IReadOnlySet<Guid> hidden, CancellationToken ct)
    {
        var ids = projects.Keys.ToList();
        var pages = await db.Annotations.AsNoTracking().WithoutHidden(hidden)
            .Where(a => ids.Contains(a.ProjectId) && a.DeletedAt == null)
            .GroupBy(a => new { a.ProjectId, a.PageUrl })
            .Select(g => new
            {
                g.Key.ProjectId, g.Key.PageUrl,
                Open = g.Count(a => a.Status == AnnotationStatus.Open),
                Resolved = g.Count(a => a.Status == AnnotationStatus.Resolved),
                Last = g.Max(a => a.UpdatedAt),
            })
            .ToListAsync(ct);
        var issues = (await (from i in db.AnnotationIssues.AsNoTracking()
                             join a in db.Annotations.AsNoTracking().WithoutHidden(hidden) on i.AnnotationId equals a.Id
                             where ids.Contains(a.ProjectId) && a.DeletedAt == null
                             group i by new { a.ProjectId, a.PageUrl } into g
                             select new { g.Key.ProjectId, g.Key.PageUrl, All = g.Count(), Open = g.Count(i => i.State == IssueStates.Open) })
                .ToListAsync(ct))
            .ToDictionary(x => (x.ProjectId, x.PageUrl));
        return [.. pages
            .Select(p =>
            {
                var linked = issues.GetValueOrDefault((p.ProjectId, p.PageUrl));
                var (project, organization, organizationId) = projects[p.ProjectId];
                return new LivePageSummaryResponse(
                    p.PageUrl, p.Open, p.Resolved, p.Last, p.ProjectId, project, organization, linked?.All ?? 0, linked?.Open ?? 0, organizationId);
            })
            .OrderByDescending(p => p.LastActivityAt)];
    }
}

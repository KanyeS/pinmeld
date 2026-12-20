using System.Text.RegularExpressions;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Live;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Sites;

/// <summary>A hosted site in the list of sites: what it is, its live version, and the comments on it.</summary>
/// <param name="Url">Where it's served, from the server's root: <c>/sites/{slug}/</c>.</param>
/// <param name="LiveVersion">The version being served; null while nothing has been uploaded (or only blocked versions).</param>
/// <param name="ScanStatus">What the checks found in the live version: clean, warnings or blocked; null without one.</param>
/// <param name="OpenComments">Open comments on its pages, in products the caller can see.</param>
/// <param name="LastActivityAt">The latest upload or comment.</param>
/// <param name="ProjectId">The product whose space it's in, or null for General.</param>
public sealed record HostedSiteSummaryResponse(
    Guid DocId, Guid OrganizationId, string OrganizationName, string Title, string Folder, string Description, string Url, int? LiveVersion,
    string? ScanStatus, int FileCount, long Bytes, DocActor? UploadedBy, DateTime? UploadedAt, int OpenComments, int ResolvedComments,
    DateTime LastActivityAt, string? Icon = null, string? Color = null, Guid? ProjectId = null);

internal static partial class SiteEndpoints
{
    private static void MapSiteList(IEndpointRouteBuilder app) =>
        app.MapGet("/api/sites", ListAsync).WithTags("Sites").RequireAuthorization().Produces<List<HostedSiteSummaryResponse>>()
            .WithSummary("Every hosted site the caller can see, in every organisation, with its description and comments");

    /// <summary>A hosted site's slug in a page address (comments keep its front page as <c>/sites/{slug}</c>, without the slash).</summary>
    [GeneratedRegex("/sites/([0-9a-f]{32})(?:[/?#]|$)")]
    internal static partial Regex SlugInUrl();

    internal static async Task<IResult> ListAsync(CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var userId = currentUser.Id!.Value;
        var all = await db.HostedSites.AsNoTracking()
            .Join(db.Docs.Where(d => d.DeletedAt == null && d.Kind == DocKinds.Site), s => s.DocId, d => d.Id, (s, d) => new
            {
                s.DocId, s.OrganizationId, s.Slug, s.Description, s.LiveVersion, d.Title, d.Folder, d.Icon, d.Color, d.CreatedAt, d.ProjectId,
            })
            .ToListAsync(ct);
        var visible = await DocAccess.VisibleAsync(db, userId, [.. all.Select(s => s.DocId)], ct);
        var sites = all.Where(s => visible.Contains(s.DocId)).ToList();
        if (sites.Count == 0)
        {
            return TypedResults.Ok(new List<HostedSiteSummaryResponse>());
        }

        var docIds = sites.Select(s => s.DocId).ToList();
        var versions = (await db.SiteVersions.AsNoTracking().Where(v => docIds.Contains(v.DocId)).ToListAsync(ct))
            .GroupBy(v => v.DocId).ToDictionary(g => g.Key, g => g.ToList());
        var uploaderIds = versions.Values.SelectMany(v => v).Select(v => v.UploadedByUserId).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => uploaderIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new DocActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        var orgIds = sites.Select(s => s.OrganizationId).Distinct().ToList();
        var orgNames = await db.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name, ct);

        // Comments are kept by page address, which has the site's slug; only those in products the caller can see count.
        var visibleProjects = await AccessService.VisibleProjectsAsync(currentUser, db, ct) ?? [];
        var projects = visibleProjects.Select(v => v.Project.Id).ToList();
        var comments = (await db.Annotations.AsNoTracking().WithoutHidden(await AccessService.HiddenFeaturesAsync(currentUser, db, visibleProjects, ct))
                .Where(a => a.DeletedAt == null && orgIds.Contains(a.OrganizationId) && projects.Contains(a.ProjectId) && a.PageUrl.Contains("/sites/"))
                .Select(a => new { a.PageUrl, a.Status, a.UpdatedAt }).ToListAsync(ct))
            .Select(a => (Slug: SlugInUrl().Match(a.PageUrl) is { Success: true } m ? m.Groups[1].Value : null, a.Status, a.UpdatedAt))
            .Where(a => a.Slug is not null)
            .GroupBy(a => a.Slug!)
            .ToDictionary(g => g.Key, g => g.ToList());

        var list = sites.Select(s =>
        {
            var mine = versions.GetValueOrDefault(s.DocId) ?? [];
            var live = mine.FirstOrDefault(v => v.Number == s.LiveVersion);
            var latest = mine.MaxBy(v => v.Number);
            var onSite = comments.GetValueOrDefault(s.Slug) ?? [];
            var lastActivity = new[] { s.CreatedAt, latest?.CreatedAt ?? DateTime.MinValue, onSite.Count > 0 ? onSite.Max(c => c.UpdatedAt) : DateTime.MinValue }.Max();
            return new HostedSiteSummaryResponse(
                s.DocId, s.OrganizationId, orgNames.GetValueOrDefault(s.OrganizationId) ?? "", s.Title, s.Folder, s.Description, SitePolicy.Prefix(s.Slug),
                live?.Number, live?.ScanStatus, live?.FileCount ?? 0, live?.Bytes ?? 0,
                latest is null ? null : people.GetValueOrDefault(latest.UploadedByUserId), latest?.CreatedAt,
                onSite.Count(c => c.Status == AnnotationStatus.Open), onSite.Count(c => c.Status == AnnotationStatus.Resolved), lastActivity, s.Icon, s.Color, s.ProjectId);
        }).OrderByDescending(s => s.LastActivityAt).ToList();
        return TypedResults.Ok(list);
    }
}

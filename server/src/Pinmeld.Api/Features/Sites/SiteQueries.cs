using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Sites;

/// <summary>
/// Reading hosted sites: every one a person can see, and one with its versions.
/// </summary>
internal static class SiteQueries
{
    internal static async Task<IResult> ListAsync(CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var userId = currentUser.Id!.Value;
        // The sites first, then their docs: joined, SQLite may read every doc there is to find the few that are sites.
        var all = await db.HostedSites.AsNoTracking().Select(s => new { s.DocId, s.OrganizationId, s.Slug, s.Description, s.LiveVersion }).ToListAsync(ct);
        var visible = await DocAccess.VisibleAsync(db, userId, [.. all.Select(s => s.DocId)], ct);
        var docs = await db.Docs.AsNoTracking().Where(d => visible.Contains(d.Id) && d.DeletedAt == null && d.Kind == DocKinds.Site)
            .Select(d => new { d.Id, d.Title, d.Folder, d.Icon, d.Color, d.CreatedAt, d.ProjectId }).ToListAsync(ct);
        var sites = all.Join(docs, s => s.DocId, d => d.Id, (s, d) => new
        {
            s.DocId, s.OrganizationId, s.Slug, s.Description, s.LiveVersion, d.Title, d.Folder, d.Icon, d.Color, d.CreatedAt, d.ProjectId,
        }).ToList();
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
            .Select(a => (Slug: HostedSite.SlugIn(a.PageUrl), a.Status, a.UpdatedAt))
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
                s.DocId, s.OrganizationId, orgNames.GetValueOrDefault(s.OrganizationId) ?? "", s.Title, s.Folder, s.Description, HostedSite.PathOf(s.Slug),
                live?.Number, live?.ScanStatus, live?.FileCount ?? 0, live?.Bytes ?? 0,
                latest is null ? null : people.GetValueOrDefault(latest.UploadedByUserId), latest?.CreatedAt,
                onSite.Count(c => c.Status == AnnotationStatus.Open), onSite.Count(c => c.Status == AnnotationStatus.Resolved), lastActivity, s.Icon, s.Color, s.ProjectId);
        }).OrderByDescending(s => s.LastActivityAt).ToList();
        return TypedResults.Ok(list);
    }

    /* ------------------------------------------------------------------ the API */

    internal static async Task<IResult> GetAsync(Guid docId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (await SiteAsync(docId, Permission.View, access, db, ct) is { Denied: { } denied })
        {
            return denied;
        }

        var check = await access.CheckDocAsync(docId.AsDoc(), Permission.Comment, ct);
        return TypedResults.Ok(await ResponseAsync(docId, check.IsAllowed, db, ct));
    }

    /// <summary>The site (null with the answer to give when the caller can't do <paramref name="permission"/> on it).</summary>
    internal static async Task<(HostedSite? Site, IResult? Denied)> SiteAsync(Guid docId, Permission permission, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var site = await db.HostedSites.AsNoTracking()
            .Where(s => s.DocId == docId && db.Docs.Any(d => d.Id == docId && d.DeletedAt == null && d.Kind == DocKinds.Site)).SingleOrDefaultAsync(ct);
        if (site is null)
        {
            return (null, TypedResults.NotFound());
        }

        var check = await access.CheckDocAsync(docId.AsDoc(), permission, ct);
        return check.IsAllowed ? (site, null) : (null, check.Denied!);
    }

    internal static async Task<SiteResponse> ResponseAsync(Guid docId, bool canUpload, PinmeldDbContext db, CancellationToken ct)
    {
        var site = await db.HostedSites.AsNoTracking().SingleAsync(s => s.DocId == docId, ct);
        var versions = await db.SiteVersions.AsNoTracking().Where(v => v.DocId == docId).OrderByDescending(v => v.Number).ToListAsync(ct);
        var userIds = versions.Select(v => v.UploadedByUserId).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => new DocActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        return new SiteResponse(HostedSite.PathOf(site.Slug), site.LiveVersion, [.. versions.Select(v => new SiteVersionResponse(
            v.Number, v.FileCount, v.Bytes, v.ScanStatus, Order(JsonSerializer.Deserialize<List<SiteFinding>>(v.Findings, JsonSerializerOptions.Web) ?? []),
            JsonSerializer.Deserialize<List<string>>(v.ExternalHosts, JsonSerializerOptions.Web) ?? [],
            people.GetValueOrDefault(v.UploadedByUserId) ?? new DocActor(v.UploadedByUserId, "Someone"), v.CreatedAt, v.Number == site.LiveVersion))], canUpload, site.Description)
        {
            Figma = await FigmaSource.OfAsync(db, docId, ct),
        };
    }

    internal static List<SiteFindingResponse> Order(IEnumerable<SiteFinding> findings) =>
    [
        .. findings.OrderBy(f => f.Severity switch
        {
            SiteFindingSeverity.Refused => 0, SiteFindingSeverity.Blocked => 1, SiteFindingSeverity.Warning => 2, _ => 3,
        }).Select(f => new SiteFindingResponse(f.Severity, f.Title, f.Detail, f.Link)),
    ];
}

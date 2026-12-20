using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Live;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Docs;

/// <summary>
/// The graph of an organisation's docs and comments, and how they link to each other.
/// </summary>
internal static class DocGraph
{
    /// <summary>The most comments shown around one hosted site in the graph (the newest).</summary>
    internal const int MaxSiteComments = 200;

    internal static async Task<IResult> GraphAsync(
        Guid orgId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocActivity activity, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
        var docs = await scope.Filter(db.Docs.AsNoTracking()).Where(d => d.DeletedAt == null)
            .Select(d => new { d.Id, d.Title, d.Folder, d.Icon, d.Color, d.Kind }).ToListAsync(ct);
        var docIds = docs.Select(d => d.Id).ToHashSet();

        // Only links from docs the caller can see (and from comments, checked below), so hidden docs don't show through their links.
        var links = (await db.DocLinks.AsNoTracking().Where(l => l.OrganizationId == orgId).ToListAsync(ct))
            .Where(l => l.SourceDocId is not { } source || docIds.Contains(source)).ToList();

        // Comments only appear if the caller can see them.
        var visibleProjects = (await AccessService.VisibleProjectsAsync(currentUser, db, ct) ?? []).Select(v => v.Project.Id).ToHashSet();
        var hiddenFeatures = await access.GetHiddenFeaturesAsync(orgId.AsOrganization(), ct);
        var commentIds = links.Select(l => l.SourceAnnotationId ?? l.TargetAnnotationId).OfType<Guid>().Distinct().ToList();

        // Hosted sites link to the comments left on their pages (comments are kept by page address, which has the site's slug).
        var siteDocs = docs.Where(d => d.Kind == DocKinds.Site).Select(d => d.Id).ToList();
        var sites = siteDocs.Count == 0 ? [] : await db.HostedSites.AsNoTracking().Where(s => siteDocs.Contains(s.DocId)).Select(s => new { s.DocId, s.Slug }).ToListAsync(ct);
        var siteComments = new List<(Guid DocId, Guid AnnotationId)>();
        if (sites.Count > 0)
        {
            var bySlug = (await db.Annotations.AsNoTracking().WithoutHidden(hiddenFeatures)
                .Where(a => a.OrganizationId == orgId && a.DeletedAt == null && a.PageUrl.Contains("/sites/") && visibleProjects.Contains(a.ProjectId))
                .OrderByDescending(a => a.CreatedAt).Select(a => new { a.Id, a.PageUrl }).ToListAsync(ct))
                .ToLookup(a => HostedSite.SlugIn(a.PageUrl), a => a.Id);
            siteComments.AddRange(sites.SelectMany(site => bySlug[site.Slug].Take(MaxSiteComments).Select(id => (site.DocId, id))));
        }

        commentIds = [.. commentIds.Union(siteComments.Select(c => c.AnnotationId))];
        var comments = await db.Annotations.AsNoTracking().WithoutHidden(hiddenFeatures)
            .Where(a => commentIds.Contains(a.Id) && a.DeletedAt == null && a.OrganizationId == orgId)
            .Select(a => new { a.Id, a.Body, a.ProjectId }).ToListAsync(ct);
        comments = [.. comments.Where(c => visibleProjects.Contains(c.ProjectId))];

        var busy = await activity.OfAsync(db, docIds, ct);
        var nodes = docs.Select(d => new DocGraphNode(
                $"d:{d.Id}", "doc", d.Title, d.Id, null, d.Folder, d.Icon, d.Color, d.Kind == DocKinds.Board, d.Kind == DocKinds.Kanban, d.Kind == DocKinds.Site,
                busy.GetValueOrDefault(d.Id)?.Views ?? 0, busy.GetValueOrDefault(d.Id)?.Edits ?? 0))
            .Concat(comments.Select(c => new DocGraphNode($"c:{c.Id}", "comment", DocQueries.Preview(c.Body, 60), null, c.Id, null)))
            .ToList();
        var ids = nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var edges = links
            .Select(l => new DocGraphEdge(
                l.SourceDocId is { } sd ? $"d:{sd}" : $"c:{l.SourceAnnotationId}",
                l.TargetDocId is { } td ? $"d:{td}" : l.TargetAnnotationId is { } ta ? $"c:{ta}" : ""))
            .Concat(siteComments.Select(c => new DocGraphEdge($"d:{c.DocId}", $"c:{c.AnnotationId}")))
            .Where(e => ids.Contains(e.Source) && ids.Contains(e.Target) && e.Source != e.Target)
            .Distinct()
            .ToList();
        return TypedResults.Ok(new DocGraphResponse(nodes, edges));
    }
}

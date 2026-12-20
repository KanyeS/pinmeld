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
/// The #tags in docs' text: which docs have which, and each tag's icon and colour.
/// </summary>
internal static class DocTags
{
    internal static async Task<IResult> ListAsync(Guid orgId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
        var ids = await scope.Filter(db.Docs.AsNoTracking()).Where(d => d.DeletedAt == null).Select(d => d.Id).ToListAsync(ct);
        return TypedResults.Ok(await CountsAsync(db, orgId, ids.ToHashSet(), ct));
    }

    /// <summary>Every tag in use in <paramref name="docIds"/> (the docs the caller can see), most used first, with its icon and colour.</summary>
    internal static async Task<List<DocTagCountResponse>> CountsAsync(PinmeldDbContext db, Guid orgId, IReadOnlySet<Guid> docIds, CancellationToken ct)
    {
        var counts = (await db.DocTags.AsNoTracking().Where(t => t.OrganizationId == orgId).Select(t => new { t.DocId, t.Tag }).ToListAsync(ct))
            .Where(t => docIds.Contains(t.DocId)).GroupBy(t => t.Tag)
            .Select(g => new { Tag = g.Key, Count = g.Count() }).ToList();
        var styles = await db.DocTagStyles.AsNoTracking().Where(l => l.OrganizationId == orgId).ToDictionaryAsync(l => l.Tag, ct);
        return [.. counts
            .Select(c => styles.TryGetValue(c.Tag, out var style)
                ? new DocTagCountResponse(c.Tag, c.Count, style.Icon, style.Color)
                : new DocTagCountResponse(c.Tag, c.Count))
            .OrderByDescending(t => t.Count).ThenBy(t => t.Tag, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Sets a tag's icon and colour, for the whole organisation. The tag doesn't have to be in use yet (someone may be
    /// about to add it). Both empty removes the style.
    /// </summary>
    internal static async Task<IResult> SetStyleAsync(Guid orgId, string tag, DocAppearanceRequest request, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var name = DocAppearance.NormalizeTag(tag, out var tagError);
        var icon = DocAppearance.NormalizeIcon(request.Icon, out var iconError);
        var color = DocAppearance.NormalizeColor(request.Color, out var colorError);
        if (tagError is not null || iconError is not null || colorError is not null)
        {
            return tagError is not null ? DocNames.Invalid("tag", tagError) : iconError is not null ? DocNames.Invalid("icon", iconError) : DocNames.Invalid("color", colorError!);
        }

        var style = await db.DocTagStyles.SingleOrDefaultAsync(l => l.OrganizationId == orgId && l.Tag == name, ct);
        if (icon is null && color is null)
        {
            if (style is not null)
            {
                db.DocTagStyles.Remove(style);
            }
        }
        else
        {
            if (style is null)
            {
                style = new DocTagStyle { OrganizationId = orgId, Tag = name! };
                db.DocTagStyles.Add(style);
            }

            style.Icon = icon;
            style.Color = color;
        }

        await db.SaveChangesAsync(ct);
        var count = await db.DocTags.CountAsync(t => t.OrganizationId == orgId && t.Tag == name, ct);
        return TypedResults.Ok(new DocTagCountResponse(name!, count, icon, color));
    }

    internal static async Task<Dictionary<Guid, List<string>>> ByDocAsync(PinmeldDbContext db, Guid orgId, CancellationToken ct) =>
        (await db.DocTags.AsNoTracking().Where(t => t.OrganizationId == orgId).ToListAsync(ct))
            .GroupBy(t => t.DocId).ToDictionary(g => g.Key, g => g.Select(t => t.Tag).Order(StringComparer.Ordinal).ToList());
}

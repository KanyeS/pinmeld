using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.SiteMaps;

/// <summary>
/// PageSpeed audits of a map's pages.
/// </summary>
internal static class SiteMapAudits
{
    /* ------------------------------------------------------------------ PageSpeed Insights */

    internal static async Task<IResult> ListAsync(Guid docId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var (_, denied) = await SiteMapQueries.MapAsync(docId, Permission.View, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var audits = await db.SiteMapAudits.AsNoTracking().Where(a => a.DocId == docId).OrderByDescending(a => a.CreatedAt).Take(500).ToListAsync(ct);
        return TypedResults.Ok(await AuditResponsesAsync(audits, db, ct));
    }

    internal static async Task<IResult> AuditAsync(
        Guid docId, StartSiteMapAuditRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IPageSpeedClient pageSpeed,
        TimeProvider clock, CancellationToken ct)
    {
        var (_, denied) = await SiteMapQueries.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var strategy = request.Strategy;
        if (strategy is not ("mobile" or "desktop"))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["strategy"] = ["The strategy is mobile or desktop."] });
        }

        // Only the map's own pages: Pinmeld doesn't audit addresses for anyone who asks.
        if (SiteMapRuns.ParseUrl(request.Url) is not { } url || !await db.SiteMapPages.AnyAsync(p => db.SiteMapRuns.Where(r => r.DocId == docId).Select(r => r.Id).Contains(p.RunId) && p.Url == SiteMapRuns.Clean(url), ct))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["url"] = ["Choose one of the map's pages."] });
        }

        PageSpeedResult result;
        try
        {
            result = await pageSpeed.AuditAsync(SiteMapRuns.Clean(url), strategy, ct);
        }
        catch (Exception ex) when (ex is PageSpeedException or HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: "PageSpeed Insights couldn't audit the page.",
                detail: ex is PageSpeedException ? ex.Message : "It didn't answer in time, or its answer couldn't be read. Is the page public?");
        }

        var audit = new SiteMapAudit
        {
            DocId = docId, Url = SiteMapRuns.Clean(url), Strategy = strategy, RequestedByUserId = currentUser.Id!.Value, CreatedAt = clock.GetUtcNow().UtcDateTime,
            Scores = JsonSerializer.Serialize(result.Scores, JsonSerializerOptions.Web), Lab = JsonSerializer.Serialize(result.Lab, JsonSerializerOptions.Web),
            Field = result.Field is null ? null : JsonSerializer.Serialize(result.Field, JsonSerializerOptions.Web),
        };
        db.SiteMapAudits.Add(audit);
        await db.SaveChangesAsync(ct);
        var old = await db.SiteMapAudits.Where(a => a.DocId == docId && a.Url == audit.Url && a.Strategy == strategy)
            .OrderByDescending(a => a.CreatedAt).Skip(SiteMapAudit.Keep).ToListAsync(ct);
        db.SiteMapAudits.RemoveRange(old);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/docs/{docId}/sitemap/audits", (await AuditResponsesAsync([audit], db, ct))[0]);
    }

    private static async Task<List<SiteMapAuditResponse>> AuditResponsesAsync(IReadOnlyList<SiteMapAudit> audits, PinmeldDbContext db, CancellationToken ct)
    {
        var userIds = audits.Select(a => a.RequestedByUserId).Distinct().ToList();
        var people = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new DocActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        return [.. audits.Select(a => new SiteMapAuditResponse(a.Id, a.Url, a.Strategy,
            SiteMapQueries.ReadOne<PageSpeedScores>(a.Scores) ?? new PageSpeedScores(null, null, null, null), SiteMapQueries.ReadOne<PageSpeedLab>(a.Lab) ?? new PageSpeedLab(null, null, null, null, null),
            SiteMapQueries.ReadOne<PageSpeedField>(a.Field), people.GetValueOrDefault(a.RequestedByUserId) ?? new DocActor(a.RequestedByUserId, "Someone"), a.CreatedAt))];
    }
}

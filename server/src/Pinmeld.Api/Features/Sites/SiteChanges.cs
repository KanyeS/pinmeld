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
using Pinmeld.Api.Features.Media;
using Pinmeld.Api.Features.Storage;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Sites;

/// <summary>
/// Changing a hosted site: which version is live, and what it says about itself.
/// </summary>
internal static class SiteChanges
{
    internal static async Task<IResult> MakeLiveAsync(Guid docId, int number, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (await SiteQueries.SiteAsync(docId, Permission.Comment, access, db, ct) is { Denied: { } denied })
        {
            return denied;
        }

        var version = await db.SiteVersions.AsNoTracking().SingleOrDefaultAsync(v => v.DocId == docId && v.Number == number, ct);
        if (version is null)
        {
            return TypedResults.NotFound();
        }

        if (version.ScanStatus == SiteScanStatuses.Blocked)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "That version was blocked by the checks at upload, so it can't be served.");
        }

        var site = await db.HostedSites.SingleAsync(s => s.DocId == docId, ct);
        site.LiveVersion = number;
        var doc = await db.Docs.SingleAsync(d => d.Id == docId, ct);
        doc.Content = SiteKind.Summary(site, version);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await SiteQueries.ResponseAsync(docId, true, db, ct));
    }

    internal static async Task<IResult> SetDescriptionAsync(
        Guid docId, SiteDescriptionRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock,
        CancellationToken ct)
    {
        if (await SiteQueries.SiteAsync(docId, Permission.Comment, access, db, ct) is { Denied: { } denied })
        {
            return denied;
        }

        var description = (request.Description ?? "").Trim();
        if (description.Length > HostedSite.MaxDescriptionLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["description"] = [$"A description can be at most {HostedSite.MaxDescriptionLength} characters."],
            });
        }

        var site = await db.HostedSites.SingleAsync(s => s.DocId == docId, ct);
        site.Description = description;
        var live = site.LiveVersion is { } n ? await db.SiteVersions.AsNoTracking().SingleOrDefaultAsync(v => v.DocId == docId && v.Number == n, ct) : null;
        var doc = await db.Docs.SingleAsync(d => d.Id == docId, ct);
        doc.Content = SiteKind.Summary(site, live);
        doc.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        doc.UpdatedByUserId = currentUser.Id!.Value;
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await SiteQueries.ResponseAsync(docId, true, db, ct));
    }
}

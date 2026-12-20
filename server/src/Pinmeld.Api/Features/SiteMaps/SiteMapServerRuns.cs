using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.SiteMaps;

/// <summary>
/// Runs on Pinmeld's server: queueing and stopping one, and the sites the server may crawl.
/// </summary>
internal static partial class SiteMapServerRuns
{
    /// <summary>A queued run the crawler hasn't taken for this long is given up on.</summary>
    internal static readonly TimeSpan QueueTimeout = TimeSpan.FromHours(6);

    internal static async Task<IResult> QueueAsync(
        Guid docId, StartServerSiteMapRunRequest request, HttpContext http, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        IOptions<SiteMapOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var (_, denied) = await SiteMapQueries.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (!options.Value.CrawlerEnabled)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This Pinmeld doesn't have a crawler set up.",
                detail: "Run the map from the extension instead, or ask the server's administrator to set up the crawler.");
        }

        var maxPages = request.MaxPages ?? SiteMapRuns.DefaultMaxPages;
        if (maxPages is < 1 or > SiteMapRun.MaxPagesLimit)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["maxPages"] = [$"A run visits 1 to {SiteMapRun.MaxPagesLimit} pages."] });
        }

        var map = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        if (map.StartUrl.Length == 0)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["startUrl"] = ["Set the address the map starts at first."] });
        }

        map.ServerOrigin = McpResource.Origin(http.Request);
        map.VerifyToken ??= NewToken();
        var (run, problem) = await EnqueueAsync(map, maxPages, currentUser.Id!.Value, db, clock, ct);
        if (problem is not null)
        {
            return problem;
        }

        return TypedResults.Created($"/api/docs/{docId}/sitemap/runs/{run!.Id}", (await SiteMapQueries.RunResponsesAsync([run], db, clock, ct))[0]);
    }

    internal static async Task<IResult> StopAsync(Guid docId, Guid runId, AccessService access, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var (_, denied) = await SiteMapQueries.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var run = await db.SiteMapRuns.SingleOrDefaultAsync(r => r.Id == runId && r.DocId == docId && r.OnServer, ct);
        if (run is null)
        {
            return TypedResults.NotFound();
        }

        if (run.Status == SiteMapRunStatuses.Queued)
        {
            run.Status = SiteMapRunStatuses.Stopped;
            run.Note = "Stopped before it started.";
            run.FinishedAt = clock.GetUtcNow().UtcDateTime;
        }
        else if (run.Status == SiteMapRunStatuses.Running)
        {
            run.StopRequested = true;
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok((await SiteMapQueries.RunResponsesAsync([run], db, clock, ct))[0]);
    }

    /// <summary>Queues a server run of the map, unless one is already queued or running.</summary>
    internal static async Task<(SiteMapRun? Run, IResult? Problem)> EnqueueAsync(
        SiteMap map, int maxPages, Guid userId, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var busy = await db.SiteMapRuns.AnyAsync(r => r.DocId == map.DocId && r.OnServer
            && (r.Status == SiteMapRunStatuses.Queued || (r.Status == SiteMapRunStatuses.Running && r.ClaimedAt > now - SiteMapQueries.Silent)), ct);
        if (busy)
        {
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "The server is already running this map."));
        }

        var run = new SiteMapRun
        {
            DocId = map.DocId, StartUrl = map.StartUrl, MaxPages = maxPages, StartedByUserId = userId, StartedAt = now, OnServer = true,
            Status = SiteMapRunStatuses.Queued, Screenshots = map.TakeScreenshots,
        };
        db.SiteMapRuns.Add(run);
        await db.SaveChangesAsync(ct);
        await SiteMapRuns.PruneRunsAsync(map.DocId, db, ct);
        return (run, null);
    }

    /* ------------------------------------------------------------------ helpers */

    /// <summary>A hosted site of the same organisation that the address is in: its folder (<c>{origin}/sites/{slug}/</c>) and live version.</summary>
    internal sealed record SiteToCrawl(Guid DocId, string Folder, int Version);

    internal static async Task<SiteToCrawl?> HostedSiteAsync(Uri start, IReadOnlyCollection<string> ownOrigins, Guid organizationId, PinmeldDbContext db, CancellationToken ct)
    {
        var origin = $"{start.Scheme}://{start.Authority}";
        var match = SitePath().Match(start.AbsolutePath);
        if (!ownOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase) || !match.Success)
        {
            return null;
        }

        var slug = match.Groups[1].Value;
        var site = await db.HostedSites.AsNoTracking()
            .Where(s => s.Slug == slug && s.LiveVersion != null
                && db.Docs.Any(d => d.Id == s.DocId && d.DeletedAt == null && d.Kind == DocKinds.Site && d.OrganizationId == organizationId))
            .Select(s => new { s.DocId, s.LiveVersion }).SingleOrDefaultAsync(ct);
        return site is null ? null : new SiteToCrawl(site.DocId, $"{origin}{HostedSite.PathOf(slug)}", site.LiveVersion!.Value);
    }

    /// <summary>Pinmeld's own addresses: this request's, the map's last, and the configured public address.</summary>
    internal static List<string> OwnOrigins(HttpContext? http, SiteMapOptions options, SiteMap map, IConfiguration? configuration = null)
    {
        var origins = new List<string>();
        if (http is not null)
        {
            origins.Add(McpResource.Origin(http.Request));
        }

        if (map.ServerOrigin is { Length: > 0 } server)
        {
            origins.Add(server);
        }

        var configured = configuration?["Pinmeld:PublicUrl"] ?? http?.RequestServices.GetService<IConfiguration>()?["Pinmeld:PublicUrl"];
        if (Uri.TryCreate(configured, UriKind.Absolute, out var publicUrl))
        {
            origins.Add($"{publicUrl.Scheme}://{publicUrl.Authority}");
        }

        return origins;
    }

    /// <summary>When the map's schedule next runs after <paramref name="after"/> (UTC); null without a schedule.</summary>
    internal static DateTime? NextRun(SiteMap map, DateTime after)
    {
        if (map.Schedule == SiteMapSchedules.None || !TimeZoneInfo.TryFindSystemTimeZoneById(map.ScheduleTimeZone, out var zone))
        {
            return null;
        }

        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(after, DateTimeKind.Utc), zone);
        for (var day = 0; day <= 8; day++)
        {
            var date = local.Date.AddDays(day);
            if (map.Schedule == SiteMapSchedules.Weekly && (int)date.DayOfWeek != map.ScheduleDay)
            {
                continue;
            }

            var at = date.AddMinutes(map.ScheduleMinute);
            // A time skipped by a clock change runs an hour later.
            if (zone.IsInvalidTime(at))
            {
                at = at.AddHours(1);
            }

            var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(at, DateTimeKind.Unspecified), zone);
            if (utc > after)
            {
                return utc;
            }
        }

        return null;
    }

    internal static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    [GeneratedRegex("^/sites/([0-9a-f]{32})/")]
    private static partial Regex SitePath();
}

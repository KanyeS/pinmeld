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
/// A site map's runs: starting one, storing what it finds as it goes, and finishing it.
/// </summary>
internal static class SiteMapRuns
{
    public const int DefaultMaxPages = 200;
    public const int MaxPagesPerBatch = 50;

    /* ------------------------------------------------------------------ crawling */

    internal static async Task<IResult> StartAsync(
        Guid docId, StartSiteMapRunRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var (_, denied) = await SiteMapQueries.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (ParseUrl(request.StartUrl) is not { } start)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["startUrl"] = ["Give an http or https address."] });
        }

        var maxPages = request.MaxPages ?? DefaultMaxPages;
        if (maxPages is < 1 or > SiteMapRun.MaxPagesLimit)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["maxPages"] = [$"A run visits 1 to {SiteMapRun.MaxPagesLimit} pages."] });
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var map = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        map.StartUrl = Clean(start);

        // One run at a time from the extension: an earlier one still marked running has been left behind. (The server's runs
        // are the crawler's to finish.)
        foreach (var running in await db.SiteMapRuns.Where(r => r.DocId == docId && r.Status == SiteMapRunStatuses.Running && !r.OnServer).ToListAsync(ct))
        {
            running.Status = SiteMapRunStatuses.Stopped;
            running.Note = "A newer run started.";
            running.FinishedAt = now;
        }

        var run = new SiteMapRun
        {
            DocId = docId, StartUrl = map.StartUrl, MaxPages = maxPages, StartedByUserId = currentUser.Id!.Value, StartedAt = now, Screenshots = map.TakeScreenshots,
        };
        db.SiteMapRuns.Add(run);
        await db.SaveChangesAsync(ct);
        await PruneRunsAsync(docId, db, ct);
        return TypedResults.Created($"/api/docs/{docId}/sitemap/runs/{run.Id}", (await SiteMapQueries.RunResponsesAsync([run], db, clock, ct))[0]);
    }

    internal static async Task<IResult> AddPagesAsync(
        Guid docId, Guid runId, SiteMapPagesRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var (run, denied) = await RunOfOwnAsync(docId, runId, access, currentUser, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (await StorePagesAsync(run!, request, db, clock, ct) is { } problem)
        {
            return problem;
        }

        var tracked = await db.SiteMapRuns.AsNoTracking().SingleAsync(r => r.Id == runId, ct);
        return TypedResults.Ok((await SiteMapQueries.RunResponsesAsync([tracked], db, clock, ct))[0]);
    }

    /// <summary>Keeps the newest <see cref="SiteMap.KeepRuns"/> runs of a map; older ones go with their pages.</summary>
    internal static async Task PruneRunsAsync(Guid docId, PinmeldDbContext db, CancellationToken ct)
    {
        var old = await db.SiteMapRuns.Where(r => r.DocId == docId).OrderByDescending(r => r.StartedAt).Skip(SiteMap.KeepRuns).Select(r => r.Id).ToListAsync(ct);
        if (old.Count > 0)
        {
            await db.SiteMapPages.Where(p => old.Contains(p.RunId)).ExecuteDeleteAsync(ct);
            await db.SiteMapCheckMarks.Where(m => m.DocId == docId && old.Contains(m.RunId)).ExecuteDeleteAsync(ct);
            await db.SiteMapRuns.Where(r => old.Contains(r.Id)).ExecuteDeleteAsync(ct);
        }
    }

    /// <summary>Stores a batch of a running run's pages, from the extension or the server's crawler; a problem when it can't.</summary>
    internal static async Task<IResult?> StorePagesAsync(SiteMapRun run, SiteMapPagesRequest request, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (request.Pages.Count > MaxPagesPerBatch)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["pages"] = [$"Send at most {MaxPagesPerBatch} pages at a time."] });
        }

        var runId = run.Id;
        var docId = run.DocId;
        var start = new Uri(run.StartUrl);
        var now = clock.GetUtcNow().UtcDateTime;
        var incoming = new Dictionary<string, SiteMapPageRequest>(StringComparer.Ordinal);
        foreach (var page in request.Pages)
        {
            if (ParseUrl(page.Url) is not { } url || !SiteMapFindings.SameSite(start, url))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["pages"] = [$"Pages must be on {start.Scheme}://{start.Authority}."] });
            }

            incoming[Clean(url)] = page;
        }

        var keys = incoming.Keys.ToList();
        var existing = await db.SiteMapPages.Where(p => p.RunId == runId && keys.Contains(p.Url)).ToDictionaryAsync(p => p.Url, StringComparer.Ordinal, ct);
        var count = await db.SiteMapPages.CountAsync(p => p.RunId == runId, ct);
        if (count + incoming.Keys.Count(k => !existing.ContainsKey(k)) > run.MaxPages)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: $"This run is limited to {run.MaxPages} pages.");
        }

        foreach (var (url, page) in incoming)
        {
            if (!existing.TryGetValue(url, out var row))
            {
                row = new SiteMapPage { RunId = runId, DocId = docId, Url = url, Route = "", CrawledAt = now };
                db.SiteMapPages.Add(row);
            }

            row.Route = Truncate(page.Route, SiteMap.MaxUrlLength);
            row.FinalUrl = ParseUrl(page.FinalUrl) is { } final && Clean(final) != url ? Truncate(final.AbsoluteUri, SiteMap.MaxUrlLength) : null;
            row.Status = page.Status is >= 100 and < 600 ? page.Status : null;
            row.Title = Truncate(page.Title?.Trim() ?? "", SiteMapPage.MaxTitleLength);
            row.Depth = Math.Clamp(page.Depth, 0, run.MaxPages);
            row.Error = page.Error is { Length: > 0 } error ? Truncate(error, SiteMapPage.MaxErrorLength) : null;
            row.Links = JsonSerializer.Serialize(
                (page.Links ?? [])
                    .Select(l => ParseUrl(l.Url) is { } to && SiteMapFindings.SameSite(start, to)
                        ? new SiteMapLink(Truncate(Clean(to), SiteMap.MaxUrlLength), Truncate(l.Route ?? "", SiteMap.MaxUrlLength), Truncate(l.Text?.Trim() ?? "", 200),
                            Opens(Clean(to), l.Opens))
                        : null)
                    .OfType<SiteMapLink>().DistinctBy(l => l.Url, StringComparer.Ordinal).Take(SiteMapPage.MaxLinks),
                JsonSerializerOptions.Web);
            row.Skeleton = SiteMapDetails.Clean(page.Skeleton) is { } skeleton ? JsonSerializer.Serialize(skeleton, JsonSerializerOptions.Web) : null;
            row.Timing = SiteMapDetails.Clean(page.Timing) is { } timing ? JsonSerializer.Serialize(timing, JsonSerializerOptions.Web) : null;
            row.Axe = SiteMapDetails.Clean(page.Axe) is { } axe ? JsonSerializer.Serialize(axe, JsonSerializerOptions.Web) : null;
            row.AxeError = page.AxeError is { Length: > 0 } axeError ? Truncate(axeError, SiteMapPage.MaxErrorLength) : null;
            row.Clickables = JsonSerializer.Serialize(
                (page.Clickables ?? []).Take(SiteMapPage.MaxClickables)
                    .Select(c => new SiteMapClickable(Truncate(c.Text?.Trim() ?? "", 200), Truncate(c.Element ?? "", 200))),
                JsonSerializerOptions.Web);
        }

        await db.SaveChangesAsync(ct);
        var tracked = await db.SiteMapRuns.SingleAsync(r => r.Id == runId, ct);
        tracked.PageCount = await db.SiteMapPages.CountAsync(p => p.RunId == runId, ct);
        AddGroups(tracked, request.Groups);
        await db.SaveChangesAsync(ct);
        return null;
    }

    internal static async Task<IResult> FinishAsync(
        Guid docId, Guid runId, FinishSiteMapRunRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocIndexer indexer,
        Media.IMediaStore store, Storage.StorageMeter meter, TimeProvider clock, CancellationToken ct)
    {
        var (run, denied) = await RunOfOwnAsync(docId, runId, access, currentUser, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (await FinishRunAsync(run!, request, currentUser.Id!.Value, db, indexer, clock, ct) is { } problem)
        {
            return problem;
        }

        if (request.Status == SiteMapRunStatuses.Done)
        {
            await SiteMapScreenshots.DropOlderAsync(docId, runId, db, store, meter, ct);
        }

        var tracked = await db.SiteMapRuns.AsNoTracking().SingleAsync(r => r.Id == runId, ct);
        return TypedResults.Ok((await SiteMapQueries.RunResponsesAsync([tracked], db, clock, ct))[0]);
    }

    /// <summary>Finishes a running run and updates the doc's text; a problem when the status isn't one a run finishes with.</summary>
    internal static async Task<IResult?> FinishRunAsync(
        SiteMapRun run, FinishSiteMapRunRequest request, Guid actorUserId, PinmeldDbContext db, DocIndexer indexer, TimeProvider clock, CancellationToken ct)
    {
        if (request.Status is not (SiteMapRunStatuses.Done or SiteMapRunStatuses.Stopped or SiteMapRunStatuses.Failed))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["status"] = ["A run finishes as done, stopped or failed."] });
        }

        var runId = run.Id;
        var docId = run.DocId;
        var start = new Uri(run.StartUrl);
        var now = clock.GetUtcNow().UtcDateTime;
        var tracked = await db.SiteMapRuns.SingleAsync(r => r.Id == runId, ct);
        tracked.Status = request.Status;
        tracked.Capped = request.Capped;
        tracked.Note = request.Note is { Length: > 0 } note ? Truncate(note, SiteMapRun.MaxNoteLength) : null;
        tracked.SitemapUrls = JsonSerializer.Serialize(
            (request.SitemapUrls ?? []).Select(ParseUrl).OfType<Uri>().Where(u => SiteMapFindings.SameSite(start, u))
                .Select(u => Truncate(Clean(u), SiteMap.MaxUrlLength)).Distinct(StringComparer.Ordinal).Take(SiteMapRun.MaxSitemapUrls),
            JsonSerializerOptions.Web);
        tracked.FinishedAt = now;
        tracked.PageCount = await db.SiteMapPages.CountAsync(p => p.RunId == runId, ct);
        AddGroups(tracked, request.Groups);

        // The doc's text says what the latest run found, for search.
        var map = await db.SiteMaps.AsNoTracking().SingleAsync(m => m.DocId == docId, ct);
        var routing = SiteMapQueries.Routing(tracked, map);
        var routes = (await db.SiteMapPages.AsNoTracking().Where(p => p.RunId == runId).Select(p => new { p.Url, p.Route }).ToListAsync(ct))
            .Select(p => routing.Apply(p.Url, p.Route)).Distinct(StringComparer.Ordinal).Count();
        var doc = await db.Docs.SingleAsync(d => d.Id == docId, ct);
        doc.Content = SiteMapKind.Summary(tracked, routes);
        doc.UpdatedAt = now;
        doc.UpdatedByUserId = actorUserId;
        await db.SaveChangesAsync(ct);
        await indexer.IndexDocAsync(doc, ct);
        await db.SaveChangesAsync(ct);
        return null;
    }

    internal static async Task<IResult> SetRouteRulesAsync(
        Guid docId, SetSiteMapRouteRulesRequest request, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var (_, denied) = await SiteMapQueries.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (request.Rules.Count > SiteMap.MaxRouteRules)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["rules"] = [$"A map keeps at most {SiteMap.MaxRouteRules} rules."] });
        }

        var rules = SiteMapRoutes.Clean(request.Rules);
        if (rules.Count != request.Rules.DistinctBy(r => r.Parent, StringComparer.Ordinal).Count())
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["rules"] = [$"Each rule's parent is a route like /c: starting with /, no spaces or #, at most {SiteMapRoutes.MaxParentLength} characters."],
            });
        }

        var map = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        map.RouteRules = JsonSerializer.Serialize(rules, JsonSerializerOptions.Web);
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(rules);
    }

    /// <summary>A running run of the map, started by the caller, who can still edit the map.</summary>
    internal static async Task<(SiteMapRun? Run, IResult? Denied)> RunOfOwnAsync(
        Guid docId, Guid runId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var (_, denied) = await SiteMapQueries.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return (null, denied);
        }

        var run = await db.SiteMapRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.DocId == docId, ct);
        if (run is null || run.StartedByUserId != currentUser.Id || run.OnServer)
        {
            return (null, TypedResults.NotFound());
        }

        return run.Status == SiteMapRunStatuses.Running
            ? (run, null)
            : (null, TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "That run has finished."));
    }

    /// <summary>Adds what the crawl has learned so far to the run's groups.</summary>
    private static void AddGroups(SiteMapRun run, IReadOnlyList<string>? learned)
    {
        if (learned is not { Count: > 0 })
        {
            return;
        }

        var groups = SiteMapQueries.Read<string>(run.Groups).Concat(SiteMapRoutes.CleanGroups(learned)).Distinct(StringComparer.Ordinal).Take(SiteMapRun.MaxGroups);
        run.Groups = JsonSerializer.Serialize(groups, JsonSerializerOptions.Web);
    }

    /// <summary>An absolute http or https address, or null.</summary>
    internal static Uri? ParseUrl(string? value) =>
        value is { Length: > 0 and <= SiteMap.MaxUrlLength } && Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.UserInfo.Length == 0
            ? uri
            : null;

    /// <summary>The address as pages are kept by: without its query or fragment (a <c>#/</c> route stays).</summary>
    internal static string Clean(Uri uri)
    {
        var fragment = uri.Fragment.StartsWith("#/", StringComparison.Ordinal) || uri.Fragment.StartsWith("#!/", StringComparison.Ordinal) ? uri.Fragment : "";
        return $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath}{fragment}";
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>A link's full addresses, kept only where they're the linked page with a query: nowhere else.</summary>
    private static List<string>? Opens(string url, IReadOnlyList<string>? opens)
    {
        var kept = (opens ?? [])
            .Select(o => ParseUrl(o) is { } uri && uri.Query.Length > 1 && Clean(uri) == url && uri.AbsoluteUri.Length <= SiteMap.MaxUrlLength ? uri.AbsoluteUri : null)
            .OfType<string>().Distinct(StringComparer.Ordinal).Take(SiteMapLink.MaxOpens).ToList();
        return kept.Count > 0 ? kept : null;
    }
}

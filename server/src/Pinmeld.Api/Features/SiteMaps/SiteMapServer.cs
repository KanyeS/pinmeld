using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.SiteMaps;

/// <param name="Kind">none, daily or weekly.</param>
/// <param name="Day">For weekly runs: 0 (Sunday) to 6.</param>
/// <param name="Minute">The time of day, in minutes from midnight (0 to 1439) in <paramref name="TimeZone"/>.</param>
/// <param name="TimeZone">An IANA time zone, like Australia/Sydney.</param>
/// <param name="MaxPages">At most this many pages a run (1 to 2000).</param>
public sealed record SiteMapScheduleSettings(
    [property: AllowedValues("none", "daily", "weekly")] string Kind, int Day, int Minute, string TimeZone, int MaxPages);

/// <summary>How the server's crawler signs in to the site. Secrets are never sent back: only whether they're set.</summary>
/// <param name="Kind">none, form (a test account's sign-in form) or header (a header the site accepts as a sign-in).</param>
public sealed record SiteMapLoginResponse(
    [property: AllowedValues("none", "form", "header")] string Kind, string? Url, string? Username, bool HasPassword, bool HasTotp, string? HeaderName,
    bool HasHeaderValue);

/// <param name="Available">Whether this Pinmeld has a crawler set up (otherwise maps run only from the extension).</param>
/// <param name="StartUrl">Where server runs start: the map's site.</param>
/// <param name="Hosted">The site is one of Pinmeld's hosted sites: it needs no verification or sign-in.</param>
/// <param name="VerifyUrl">Where the site must publish <paramref name="VerifyLine"/> before the server crawls it.</param>
/// <param name="NextRunAt">When the next scheduled run starts.</param>
public sealed record SiteMapServerResponse(
    bool Available, string StartUrl, bool Hosted, string? VerifyUrl, string VerifyLine, SiteMapScheduleSettings Schedule, SiteMapLoginResponse Login,
    DateTime? NextRunAt);

/// <summary>Secrets: leave one out (null) to keep it, or send it empty to remove it.</summary>
/// <param name="Kind">none, form or header.</param>
/// <param name="Url">For a form: the sign-in page, on the map's site.</param>
/// <param name="Totp">A TOTP secret in base32, for sites that ask for a one-time code.</param>
public sealed record SetSiteMapLoginRequest(
    [property: AllowedValues("none", "form", "header")] string Kind, string? Url = null, string? Username = null, string? Password = null, string? Totp = null,
    string? HeaderName = null, string? HeaderValue = null);

/// <param name="StartUrl">Where server runs start; left out, the map's current site.</param>
public sealed record SetSiteMapServerRequest(SiteMapScheduleSettings Schedule, SetSiteMapLoginRequest Login, string? StartUrl = null);

/// <param name="MaxPages">At most this many pages (1 to 2000; 200 when left out).</param>
public sealed record StartServerSiteMapRunRequest(int? MaxPages = null);

/// <summary>A cookie the crawler sets before it starts: a hosted site's visit pass.</summary>
public sealed record CrawlerCookie(string Name, string Value, string Url);

/// <param name="Kind">form or header.</param>
public sealed record CrawlerLogin(
    [property: AllowedValues("form", "header")] string Kind, string? Url, string? Username, string? Password, string? Totp, string? HeaderName,
    string? HeaderValue);

/// <summary>A run for the crawler.</summary>
/// <param name="Scope">Only addresses that start with this are followed (a hosted site's folder).</param>
/// <param name="Dismiss">CSS selectors of the site's pop-up buttons to click before reading each page.</param>
/// <param name="VerifyToken">
/// The crawler must find <c>pinmeld-site-map: {token}</c> in the site's <c>/.well-known/pinmeld.txt</c> before it crawls;
/// null for hosted sites.
/// </param>
public sealed record CrawlerJobResponse(
    Guid RunId, Guid DocId, string StartUrl, int MaxPages, string? Scope, IReadOnlyList<SiteMapRouteRule> Rules, string? VerifyToken, CrawlerLogin? Login,
    IReadOnlyList<CrawlerCookie> Cookies, bool Screenshots = false, IReadOnlyList<string>? Hide = null,
    IReadOnlyList<string>? Dismiss = null);

/// <param name="Stop">Someone asked the run to stop: finish it as stopped.</param>
public sealed record CrawlerPagesResponse(bool Stop);

/// <summary>Encrypts site maps' sign-in secrets at rest, with the server's Data Protection keys.</summary>
internal sealed class SiteMapSecrets(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("Pinmeld.SiteMaps.Login.v1");

    public string Protect(string value) => _protector.Protect(value);

    public string? Unprotect(string? value)
    {
        if (value is null)
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(value);
        }
        catch (CryptographicException)
        {
            return null; // the keys changed: as if it was never set
        }
    }
}

/// <summary>
/// A pass for the server's crawler into one hosted site's pages, which otherwise need a signed-in member. A cookie limited to
/// the site's folder, valid for a few hours, that opens the site's pages and nothing else.
/// </summary>
internal sealed class SiteCrawlPass(IDataProtectionProvider provider, TimeProvider clock)
{
    public const string CookieName = "pinmeld.crawl";
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);
    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector("Pinmeld.SiteMaps.CrawlPass.v1").ToTimeLimitedDataProtector();

    public string Issue(Guid siteDocId) => _protector.Protect(siteDocId.ToString("N"), clock.GetUtcNow() + Lifetime);

    /// <summary>Whether the request carries a pass for this site.</summary>
    public bool Allows(HttpRequest request, Guid siteDocId)
    {
        if (!request.Cookies.TryGetValue(CookieName, out var value) || value.Length is 0 or > 1000)
        {
            return false;
        }

        try
        {
            return _protector.Unprotect(value, out var expires) == siteDocId.ToString("N") && expires > clock.GetUtcNow();
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}

/// <summary>
/// Site maps run on Pinmeld's server: the crawler service (the same image, a container of its own with no access to the
/// data) crawls in headless Chromium, by hand from the map or on a schedule. Pinmeld only crawls sites that publish the
/// map's token at <c>/.well-known/pinmeld.txt</c>, and its own hosted sites; it signs in with a test account or a header.
/// </summary>
internal static partial class SiteMapServerEndpoints
{
    public const string VerifyPath = "/.well-known/pinmeld.txt";
    public const string CrawlerKeyHeader = "X-Pinmeld-Crawler-Key";

    /// <summary>A queued run the crawler hasn't taken for this long is given up on.</summary>
    internal static readonly TimeSpan QueueTimeout = TimeSpan.FromHours(6);

    public static IEndpointRouteBuilder MapSiteMapServerEndpoints(this IEndpointRouteBuilder app)
    {
        var maps = app.MapGroup("/api/docs/{docId:guid}/sitemap").WithTags("Site maps").RequireAuthorization();
        maps.MapGet("/server", GetAsync).Produces<SiteMapServerResponse>()
            .WithSummary("How the map runs on Pinmeld's server: its schedule, how it signs in, and what the site must publish (Commenter and above)");
        maps.MapPut("/server", SetAsync).Produces<SiteMapServerResponse>()
            .WithSummary("Set the map's schedule and how the server signs in to the site (Commenter and above)");
        maps.MapPost("/server-runs", QueueAsync).Produces<SiteMapRunResponse>(StatusCodes.Status201Created)
            .WithSummary("Run the map on Pinmeld's server now (Commenter and above). It waits for the crawler, then fills in as it goes.");
        maps.MapPost("/runs/{runId:guid}/stop", StopAsync).Produces<SiteMapRunResponse>()
            .WithSummary("Stop a server run (Commenter and above): a queued one at once, a running one after the page it's on");

        // The crawler service's own: no person, a key shared with it (Pinmeld:SiteMaps:CrawlerKey).
        var crawler = app.MapGroup("/api/crawler").WithTags("Crawler").AllowAnonymous().AddEndpointFilter(CrawlerKeyFilter);
        crawler.MapPost("/claim", ClaimAsync).Produces<CrawlerJobResponse>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("The crawler takes the next queued run, if any");
        crawler.MapPost("/runs/{runId:guid}/pages", CrawlerPagesAsync).Produces<CrawlerPagesResponse>()
            .WithSummary("The crawler sends a batch of the run's pages; the answer says whether to stop");
        crawler.MapPost("/runs/{runId:guid}/finish", CrawlerFinishAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("The crawler finishes the run");
        SiteMapScreenshots.Map(maps, crawler);
        SiteMapPopups.Map(maps);
        return app;
    }

    /* ------------------------------------------------------------------ people */

    internal static async Task<IResult> GetAsync(
        Guid docId, HttpContext http, AccessService access, PinmeldDbContext db, SiteMapSecrets secrets, IOptions<SiteMapOptions> options, CancellationToken ct)
    {
        var (map, denied) = await SiteMapEndpoints.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var tracked = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        if (tracked.VerifyToken is null)
        {
            tracked.VerifyToken = NewToken();
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Ok(await ResponseAsync(tracked, OwnOrigins(http, options.Value, map!), db, secrets, options.Value, ct));
    }

    internal static async Task<IResult> SetAsync(
        Guid docId, SetSiteMapServerRequest request, HttpContext http, AccessService access, CurrentUser currentUser, PinmeldDbContext db, SiteMapSecrets secrets,
        IOptions<SiteMapOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var (_, denied) = await SiteMapEndpoints.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var map = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        var errors = new Dictionary<string, string[]>();
        if (request.StartUrl is { Length: > 0 } startUrl)
        {
            if (SiteMapEndpoints.ParseUrl(startUrl) is { } start)
            {
                map.StartUrl = SiteMapEndpoints.Clean(start);
            }
            else
            {
                errors["startUrl"] = ["Give an http or https address."];
            }
        }

        if (map.StartUrl.Length == 0)
        {
            errors["startUrl"] = ["Give the address the map starts at."];
        }

        var schedule = request.Schedule;
        TimeZoneInfo? zone = null;
        if (!SiteMapSchedules.IsValid(schedule.Kind))
        {
            errors["schedule.kind"] = ["A schedule is none, daily or weekly."];
        }

        if (schedule.Day is < 0 or > 6 || schedule.Minute is < 0 or > 1439)
        {
            errors["schedule"] = ["The day is 0 (Sunday) to 6, and the time 0 to 1439 minutes after midnight."];
        }

        if (schedule.MaxPages is < 1 or > SiteMapRun.MaxPagesLimit)
        {
            errors["schedule.maxPages"] = [$"A run visits 1 to {SiteMapRun.MaxPagesLimit} pages."];
        }

        if (schedule.TimeZone.Length > 64 || !TimeZoneInfo.TryFindSystemTimeZoneById(schedule.TimeZone, out zone))
        {
            errors["schedule.timeZone"] = ["Choose a time zone like Australia/Sydney."];
        }

        var login = request.Login;
        if (!SiteMapLoginKinds.IsValid(login.Kind))
        {
            errors["login.kind"] = ["Sign in with none, form or header."];
        }

        foreach (var (field, value) in new[] { ("username", login.Username), ("password", login.Password), ("totp", login.Totp), ("headerName", login.HeaderName), ("headerValue", login.HeaderValue) })
        {
            if (value is { Length: > SiteMap.MaxLoginFieldLength })
            {
                errors[$"login.{field}"] = [$"At most {SiteMap.MaxLoginFieldLength} characters."];
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        // Secrets: null keeps what's there, empty removes it.
        string? Secret(string? sent, string? current) => sent is null ? current : sent.Length == 0 ? null : secrets.Protect(sent);
        var site = new Uri(map.StartUrl);
        if (login.Kind == SiteMapLoginKinds.Form)
        {
            var loginUrl = SiteMapEndpoints.ParseUrl(login.Url);
            if (loginUrl is null || !SiteMapFindings.SameSite(site, loginUrl))
            {
                errors["login.url"] = [$"Give the sign-in page's address, on {site.Scheme}://{site.Authority}."];
            }

            if (string.IsNullOrWhiteSpace(login.Username))
            {
                errors["login.username"] = ["Give the test account's username or email."];
            }

            if (Secret(login.Password, map.LoginPassword) is null)
            {
                errors["login.password"] = ["Give the test account's password."];
            }

            if (login.Totp is { Length: > 0 } totp && !TotpSecret().IsMatch(totp.Replace(" ", "", StringComparison.Ordinal)))
            {
                errors["login.totp"] = ["A TOTP secret is the base32 key the site showed (letters A to Z and digits 2 to 7)."];
            }
        }
        else if (login.Kind == SiteMapLoginKinds.Header)
        {
            if (login.HeaderName is not { Length: > 0 } name || !HeaderName().IsMatch(name) || ForbiddenHeaders.Contains(name))
            {
                errors["login.headerName"] = ["Give a header name like X-Test-Login (not Host, Cookie or another the browser sets)."];
            }

            if (Secret(login.HeaderValue, map.LoginHeaderValue) is null)
            {
                errors["login.headerValue"] = ["Give the header's value."];
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        map.Schedule = schedule.Kind;
        map.ScheduleDay = schedule.Day;
        map.ScheduleMinute = schedule.Minute;
        map.ScheduleTimeZone = zone!.Id;
        map.ScheduleMaxPages = schedule.MaxPages;
        map.ScheduledByUserId = schedule.Kind == SiteMapSchedules.None ? null : currentUser.Id!.Value;
        map.NextRunAt = NextRun(map, clock.GetUtcNow().UtcDateTime);
        map.ServerOrigin = McpResource.Origin(http.Request);
        map.VerifyToken ??= NewToken();

        map.LoginKind = login.Kind;
        if (login.Kind == SiteMapLoginKinds.Form)
        {
            map.LoginUrl = SiteMapEndpoints.ParseUrl(login.Url)!.AbsoluteUri;
            map.LoginUsername = login.Username!.Trim();
            map.LoginPassword = Secret(login.Password, map.LoginPassword);
            map.LoginTotp = Secret(login.Totp?.Replace(" ", "", StringComparison.Ordinal).ToUpperInvariant(), map.LoginTotp);
        }
        else if (login.Kind == SiteMapLoginKinds.Header)
        {
            map.LoginHeaderName = login.HeaderName!.Trim();
            map.LoginHeaderValue = Secret(login.HeaderValue, map.LoginHeaderValue);
        }

        // Switching to another way of signing in (or none) forgets the other's secrets.
        if (login.Kind != SiteMapLoginKinds.Form)
        {
            (map.LoginUrl, map.LoginUsername, map.LoginPassword, map.LoginTotp) = (null, null, null, null);
        }

        if (login.Kind != SiteMapLoginKinds.Header)
        {
            (map.LoginHeaderName, map.LoginHeaderValue) = (null, null);
        }

        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(await ResponseAsync(map, OwnOrigins(http, options.Value, map), db, secrets, options.Value, ct));
    }

    internal static async Task<IResult> QueueAsync(
        Guid docId, StartServerSiteMapRunRequest request, HttpContext http, AccessService access, CurrentUser currentUser, PinmeldDbContext db,
        IOptions<SiteMapOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var (_, denied) = await SiteMapEndpoints.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        if (!options.Value.CrawlerEnabled)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This Pinmeld doesn't have a crawler set up.",
                detail: "Run the map from the extension instead, or ask the server's administrator to set up the crawler.");
        }

        var maxPages = request.MaxPages ?? SiteMapEndpoints.DefaultMaxPages;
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

        return TypedResults.Created($"/api/docs/{docId}/sitemap/runs/{run!.Id}", (await SiteMapEndpoints.RunResponsesAsync([run], db, clock, ct))[0]);
    }

    internal static async Task<IResult> StopAsync(Guid docId, Guid runId, AccessService access, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var (_, denied) = await SiteMapEndpoints.MapAsync(docId, Permission.Comment, access, db, ct);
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
        return TypedResults.Ok((await SiteMapEndpoints.RunResponsesAsync([run], db, clock, ct))[0]);
    }

    /// <summary>Queues a server run of the map, unless one is already queued or running.</summary>
    internal static async Task<(SiteMapRun? Run, IResult? Problem)> EnqueueAsync(
        SiteMap map, int maxPages, Guid userId, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var busy = await db.SiteMapRuns.AnyAsync(r => r.DocId == map.DocId && r.OnServer
            && (r.Status == SiteMapRunStatuses.Queued || (r.Status == SiteMapRunStatuses.Running && r.ClaimedAt > now - SiteMapEndpoints.Silent)), ct);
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
        await SiteMapEndpoints.PruneRunsAsync(map.DocId, db, ct);
        return (run, null);
    }

    /* ------------------------------------------------------------------ the crawler */

    private static async ValueTask<object?> CrawlerKeyFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<SiteMapOptions>>().Value;
        var sent = context.HttpContext.Request.Headers[CrawlerKeyHeader].ToString();
        if (!options.CrawlerEnabled || !CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(sent), System.Text.Encoding.UTF8.GetBytes(options.CrawlerKey)))
        {
            return TypedResults.NotFound();
        }

        return await next(context);
    }

    internal static async Task<IResult> ClaimAsync(
        PinmeldDbContext db, SiteMapSecrets secrets, SiteCrawlPass passes, IOptions<SiteMapOptions> options, IConfiguration configuration, TimeProvider clock,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        // One crawler, one run at a time: a run it had when it asks again was cut short (it restarted).
        foreach (var orphan in await db.SiteMapRuns.Where(r => r.OnServer && r.Status == SiteMapRunStatuses.Running).ToListAsync(ct))
        {
            orphan.Status = SiteMapRunStatuses.Stopped;
            orphan.Note = "The server's crawler restarted before the run finished.";
            orphan.FinishedAt = now;
        }

        await db.SaveChangesAsync(ct);
        while (true)
        {
            var run = await db.SiteMapRuns
                .Where(r => r.OnServer && r.Status == SiteMapRunStatuses.Queued && db.Docs.Any(d => d.Id == r.DocId && d.DeletedAt == null))
                .OrderBy(r => r.StartedAt).FirstOrDefaultAsync(ct);
            if (run is null)
            {
                return TypedResults.NoContent();
            }

            run.Status = SiteMapRunStatuses.Running;
            run.ClaimedAt = now;
            await db.SaveChangesAsync(ct);

            var map = await db.SiteMaps.AsNoTracking().SingleAsync(m => m.DocId == run.DocId, ct);
            var start = SiteMapEndpoints.ParseUrl(run.StartUrl);
            var hosted = start is null ? null : await HostedSiteAsync(start, OwnOrigins(null, options.Value, map, configuration), map.OrganizationId, db, ct);
            string? failure = start is null ? "The map's start address isn't an http or https address."
                : hosted is null && map.VerifyToken is null && !options.Value.IsDevSite(start) ? "The site hasn't been verified for server runs." : null;
            if (failure is not null)
            {
                run.Status = SiteMapRunStatuses.Failed;
                run.Note = failure;
                run.FinishedAt = now;
                await db.SaveChangesAsync(ct);
                continue;
            }

            try
            {
                return TypedResults.Ok(Job(run, map, hosted, secrets, passes, devSite: options.Value.IsDevSite(start!)));
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
            {
                // A map whose stored settings can't be read (a sign-in saved under keys since lost, say) fails its run
                // rather than leave it running for the next claim to stop.
                run.Status = SiteMapRunStatuses.Failed;
                run.Note = ex is System.Security.Cryptography.CryptographicException
                    ? "Pinmeld couldn't read the map's saved sign-in. Enter it again under On the server."
                    : "Pinmeld couldn't read the map's settings.";
                run.FinishedAt = now;
                await db.SaveChangesAsync(ct);
            }
        }
    }

    /// <param name="devSite">A site on this machine the development crawler may visit: it isn't asked for pinmeld.txt.</param>
    private static CrawlerJobResponse Job(SiteMapRun run, SiteMap map, SiteToCrawl? hosted, SiteMapSecrets secrets, SiteCrawlPass passes, bool devSite)
    {
        CrawlerLogin? login = map.LoginKind switch
        {
            SiteMapLoginKinds.Form => new CrawlerLogin(SiteMapLoginKinds.Form, map.LoginUrl, map.LoginUsername, secrets.Unprotect(map.LoginPassword),
                secrets.Unprotect(map.LoginTotp), null, null),
            SiteMapLoginKinds.Header => new CrawlerLogin(SiteMapLoginKinds.Header, null, null, null, null, map.LoginHeaderName,
                secrets.Unprotect(map.LoginHeaderValue)),
            _ => null,
        };
        List<CrawlerCookie> cookies = hosted is { } site
            ?
            [
                new(SiteWarning.CookieName, site.Version.ToString(System.Globalization.CultureInfo.InvariantCulture), site.Folder),
                new(SiteCrawlPass.CookieName, passes.Issue(site.DocId), site.Folder),
            ]
            : [];
        return new CrawlerJobResponse(run.Id, run.DocId, run.StartUrl, run.MaxPages, hosted?.Folder,
            SiteMapEndpoints.Read<SiteMapRouteRule>(map.RouteRules), hosted is null && !devSite ? map.VerifyToken : null, hosted is null ? login : null, cookies,
            run.Screenshots, SiteMapEndpoints.Read<string>(map.ScreenshotHide), SiteMapEndpoints.Read<string>(map.DismissSelectors));
    }

    internal static async Task<IResult> CrawlerPagesAsync(Guid runId, SiteMapPagesRequest request, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var run = await db.SiteMapRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.OnServer, ct);
        if (run is null || run.Status != SiteMapRunStatuses.Running)
        {
            // Finished elsewhere (stopped as orphaned, say): the crawler stops.
            return run is null ? TypedResults.NotFound() : TypedResults.Ok(new CrawlerPagesResponse(true));
        }

        if (request.Pages.Count > 0 && await SiteMapEndpoints.StorePagesAsync(run, request, db, clock, ct) is { } problem)
        {
            return problem;
        }

        return TypedResults.Ok(new CrawlerPagesResponse(run.StopRequested));
    }

    internal static async Task<IResult> CrawlerFinishAsync(
        Guid runId, FinishSiteMapRunRequest request, PinmeldDbContext db, DocIndexer indexer, Media.IMediaStore store, Storage.StorageMeter meter, TimeProvider clock,
        CancellationToken ct)
    {
        var run = await db.SiteMapRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.OnServer, ct);
        if (run is null)
        {
            return TypedResults.NotFound();
        }

        if (run.Status != SiteMapRunStatuses.Running)
        {
            return TypedResults.NoContent();
        }

        var finish = run.StopRequested && request.Status == SiteMapRunStatuses.Stopped && request.Note is null
            ? request with { Note = "Stopped by hand." }
            : request;
        if (await SiteMapEndpoints.FinishRunAsync(run, finish, run.StartedByUserId, db, indexer, clock, ct) is { } problem)
        {
            return problem;
        }

        if (finish.Status == SiteMapRunStatuses.Done)
        {
            await SiteMapScreenshots.DropOlderAsync(run.DocId, run.Id, db, store, meter, ct);
        }

        return TypedResults.NoContent();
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
    private static List<string> OwnOrigins(HttpContext? http, SiteMapOptions options, SiteMap map, IConfiguration? configuration = null)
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

    private static async Task<SiteMapServerResponse> ResponseAsync(
        SiteMap map, IReadOnlyCollection<string> ownOrigins, PinmeldDbContext db, SiteMapSecrets secrets, SiteMapOptions options, CancellationToken ct)
    {
        var start = SiteMapEndpoints.ParseUrl(map.StartUrl);
        var hosted = start is not null && await HostedSiteAsync(start, ownOrigins, map.OrganizationId, db, ct) is not null;
        var login = new SiteMapLoginResponse(map.LoginKind, map.LoginUrl, map.LoginUsername, map.LoginPassword is not null, map.LoginTotp is not null,
            map.LoginHeaderName, map.LoginHeaderValue is not null);
        return new SiteMapServerResponse(options.CrawlerEnabled, map.StartUrl, hosted,
            start is null ? null : $"{start.Scheme}://{start.Authority}{VerifyPath}", $"pinmeld-site-map: {map.VerifyToken}",
            new SiteMapScheduleSettings(map.Schedule, map.ScheduleDay, map.ScheduleMinute, map.ScheduleTimeZone, map.ScheduleMaxPages), login, map.NextRunAt);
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

    private static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>Headers the browser owns, or that would change where requests go.</summary>
    private static readonly HashSet<string> ForbiddenHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Cookie", "Content-Length", "Content-Type", "Connection", "Transfer-Encoding", "Origin", "Referer", "User-Agent", "Proxy-Authorization",
        "Upgrade", "Te", "Trailer", "Keep-Alive", "Expect",
    };

    [GeneratedRegex("^[A-Za-z0-9-]{1,100}$")]
    private static partial Regex HeaderName();

    [GeneratedRegex("^[A-Za-z2-7]{16,128}=*$")]
    private static partial Regex TotpSecret();

    [GeneratedRegex("^/sites/([0-9a-f]{32})/")]
    private static partial Regex SitePath();
}

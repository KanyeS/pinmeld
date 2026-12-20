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
    public static IEndpointRouteBuilder MapSiteMapServerEndpoints(this IEndpointRouteBuilder app)
    {
        var maps = app.MapGroup("/api/docs/{docId:guid}/sitemap").WithTags("Site maps").RequireAuthorization();
        maps.MapGet("/server", SiteMapServerSettings.GetAsync).Produces<SiteMapServerResponse>()
            .WithSummary("How the map runs on Pinmeld's server: its schedule, how it signs in, and what the site must publish (Commenter and above)");
        maps.MapPut("/server", SiteMapServerSettings.SetAsync).Produces<SiteMapServerResponse>()
            .WithSummary("Set the map's schedule and how the server signs in to the site (Commenter and above)");
        maps.MapPost("/server-runs", SiteMapServerRuns.QueueAsync).Produces<SiteMapRunResponse>(StatusCodes.Status201Created)
            .WithSummary("Run the map on Pinmeld's server now (Commenter and above). It waits for the crawler, then fills in as it goes.");
        maps.MapPost("/runs/{runId:guid}/stop", SiteMapServerRuns.StopAsync).Produces<SiteMapRunResponse>()
            .WithSummary("Stop a server run (Commenter and above): a queued one at once, a running one after the page it's on");

        // The crawler service's own: no person, a key shared with it (Pinmeld:SiteMaps:CrawlerKey).
        var crawler = app.MapGroup("/api/crawler").WithTags("Crawler").AllowAnonymous().AddEndpointFilter(CrawlerJobs.KeyFilter);
        crawler.MapPost("/claim", CrawlerJobs.ClaimAsync).Produces<CrawlerJobResponse>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("The crawler takes the next queued run, if any");
        crawler.MapPost("/runs/{runId:guid}/pages", CrawlerJobs.AddPagesAsync).Produces<CrawlerPagesResponse>()
            .WithSummary("The crawler sends a batch of the run's pages; the answer says whether to stop");
        crawler.MapPost("/runs/{runId:guid}/finish", CrawlerJobs.FinishAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("The crawler finishes the run");
        SiteMapScreenshots.Map(maps, crawler);
        SiteMapPopups.Map(maps);
        return app;
    }
}

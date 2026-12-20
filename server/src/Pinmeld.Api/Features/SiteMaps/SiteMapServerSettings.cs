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
/// How a map runs on Pinmeld's server: its schedule, and how the crawler signs in to the site.
/// </summary>
internal static partial class SiteMapServerSettings
{
    public const string VerifyPath = "/.well-known/pinmeld.txt";

    /* ------------------------------------------------------------------ people */

    internal static async Task<IResult> GetAsync(
        Guid docId, HttpContext http, AccessService access, PinmeldDbContext db, SiteMapSecrets secrets, IOptions<SiteMapOptions> options, CancellationToken ct)
    {
        var (map, denied) = await SiteMapQueries.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var tracked = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        if (tracked.VerifyToken is null)
        {
            tracked.VerifyToken = SiteMapServerRuns.NewToken();
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Ok(await ResponseAsync(tracked, SiteMapServerRuns.OwnOrigins(http, options.Value, map!), db, secrets, options.Value, ct));
    }

    internal static async Task<IResult> SetAsync(
        Guid docId, SetSiteMapServerRequest request, HttpContext http, AccessService access, CurrentUser currentUser, PinmeldDbContext db, SiteMapSecrets secrets,
        IOptions<SiteMapOptions> options, TimeProvider clock, CancellationToken ct)
    {
        var (_, denied) = await SiteMapQueries.MapAsync(docId, Permission.Comment, access, db, ct);
        if (denied is not null)
        {
            return denied;
        }

        var map = await db.SiteMaps.SingleAsync(m => m.DocId == docId, ct);
        var errors = new Dictionary<string, string[]>();
        if (request.StartUrl is { Length: > 0 } startUrl)
        {
            if (SiteMapRuns.ParseUrl(startUrl) is { } start)
            {
                map.StartUrl = SiteMapRuns.Clean(start);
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
            var loginUrl = SiteMapRuns.ParseUrl(login.Url);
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
        map.NextRunAt = SiteMapServerRuns.NextRun(map, clock.GetUtcNow().UtcDateTime);
        map.ServerOrigin = McpResource.Origin(http.Request);
        map.VerifyToken ??= SiteMapServerRuns.NewToken();

        map.LoginKind = login.Kind;
        if (login.Kind == SiteMapLoginKinds.Form)
        {
            map.LoginUrl = SiteMapRuns.ParseUrl(login.Url)!.AbsoluteUri;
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
        return TypedResults.Ok(await ResponseAsync(map, SiteMapServerRuns.OwnOrigins(http, options.Value, map), db, secrets, options.Value, ct));
    }

    private static async Task<SiteMapServerResponse> ResponseAsync(
        SiteMap map, IReadOnlyCollection<string> ownOrigins, PinmeldDbContext db, SiteMapSecrets secrets, SiteMapOptions options, CancellationToken ct)
    {
        var start = SiteMapRuns.ParseUrl(map.StartUrl);
        var hosted = start is not null && await SiteMapServerRuns.HostedSiteAsync(start, ownOrigins, map.OrganizationId, db, ct) is not null;
        var login = new SiteMapLoginResponse(map.LoginKind, map.LoginUrl, map.LoginUsername, map.LoginPassword is not null, map.LoginTotp is not null,
            map.LoginHeaderName, map.LoginHeaderValue is not null);
        return new SiteMapServerResponse(options.CrawlerEnabled, map.StartUrl, hosted,
            start is null ? null : $"{start.Scheme}://{start.Authority}{VerifyPath}", $"pinmeld-site-map: {map.VerifyToken}",
            new SiteMapScheduleSettings(map.Schedule, map.ScheduleDay, map.ScheduleMinute, map.ScheduleTimeZone, map.ScheduleMaxPages), login, map.NextRunAt);
    }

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
}

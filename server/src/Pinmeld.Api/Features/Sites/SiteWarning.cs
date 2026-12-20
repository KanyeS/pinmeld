using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Api.Html;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Sites;

/// <summary>
/// The warning shown before a hosted site: it isn't part of Pinmeld, someone in the organisation made it, and though it
/// was checked and runs sandboxed, its safety isn't guaranteed. Shown by the server in place of the site's first page,
/// however it was reached (the Open button, a shared link, a comment's address), until the person accepts. Accepting is
/// remembered for that site in that browser for 30 days, and asked again when a new version goes live.
/// <para>Accepting only works from the warning itself: a POST whose Origin is Pinmeld's own, which neither a link nor the
/// sandboxed site (whose requests come from an opaque origin) can send.</para>
/// </summary>
internal static class SiteWarning
{
    public const string CookieName = "pinmeld.site-ok";
    public const string AcceptPath = "__pinmeld-accept";
    private static readonly TimeSpan Remember = TimeSpan.FromDays(30);

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapPost($"/sites/{{slug}}/{AcceptPath}", AcceptAsync).AllowAnonymous().ExcludeFromDescription().DisableAntiforgery();

    /// <summary>Whether this browser accepted the warning for this version of the site.</summary>
    public static bool Accepted(HttpRequest request, int version) =>
        request.Cookies.TryGetValue(CookieName, out var value) && value == version.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<IResult> AcceptAsync(string slug, HttpContext http, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var prefix = $"{http.Request.PathBase}{HostedSite.PathOf(slug)}";
        http.Response.Headers.CacheControl = "no-store";
        // Only the warning page (Pinmeld's own origin) can accept: not a link, another site, or the sandboxed site ("null").
        if (!SiteServing.Slug().IsMatch(slug) || http.Request.Headers.Origin.ToString() != $"{http.Request.Scheme}://{http.Request.Host}")
        {
            return TypedResults.StatusCode(StatusCodes.Status403Forbidden);
        }

        var site = await db.HostedSites.AsNoTracking()
            .Where(s => s.Slug == slug && s.LiveVersion != null && db.Docs.Any(d => d.Id == s.DocId && d.DeletedAt == null))
            .Select(s => new { s.DocId, s.LiveVersion }).SingleOrDefaultAsync(ct);
        if (site is null || !(await access.CheckDocAsync(site.DocId.AsDoc(), Permission.View, ct)).IsAllowed)
        {
            return TypedResults.NotFound();
        }

        http.Response.Cookies.Append(CookieName, site.LiveVersion!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), new CookieOptions
        {
            Path = prefix, HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = http.Request.IsHttps, MaxAge = Remember, IsEssential = true,
        });

        // Back to the page asked for, inside this site only.
        var back = http.Request.HasFormContentType ? (await http.Request.ReadFormAsync(ct))["return"].ToString() : "";
        return TypedResults.Redirect(back.StartsWith(prefix, StringComparison.Ordinal) && !back.Contains("//", StringComparison.Ordinal) && !back.Contains('\\')
            ? back : prefix);
    }

    /// <summary>The warning page, in place of the page asked for. Pinmeld's own page: no scripts at all.</summary>
    public static async Task<IResult> PageAsync(HttpContext http, PinmeldDbContext db, Guid docId, string slug, int version, CancellationToken ct)
    {
        var info = await db.Docs.AsNoTracking().Where(d => d.Id == docId).Select(d => new
        {
            d.Title, d.OrganizationId,
            Org = db.Organizations.Where(o => o.Id == d.OrganizationId).Select(o => o.Name).FirstOrDefault(),
            Description = db.HostedSites.Where(s => s.DocId == d.Id).Select(s => s.Description).FirstOrDefault(),
        }).SingleAsync(ct);
        var live = await db.SiteVersions.AsNoTracking().Where(v => v.DocId == docId && v.Number == version)
            .Select(v => new { v.CreatedAt, v.ScanStatus, Uploader = db.Users.Where(u => u.Id == v.UploadedByUserId).Select(u => u.PreferredName ?? u.DisplayName).FirstOrDefault() })
            .SingleAsync(ct);

        var origin = McpResource.Origin(http.Request);
        var prefix = $"{http.Request.PathBase}{HostedSite.PathOf(slug)}";
        var headers = http.Response.Headers;
        headers.ContentSecurityPolicy = $"default-src 'none'; style-src 'unsafe-inline'; form-action {origin}{HostedSite.PathOf(slug)}; base-uri 'none'; frame-ancestors 'none'";
        headers.CacheControl = "no-store";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        headers.Remove("Access-Control-Allow-Origin");

        return await HtmlPages.RenderAsync<SiteWarningPage>(http, new()
        {
            [nameof(SiteWarningPage.SiteTitle)] = info.Title,
            [nameof(SiteWarningPage.Version)] = version,
            [nameof(SiteWarningPage.UploadedAt)] = live.CreatedAt,
            [nameof(SiteWarningPage.Uploader)] = live.Uploader,
            [nameof(SiteWarningPage.Organization)] = info.Org ?? "your organisation",
            [nameof(SiteWarningPage.Description)] = info.Description,
            [nameof(SiteWarningPage.HasScanWarnings)] = live.ScanStatus == SiteScanStatuses.Warnings,
            [nameof(SiteWarningPage.AcceptUrl)] = prefix + AcceptPath,
            [nameof(SiteWarningPage.ReturnTo)] = $"{http.Request.PathBase}{http.Request.Path}{http.Request.QueryString}",
            [nameof(SiteWarningPage.BackUrl)] = $"{http.Request.PathBase}/orgs/{info.OrganizationId}/docs/{docId}",
        });
    }
}

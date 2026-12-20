using System.Text.Encodings.Web;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auth;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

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
        if (!SiteEndpoints.Slug().IsMatch(slug) || http.Request.Headers.Origin.ToString() != $"{http.Request.Scheme}://{http.Request.Host}")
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

        var e = HtmlEncoder.Default;
        var who = live.Uploader is { Length: > 0 } name ? $"<strong>{e.Encode(name)}</strong>, someone in {e.Encode(info.Org ?? "your organisation")}," : $"someone in {e.Encode(info.Org ?? "your organisation")}";
        var checks = live.ScanStatus == SiteScanStatuses.Warnings
            ? "<p class=\"note\">The checks at upload found things to be careful about. Their details are on the site's page in Pinmeld.</p>"
            : "";
        var description = string.IsNullOrWhiteSpace(info.Description) ? "" : $"<blockquote>{e.Encode(info.Description)}</blockquote>";
        var returnTo = $"{http.Request.PathBase}{http.Request.Path}{http.Request.QueryString}";
        var html = $$"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="robots" content="noindex">
            <title>Before you open {{e.Encode(info.Title)}}</title>
            <style>
              :root { color-scheme: light dark; font-family: system-ui, sans-serif; }
              body { margin: 0; min-height: 100vh; display: grid; place-items: center; background: Canvas; color: CanvasText; }
              main { max-width: 34rem; margin: 2rem; padding: 2rem; border: 1px solid color-mix(in srgb, CanvasText 15%, transparent); border-radius: 12px; }
              h1 { font-size: 1.35rem; margin: 0 0 .25rem; }
              .site { color: color-mix(in srgb, CanvasText 60%, transparent); margin: 0 0 1.25rem; font-size: .95rem; }
              .warn { display: flex; gap: .75rem; padding: 1rem; border-radius: 8px; background: color-mix(in srgb, #f59e0b 14%, transparent); }
              .warn p { margin: 0 0 .5rem; } .warn p:last-child { margin: 0; }
              blockquote { margin: 1rem 0; padding-left: .75rem; border-left: 3px solid color-mix(in srgb, CanvasText 20%, transparent); white-space: pre-line; }
              .note { font-size: .9rem; }
              .actions { display: flex; gap: .75rem; margin-top: 1.5rem; flex-wrap: wrap; }
              button, a.back { font: inherit; padding: .55rem 1rem; border-radius: 8px; cursor: pointer; text-decoration: none; }
              button { border: 0; background: #7c3aed; color: white; }
              a.back { border: 1px solid color-mix(in srgb, CanvasText 20%, transparent); color: inherit; }
              small { display: block; margin-top: 1rem; color: color-mix(in srgb, CanvasText 55%, transparent); }
            </style>
            </head>
            <body>
            <main>
              <h1>You're leaving Pinmeld</h1>
              <p class="site">{{e.Encode(info.Title)}} · version {{version}}, uploaded {{live.CreatedAt:d MMM yyyy}}</p>
              <div class="warn" role="note">
                <div>
                  <p><strong>This site isn't part of Pinmeld.</strong> It was made by {{who}} and uploaded here as a prototype for comments.</p>
                  <p>Pinmeld checked it and runs it in a sandbox, away from your account and your data here. We've done our best, but we can't guarantee it's safe.</p>
                  <p>Don't enter passwords, payment details or anything personal, and don't download anything from it you weren't expecting.</p>
                </div>
              </div>
              {{description}}
              {{checks}}
              <form method="post" action="{{e.Encode(prefix + AcceptPath)}}" class="actions">
                <input type="hidden" name="return" value="{{e.Encode(returnTo)}}">
                <button type="submit">I understand, continue to the site</button>
                <a class="back" href="{{e.Encode($"{http.Request.PathBase}/orgs/{info.OrganizationId}/docs/{docId}")}}">Go back to Pinmeld</a>
              </form>
              <small>You won't be asked again for this site in this browser for 30 days, unless a new version is uploaded.</small>
            </main>
            </body>
            </html>
            """;
        return TypedResults.Content(html, "text/html; charset=utf-8");
    }
}

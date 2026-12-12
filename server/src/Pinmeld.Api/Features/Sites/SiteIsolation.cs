namespace Pinmeld.Api.Features.Sites;

/// <summary>
/// The server's part in keeping hosted sites (and any other page on another site) away from Pinmeld's API: a request to
/// <c>/api</c> that a browser says comes from another site, or from a sandboxed page (<c>Origin: null</c>), is refused
/// before sign-in runs, unless it carries its own credentials.
/// <para>Hosted sites' CSP already stops their requests in the browser, and their sandbox keeps the session cookie off them;
/// this is the third wall, for a browser that gets either wrong, and it also stops a site navigating the whole tab to an
/// <c>/api</c> address (the one request a SameSite=Lax cookie is still sent with). It closes cross-site request forgery for
/// every other site too.</para>
/// <para>Let through: requests with an <c>Authorization</c> header (a page can't attach someone's token), requests from the
/// browser extension (an <c>Origin</c> of its own, which pages can't send), and the issue trackers' sign-in callbacks, which
/// arrive as navigations from the tracker's site and are protected by their state parameter.</para>
/// <para>Also let through: the desktop app's connections to the live hubs. The app shows the viewer from its own origin
/// (<c>pinmeld-app://</c>, or <c>http://pinmeld-app.localhost</c> on Windows) and calls the API through its own process
/// with a bearer token, but a WebSocket can't go that way or carry a header, so it connects straight from the page. The
/// hubs accept nothing but a single-use ticket, never the session cookie, and getting a ticket takes a request that passes
/// this check, so letting these through gives no other site anything. Only the hub paths are let through, nothing else
/// under <c>/api</c>.</para>
/// </summary>
internal static class SiteIsolation
{
    public static WebApplication UseSiteIsolation(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (Refuses(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.Headers.CacheControl = "no-store";
                await context.Response.WriteAsJsonAsync(new { title = "Requests from other sites can't use Pinmeld's API with your session." });
                return;
            }

            await next(context);
        });
        return app;
    }

    internal static bool Refuses(HttpRequest request)
    {
        if (!request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) || request.Headers.Authorization.Count > 0)
        {
            return false;
        }

        var origin = request.Headers.Origin.ToString();
        if (origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) || origin.StartsWith("moz-extension://", StringComparison.OrdinalIgnoreCase)
            || origin.StartsWith("safari-web-extension://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (origin == "null")
        {
            return true;
        }

        if (IsDesktopHub(request, origin))
        {
            return false;
        }

        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (site is not ("cross-site" or "same-site"))
        {
            return false; // same-origin, or typed in / bookmarked ("none"), or a client that isn't a browser
        }

        return !IsTrackerCallback(request);
    }

    /// <summary>The desktop app's origins: its own URL scheme, which WebView2 on Windows shows as a .localhost host.</summary>
    internal static readonly string[] DesktopOrigins = ["pinmeld-app://localhost", "http://pinmeld-app.localhost", "https://pinmeld-app.localhost"];

    /// <summary>A connection to /api/docs/hub or /api/presence/hub from the desktop app.</summary>
    private static bool IsDesktopHub(HttpRequest request, string origin) =>
        DesktopOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)
        && (request.Path.Equals(Presence.PresenceEndpoints.DocsHubPath, StringComparison.OrdinalIgnoreCase)
            || request.Path.Equals(Presence.PresenceEndpoints.HubPath, StringComparison.OrdinalIgnoreCase));

    /// <summary>GET /api/me/tracker-accounts/{kind}/callback as a navigation.</summary>
    private static bool IsTrackerCallback(HttpRequest request)
    {
        var parts = (request.Path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        return HttpMethods.IsGet(request.Method) && request.Headers["Sec-Fetch-Mode"] == "navigate"
            && parts is ["api", "me", "tracker-accounts", _, "callback"];
    }
}

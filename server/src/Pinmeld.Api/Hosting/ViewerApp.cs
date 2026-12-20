namespace Pinmeld.Api.Hosting;

/// <summary>
/// Serves the web viewer (a single-page app built into wwwroot) on the app host. Any path that isn't an API or
/// auth route falls back to index.html, so client-side routes like /projects/{id} work on reload.
/// </summary>
internal static class ViewerApp
{
    private static readonly string[] ServerPrefixes = ["/api", "/auth", "/connect", "/health", "/openapi", "/sites"];

    public static WebApplication UseViewerApp(this WebApplication app)
    {
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = ctx =>
            {
                if (ctx.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Context.Response.Headers.ContentSecurityPolicy = ViewerPolicy;
                }

                // Vite fingerprints everything under /assets, so it can be cached forever.
                ctx.Context.Response.Headers.CacheControl = ctx.Context.Request.Path.StartsWithSegments("/assets", StringComparison.Ordinal)
                    ? "public, max-age=31536000, immutable"
                    : "no-cache";
            },
        });
        return app;
    }

    public static WebApplication MapViewerFallback(this WebApplication app)
    {
        app.MapFallback(async context =>
        {
            var path = context.Request.Path;
            var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
            if (ServerPrefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase))
                || !HttpMethods.IsGet(context.Request.Method)
                || !index.Exists)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = "no-cache";
            context.Response.Headers.ContentSecurityPolicy = ViewerPolicy;
            await context.Response.SendFileAsync(index);
        }).AllowAnonymous();
        return app;
    }

    /// <summary>
    /// The viewer's own CSP: only its bundled scripts, and no frames but YouTube's and Vimeo's players, for videos in docs
    /// (![[video:…]], see videos.ts; a doc's text can only choose the video, never the frame's address). Videos, like
    /// pictures, may come from any https address.
    /// </summary>
    internal const string ViewerPolicy =
        "default-src 'self'; img-src 'self' data: blob: https:; media-src 'self' https:; style-src 'self' 'unsafe-inline'; " +
        "frame-src https://www.youtube-nocookie.com https://player.vimeo.com; " +
        "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
}

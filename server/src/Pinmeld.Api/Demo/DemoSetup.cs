using System.Text.RegularExpressions;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Pinmeld.Api.Demo;

/// <summary>What the apps are told about the demo, so they can hide what it doesn't allow and say why.</summary>
/// <param name="PracticePages">The only addresses comments can go on (URL prefixes); the first is the one to send people to.</param>
/// <param name="NextResetAt">When everything is wiped and the sample data put back.</param>
public sealed record DemoInfo(
    IReadOnlyList<string> PracticePages, int CommentsPerDay, int RepliesPerDay, int DocsPerDay, DateTime NextResetAt, bool Limited);

internal static partial class DemoSetup
{
    public static IServiceCollection AddPinmeldDemo(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DemoOptions>(configuration.GetSection(DemoOptions.SectionName));
        services.AddSingleton<DemoPolicy>();
        services.AddSingleton<DemoDocGuard>();
        services.AddSingleton<IInterceptor, DemoSaveGuard>();
        services.AddScoped<DemoSeeder>();
        services.AddHostedService<DemoResetService>();
        return services;
    }

    /// <summary>
    /// Refuses uploads and link previews from demo users before their request body is read. (Anything stored is refused
    /// again when it's saved, by <see cref="DemoSaveGuard"/>.) Runs after sign-in, so it knows who's asking.
    /// </summary>
    public static WebApplication UsePinmeldDemo(this WebApplication app)
    {
        var policy = app.Services.GetRequiredService<DemoPolicy>();
        if (!policy.Enabled)
        {
            return app;
        }

        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "";
            // Looking at a comment's captures is fine: only the sample comments have any.
            var reading = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method);
            var refused = Blocked().IsMatch(path) && !(reading && path.StartsWith("/api/annotations/", StringComparison.OrdinalIgnoreCase))
                ? DemoPolicy.UploadsRefused
                : !reading && SiteMapRuns().IsMatch(path) ? DemoPolicy.SiteMapsRefused : null;
            if (refused is not null)
            {
                var db = context.RequestServices.GetRequiredService<PinmeldDbContext>();
                if (await DemoCaller.LimitedUserAsync(context, db, context.RequestAborted) is not null)
                {
                    await Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: refused).ExecuteAsync(context);
                    return;
                }
            }

            await next(context);
        });
        return app;
    }

    /// <summary>Comment media and screenshots, board pictures, docs' videos, link previews and feeds (which fetch other sites), and hosted sites.</summary>
    [GeneratedRegex(@"^/api/(annotations/[^/]+/(media/[^/]+|screenshot)|boards/[^/]+/(media|link-preview)|docs/(videos/uploads|[^/]+/videos)(/|$)|orgs/[^/]+/feed$|sites(/|$))", RegexOptions.IgnoreCase)]
    private static partial Regex Blocked();

    /// <summary>
    /// Site maps' crawls (from the extension or the server's crawler, now or on a schedule) and PageSpeed audits, which
    /// would send browsers, the crawler or Google round other sites. Reading maps, commenting on what they found and
    /// grouping routes stay open.
    /// </summary>
    [GeneratedRegex(@"^/api/docs/[^/]+/sitemap/(runs|server-runs|server|audits)(/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SiteMapRuns();

    public static IEndpointRouteBuilder MapDemoEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/admin/demo/reset", async (HttpContext http, DemoPolicy policy, DemoSeeder seeder, Access.CurrentUser currentUser, CancellationToken ct) =>
            {
                if (await currentUser.GetAsync(ct) is not { IsSystemAdmin: true })
                {
                    return Results.Forbid();
                }

                if (!policy.Enabled)
                {
                    return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "This server isn't a demo (Pinmeld:Demo:Enabled is off).");
                }

                // To the end, even if whoever asked closes the page: stopping halfway would leave the demo without its samples.
                await seeder.ResetAsync(CancellationToken.None);
                return Results.NoContent();
            })
            .RequireAuthorization()
            .WithTags("Admin")
            .WithSummary("Wipe the demo organisation and put the sample data back now (instance administrators, demo servers only)")
            .Produces(StatusCodes.Status204NoContent);

        // The feature guide's pictures (Demo/Guide/images), for its docs. Public, like the guide's text on GitHub.
        app.MapGet("/api/demo/guide/{name}", (string name, HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "public, max-age=3600";
                var type = GuidePicture().Match(name) is { Success: true } m
                    ? m.Groups[1].Value.ToLowerInvariant() switch { "png" => "image/png", "webp" => "image/webp", _ => "image/jpeg" }
                    : null;
                var stream = type is null ? null : typeof(DemoSeeder).Assembly.GetManifestResourceStream($"Pinmeld.Api.Demo.Guide.images.{name}");
                return stream is null ? Results.NotFound() : Results.Stream(stream, type);
            })
            .AllowAnonymous()
            .ExcludeFromDescription();
        return app;
    }

    [GeneratedRegex(@"^[a-z0-9-]+\.(png|jpe?g|webp)$")]
    private static partial Regex GuidePicture();
}

/// <summary>
/// Builds the demo organisation when the server starts (if it isn't there, or was only partly built), then resets it every
/// day at the set time. One that fails is tried again a few times, so the demo isn't left empty until the next day.
/// </summary>
internal sealed partial class DemoResetService(DemoPolicy policy, IServiceScopeFactory scopes, TimeProvider clock, ILogger<DemoResetService> logger) : BackgroundService
{
    /// <summary>How long to wait before each retry: long enough for whatever used up the server's memory to be done.</summary>
    internal static readonly TimeSpan[] RetryAfter = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!policy.Enabled)
        {
            return;
        }

        try
        {
            await BuildAsync(DateTime.MinValue, stoppingToken);
            while (true)
            {
                var wait = policy.NextReset() - clock.GetUtcNow().UtcDateTime;
                await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, clock, stoppingToken);
                await BuildAsync(clock.GetUtcNow().UtcDateTime, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Makes sure the demo was built at <paramref name="since"/> or later, trying again if that fails. (If an administrator
    /// reset it between tries, there's nothing left to do.)
    /// </summary>
    internal async Task BuildAsync(DateTime since, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<DemoSeeder>().EnsureAsync(since, ct);
                return;
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                if (attempt == RetryAfter.Length)
                {
                    LogGaveUp(e, attempt + 1);
                    return;
                }

                LogFailed(e, RetryAfter[attempt]);
            }

            await Task.Delay(RetryAfter[attempt], clock, ct);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The demo reset failed; trying again in {Delay}")]
    private partial void LogFailed(Exception exception, TimeSpan delay);

    [LoggerMessage(Level = LogLevel.Error, Message = "The demo reset failed {Attempts} times, so the demo may be missing its samples until the next reset or restart")]
    private partial void LogGaveUp(Exception exception, int attempts);
}

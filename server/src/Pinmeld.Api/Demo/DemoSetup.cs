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

    /// <summary>Comment media and screenshots, board pictures and link previews (which fetch other sites), and hosted sites.</summary>
    [GeneratedRegex(@"^/api/(annotations/[^/]+/(media/[^/]+|screenshot)|boards/[^/]+/(media|link-preview)|sites(/|$))", RegexOptions.IgnoreCase)]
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

                await seeder.ResetAsync(ct);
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

/// <summary>Builds the demo organisation when the server starts (if it isn't there), then resets it every day at the set time.</summary>
internal sealed partial class DemoResetService(DemoPolicy policy, IServiceScopeFactory scopes, TimeProvider clock, ILogger<DemoResetService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!policy.Enabled)
        {
            return;
        }

        await RunAsync(ensureOnly: true, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = policy.NextReset() - clock.GetUtcNow().UtcDateTime;
            try
            {
                await Task.Delay(wait > TimeSpan.Zero ? wait : TimeSpan.Zero, clock, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await RunAsync(ensureOnly: false, stoppingToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The demo reset failed")]
    private partial void LogFailed(Exception exception);

    private async Task RunAsync(bool ensureOnly, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var seeder = scope.ServiceProvider.GetRequiredService<DemoSeeder>();
            if (ensureOnly)
            {
                await seeder.EnsureAsync(ct);
            }
            else
            {
                await seeder.ResetAsync(ct);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            LogFailed(e);
        }
    }
}

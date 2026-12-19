using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Domain.Auditing;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Updates;

/// <summary>Checks GitHub for new releases a minute after starting and twice a day after that (release builds only).</summary>
internal sealed class UpdateChecker(UpdateService updates, TimeProvider clock, ILogger<UpdateChecker> logger) : BackgroundService
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Every = TimeSpan.FromHours(12);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (updates.ChecksOff is not null)
        {
            return;
        }

        try
        {
            await Task.Delay(FirstCheck, clock, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await updates.CheckAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    UpdateService.CheckFailed(logger, e.Message);
                }

                await Task.Delay(Every, clock, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}

public static class UpdateSetup
{
    public static IServiceCollection AddPinmeldUpdates(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<UpdateOptions>().BindConfiguration(UpdateOptions.SectionName);
        // The updater's key, when it isn't set: from (or into) the file docker compose shares with the updater.
        var settings = configuration.GetSection(UpdateOptions.SectionName).Get<UpdateOptions>() ?? new UpdateOptions();
        if (settings.UpdaterKey.Length == 0 && settings.UpdaterKeyFile.Length > 0)
        {
            // A folder the server can't write to (a volume made before the image had it) means no updater, not no server.
            try
            {
                var key = CrawlerKeys.FromFile(settings.UpdaterKeyFile);
                services.PostConfigure<UpdateOptions>(o => o.UpdaterKey = key);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Updates: couldn't keep the updater's key in {settings.UpdaterKeyFile} ({e.Message}), so the updater can't sign in.");
            }
        }

        services.AddHttpClient(UpdateService.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddSingleton<UpdateService>();
        services.AddHostedService<UpdateChecker>();
        return services;
    }
}

public static class UpdateEndpoints
{
    public const string UpdaterKeyHeader = "X-Pinmeld-Updater-Key";

    /// <summary>Mapped under the admin-only group.</summary>
    public static RouteGroupBuilder MapAdminUpdateEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapGet("/updates", async (UpdateService updates, IOptions<UpdateOptions> options, CancellationToken ct) =>
                Response(updates, options.Value, await updates.LoadAsync(ct)))
            .WithSummary("This server's version, the newest release, automatic updates, and the updater");

        admin.MapPut("/updates", async (UpdateUpdatesRequest request, UpdateService updates, IOptions<UpdateOptions> options, CurrentUser currentUser,
            PinmeldDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            audit.Record(AuditActions.UpdatesChanged, null, "instance", (string?)null, new { request.Auto });
            await db.SaveChangesAsync(ct);
            return Response(updates, options.Value, await updates.SetAutoAsync(request.Auto, currentUser.Id!.Value, ct));
        }).WithSummary("Turn automatic updates on or off. They install at the install hour, when the updater is running.");

        admin.MapPost("/updates/check", async (UpdateService updates, IOptions<UpdateOptions> options, CancellationToken ct) =>
        {
            if (updates.ChecksOff is { } off)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: off);
            }

            try
            {
                return Results.Ok(Response(updates, options.Value, await updates.CheckAsync(ct)));
            }
            catch (Exception e) when (e is HttpRequestException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                return Results.Problem(statusCode: StatusCodes.Status502BadGateway, title: $"Couldn't reach GitHub: {e.Message}");
            }
        }).Produces<UpdatesResponse>().WithSummary("Ask GitHub for the newest release now");

        admin.MapPost("/updates/install", async (UpdateService updates, IOptions<UpdateOptions> options, CurrentUser currentUser,
            PinmeldDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            var saved = await updates.LoadAsync(ct);
            if (UpdateService.Available(saved) is not { } available)
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "There's no newer version to install.");
            }

            if (updates.Updater is not { Problem: null })
            {
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: updates.Updater?.Problem ?? "The updater isn't running, so nothing can install it. See Admin → Updates.");
            }

            audit.Record(AuditActions.UpdateRequested, null, "instance", (string?)null, new { available.Version });
            await db.SaveChangesAsync(ct);
            return Results.Ok(Response(updates, options.Value, await updates.RequestInstallAsync(available.Version, currentUser.Id!.Value, ct)));
        }).Produces<UpdatesResponse>().WithSummary("Have the updater install the newest release within a few minutes");

        return admin;
    }

    /// <summary>The updater's API (deploy/updater/updater.sh): plain text, and only with the updater's key.</summary>
    public static IEndpointRouteBuilder MapUpdaterEndpoints(this IEndpointRouteBuilder app)
    {
        var updater = app.MapGroup("/api/updater").AllowAnonymous().AddEndpointFilter(UpdaterKeyFilter).ExcludeFromDescription();

        updater.MapPost("/plan", async (UpdaterPlanRequest request, UpdateService updates, CancellationToken ct) =>
            await updates.PlanAsync(request.Image, request.Problem, ct) is { } version
                ? Results.Text($"install={version}\n")
                : Results.Text("wait\n"));

        updater.MapPost("/backup", async (UpdateService updates, CancellationToken ct) =>
            Results.Text($"ok={await updates.BackupAsync(ct)}\n"));

        updater.MapPost("/result", async (UpdaterResultRequest request, UpdateService updates, CancellationToken ct) =>
        {
            await updates.ReportAsync(request.From ?? "", request.To ?? "", request.Ok, request.Message ?? "", ct);
            return Results.Text("ok\n");
        });

        return app;
    }

    private static async ValueTask<object?> UpdaterKeyFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<UpdateOptions>>().Value;
        var sent = context.HttpContext.Request.Headers[UpdaterKeyHeader].ToString();
        if (!options.UpdaterEnabled || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sent), Encoding.UTF8.GetBytes(options.UpdaterKey)))
        {
            return TypedResults.NotFound();
        }

        return await next(context);
    }

    private static UpdatesResponse Response(UpdateService updates, UpdateOptions options, SavedUpdates saved)
    {
        var available = UpdateService.Available(saved);
        var seen = updates.Updater;
        return new UpdatesResponse(
            UpdateService.Current.Split('+')[0],
            updates.ChecksOff,
            saved.Latest is { } latest ? new UpdateRelease(latest.Version, latest.Url, latest.PublishedAt) : null,
            available is not null,
            saved.CheckedAt,
            saved.Auto,
            options.InstallHour,
            new UpdaterStatus(seen is not null, seen?.At, seen?.At + seen?.Every, seen?.Image, seen?.Problem),
            available is not null && saved.InstallRequested == available.Version ? saved.InstallRequested : null,
            updates.Installing is { } now ? new UpdateProgress(now.Version, now.Step, now.At) : null,
            saved.LastInstall is { } last ? new UpdateInstall(last.From, last.To, last.Ok, last.Message, last.At) : null);
    }
}

public sealed record UpdateUpdatesRequest(bool Auto);

public sealed record UpdaterPlanRequest(string? Image, string? Problem);

public sealed record UpdaterResultRequest(string? From, string? To, bool Ok, string? Message);

/// <param name="ChecksOff">Why the server doesn't check for new versions; null when it does.</param>
/// <param name="InstallRequested">The release an administrator asked to install, until the updater reports.</param>
/// <param name="Installing">The install under way, while the server is up to say so.</param>
public sealed record UpdatesResponse(
    string Current,
    string? ChecksOff,
    UpdateRelease? Latest,
    bool UpdateAvailable,
    DateTimeOffset? CheckedAt,
    bool Auto,
    int InstallHour,
    UpdaterStatus Updater,
    string? InstallRequested,
    UpdateProgress? Installing,
    UpdateInstall? LastInstall);

public sealed record UpdateRelease(string Version, string Url, DateTimeOffset? PublishedAt);

/// <param name="Connected">It asked within the last half hour.</param>
/// <param name="NextAt">About when it asks next, going by its last two visits; null until there have been two.</param>
/// <param name="Problem">What stops it installing (an image built on the server, or one pinned to a build).</param>
public sealed record UpdaterStatus(bool Connected, DateTimeOffset? SeenAt, DateTimeOffset? NextAt, string? Image, string? Problem);

/// <param name="Step">Backing up the database, or downloading the new version (the last thing before the restart).</param>
/// <param name="Since">When the step started.</param>
public sealed record UpdateProgress(
    string Version,
    [property: AllowedValues(InstallStep.Backup, InstallStep.Download)] string Step,
    DateTimeOffset Since);

public sealed record UpdateInstall(string From, string To, bool Ok, string Message, DateTimeOffset At);

using System.Data.Common;
using System.Diagnostics;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Pinmeld.Api.Hosting.Performance;

/// <summary>
/// Feeds <see cref="PerformanceRecorder"/> from three places: HTTP requests (a middleware), live messages on the presence
/// and docs hubs (a hub filter: those features hardly make requests at all), and database queries (an EF interceptor),
/// whose time is added to the request or message they ran for, or recorded as background work when they ran for neither.
/// </summary>
internal static partial class PerformanceTracking
{
    public const string BackgroundFeature = "Background work";

    public static IServiceCollection AddPinmeldPerformance(this IServiceCollection services)
    {
        services.AddSingleton<PerformanceRecorder>();
        services.AddSingleton<IInterceptor, PerformanceDbInterceptor>();
        services.AddSingleton<IInterceptor, SlowQueryLog>();
        services.AddSingleton<PerformanceHubFilter>();
        services.Configure<HubOptions>(o => o.AddFilter<PerformanceHubFilter>());
        return services;
    }

    /// <summary>Put after load shedding, so time spent waiting for a turn isn't charged to whichever feature waited.</summary>
    public static WebApplication UsePinmeldPerformance(this WebApplication app)
    {
        var recorder = app.Services.GetRequiredService<PerformanceRecorder>();
        app.Use(async (context, next) =>
        {
            // Live connections and event streams last as long as the tab: their messages are timed by the hub filter instead.
            if (context.WebSockets.IsWebSocketRequest || context.Request.Path.StartsWithSegments("/health", StringComparison.Ordinal))
            {
                await next(context);
                return;
            }

            var scope = PerformanceScope.Begin();
            var started = Stopwatch.GetTimestamp();
            var failed = true;
            try
            {
                await next(context);
                failed = context.Response.StatusCode >= 500;
            }
            finally
            {
                PerformanceScope.End();
                if (context.Response.ContentType?.StartsWith("text/event-stream", StringComparison.Ordinal) != true)
                {
                    var (feature, operation) = Classify(context);
                    recorder.Record(feature, operation, Stopwatch.GetElapsedTime(started).TotalMilliseconds, scope.DbMs, scope.DbQueries, failed);
                }
            }
        });
        return app;
    }

    /// <summary>The feature a request belongs to (from its endpoint's OpenAPI tag, else its path) and its route.</summary>
    internal static (string Feature, string Operation) Classify(HttpContext context)
    {
        var request = context.Request;
        var endpoint = context.GetEndpoint();
        var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText;
        var operation = $"{request.Method} {(route is null ? request.Path.Value : RouteName(route))}";

        if (request.Path.StartsWithSegments(Auth.McpResource.Path, StringComparison.OrdinalIgnoreCase))
        {
            return ("AI assistants (MCP)", operation);
        }

        if (request.Path.StartsWithSegments("/sites", StringComparison.OrdinalIgnoreCase))
        {
            return ("Hosted sites", $"{request.Method} /sites/{{slug}}/{{**path}}");
        }

        if (endpoint?.Metadata.GetMetadata<Microsoft.AspNetCore.Http.Metadata.ITagsMetadata>()?.Tags is [var tag, ..])
        {
            return (FeatureName(tag), operation);
        }

        if (request.Path.StartsWithSegments("/auth", StringComparison.OrdinalIgnoreCase)
            || request.Path.StartsWithSegments("/oauth", StringComparison.OrdinalIgnoreCase)
            || request.Path.StartsWithSegments("/.well-known", StringComparison.OrdinalIgnoreCase))
        {
            return ("Sign-in", route is null ? $"{request.Method} {request.Path.Value}" : operation);
        }

        var segments = (request.Path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments is ["api", var area, ..])
        {
            // No endpoint means nothing matched: don't keep every unknown address as its own row.
            return (FeatureName(area), endpoint is null ? $"{request.Method} (no such address)" : operation);
        }

        return ("Web app", endpoint is null ? $"{request.Method} (static files)" : $"{request.Method} (pages)");
    }

    /// <summary>A route as its OpenAPI path reads: <c>/api/orgs/{orgId}/projects</c> for <c>api/orgs/{orgId:guid}/projects/</c>.</summary>
    internal static string RouteName(string route) => "/" + RouteConstraint().Replace(route, "{$1}").Trim('/');

    [System.Text.RegularExpressions.GeneratedRegex(@"\{(\**[A-Za-z0-9_]+)(?::[^{}]*)?\??\}")]
    private static partial System.Text.RegularExpressions.Regex RouteConstraint();

    /// <summary>An endpoint tag or /api/ area as the feature people know it by.</summary>
    internal static string FeatureName(string tag) => tag.ToLowerInvariant() switch
    {
        "annotations" => "Comments",
        "live" => "Comments in the extension",
        "presence" => "Live cursors",
        "docs" => "Docs",
        "boards" => "Boards",
        "kanban" or "kanbans" => "Kanban",
        "sites" => "Hosted sites",
        "issues" => "Issue trackers",
        "sharing" or "shares" or "public" => "Sharing",
        "notifications" => "Notifications",
        "storage" => "Storage",
        "media" => "Screenshots & media",
        "access" or "teams" => "Access & teams",
        "organizations" or "orgs" or "projects" => "Organisations & projects",
        "features" => "Product features",
        "me" => "Account",
        "admin" => "Administration",
        "appearance" => "Appearance",
        "activity" => "Activity",
        "auth" => "Sign-in",
        "system" => "System",
        _ => char.ToUpperInvariant(tag[0]) + tag[1..],
    };
}

/// <summary>The database work done for the request or hub message in progress, if any.</summary>
internal sealed class PerformanceScope
{
    private static readonly AsyncLocal<PerformanceScope?> CurrentScope = new();

    public double DbMs { get; private set; }
    public int DbQueries { get; private set; }

    public static PerformanceScope? Current => CurrentScope.Value;

    public static PerformanceScope Begin() => CurrentScope.Value = new PerformanceScope();

    public static void End() => CurrentScope.Value = null;

    public void AddQuery(double ms)
    {
        DbMs += ms;
        DbQueries++;
    }
}

/// <summary>Times each hub message, and opening and closing connections, under the live feature the hub belongs to.</summary>
internal sealed class PerformanceHubFilter(PerformanceRecorder recorder) : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var scope = PerformanceScope.Begin();
        var started = Stopwatch.GetTimestamp();
        var failed = true;
        try
        {
            var result = await next(invocationContext);
            failed = false;
            return result;
        }
        catch (HubException)
        {
            failed = false; // an answer the client is meant to get, such as "slow down"
            throw;
        }
        finally
        {
            PerformanceScope.End();
            recorder.Record(FeatureOf(invocationContext.Hub), invocationContext.HubMethodName,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds, scope.DbMs, scope.DbQueries, failed);
        }
    }

    public Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next) => TimeAsync(context, "(connect)", next);

    public Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next) =>
        TimeAsync(context, "(disconnect)", c => next(c, exception));

    private async Task TimeAsync(HubLifetimeContext context, string operation, Func<HubLifetimeContext, Task> next)
    {
        var scope = PerformanceScope.Begin();
        var started = Stopwatch.GetTimestamp();
        var failed = true;
        try
        {
            await next(context);
            failed = false;
        }
        finally
        {
            PerformanceScope.End();
            recorder.Record(FeatureOf(context.Hub), operation, Stopwatch.GetElapsedTime(started).TotalMilliseconds, scope.DbMs, scope.DbQueries, failed);
        }
    }

    private static string FeatureOf(Hub hub) => hub switch
    {
        Features.Presence.PresenceHub => "Live cursors",
        Features.Docs.DocsHub => "Live doc editing",
        _ => hub.GetType().Name,
    };
}

/// <summary>
/// Adds each query's time to the request or hub message it ran for. Queries outside both (saving buffered doc edits,
/// sending email, clean-ups) are recorded on their own as background work.
/// </summary>
internal sealed class PerformanceDbInterceptor(PerformanceRecorder recorder) : DbCommandInterceptor
{
    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Count(eventData);
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Count(eventData);
        return ValueTask.FromResult(result);
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Count(eventData);
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Count(eventData);
        return ValueTask.FromResult(result);
    }

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Count(eventData);
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default)
    {
        Count(eventData);
        return ValueTask.FromResult(result);
    }

    public override void CommandFailed(DbCommand command, CommandErrorEventData eventData) => Count(eventData);

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Count(eventData);
        return Task.CompletedTask;
    }

    private void Count(CommandEndEventData eventData)
    {
        var ms = eventData.Duration.TotalMilliseconds;
        if (PerformanceScope.Current is { } scope)
        {
            scope.AddQuery(ms);
        }
        else
        {
            recorder.Record(PerformanceTracking.BackgroundFeature, "Database queries", ms, ms, 1, eventData is CommandErrorEventData);
        }
    }
}

using System.Net.ServerSentEvents;
using System.Threading.Channels;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Auth;
using Pinmeld.Domain.Auditing;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Assistant;

public static class AssistantSetup
{
    public static IServiceCollection AddPinmeldAssistant(this IServiceCollection services)
    {
        services.AddOptions<AssistantOptions>().BindConfiguration(AssistantOptions.SectionName);
        // No overall timeout: answers stream for as long as AssistantOptions.TimeoutSeconds allows.
        services.AddHttpClient(AssistantClient.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton<AssistantSettings>();
        services.AddSingleton<AssistantClient>();
        services.AddSingleton<AssistantLimiter>();
        return services;
    }
}

/// <summary>How many rewrites and chat turns each person may ask for (<see cref="AssistantOptions.TurnsPerHour"/>).</summary>
public sealed class AssistantLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<Guid> _limiter;

    public AssistantLimiter(IOptions<AssistantOptions> options)
    {
        var perHour = Math.Max(1, options.Value.TurnsPerHour);
        _limiter = PartitionedRateLimiter.Create<Guid, Guid>(user => RateLimitPartition.GetTokenBucketLimiter(user, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = perHour,
            TokensPerPeriod = Math.Max(1, perHour / 12),
            ReplenishmentPeriod = TimeSpan.FromMinutes(5),
            QueueLimit = 0,
            AutoReplenishment = true,
        }));
    }

    public bool TryTake(Guid user)
    {
        using var lease = _limiter.AttemptAcquire(user);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}

/// <summary>What a chat turn streams: thinking, the answer's new text (delta), then the whole answer (done) or an error.</summary>
/// <param name="Text">delta: the new text; done: the whole answer.</param>
/// <param name="Usage">done: what the turn used.</param>
/// <param name="Message">error: what went wrong.</param>
public sealed record AssistantEvent(
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Text = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] AssistantUsage? Usage = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Message = null);

public static class AssistantEndpoints
{
    /// <summary>The model's answer to a chat turn, as server-sent events (<see cref="AssistantEvent"/>).</summary>
    public const string ChatPath = "/api/assistant/chat";

    public static IEndpointRouteBuilder MapAssistantEndpoints(this IEndpointRouteBuilder app)
    {
        var assistant = app.MapGroup("/api/assistant").WithTags("Assistant").RequireAuthorization();

        assistant.MapPost("/improve", ImproveAsync)
            .WithSummary("Rewrite a comment draft with the server's AI model (the extension's Improve button)");

        assistant.MapPost("/chat", ChatAsync)
            .WithSummary("One chat turn with the server's AI model, streamed as server-sent events: thinking, delta, then done or error. The server keeps no chats: send the earlier turns.");

        return app;
    }

    /// <summary>
    /// Who may use the server's model: people in the viewer (its session) and Pinmeld's own apps, not other apps people
    /// connected (MCP clients), which have their own models. The checks before every turn: a model, and turns left.
    /// </summary>
    private static async Task<(AssistantModel? Model, ProblemHttpResult? Problem)> ReadyAsync(CurrentUser currentUser, AssistantSettings settings, AssistantLimiter limiter, CancellationToken ct)
    {
        if (currentUser.ClientId is { } client && client != FirstPartyClientSeeder.ExtensionClientId && client != FirstPartyClientSeeder.DesktopClientId)
        {
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only Pinmeld's own apps can use the server's AI model."));
        }

        if (await settings.CurrentAsync(ct) is not { } model)
        {
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, title: "This server has no AI model. An administrator can set one up in the Admin panel."));
        }

        if (!limiter.TryTake(currentUser.Id!.Value))
        {
            return (null, TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests, title: "You've asked the AI model a lot in the last hour. Try again in a few minutes."));
        }

        return (model, null);
    }

    private static async Task<Results<Ok<AssistantAnswer>, ProblemHttpResult, ValidationProblem>> ImproveAsync(
        AssistantImproveRequest request, CurrentUser currentUser, AssistantSettings settings, AssistantLimiter limiter, AssistantClient client, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["text"] = ["Write something first."] });
        }

        var (model, problem) = await ReadyAsync(currentUser, settings, limiter, ct);
        if (problem is not null)
        {
            return problem;
        }

        try
        {
            var answer = await client.CompleteAsync(model!,
                [new AssistantMessage("system", AssistantPrompts.Improve), new AssistantMessage("user", AssistantPrompts.ForImprove(request))], null, ct);
            return TypedResults.Ok(answer);
        }
        catch (AssistantException e)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: e.Message);
        }
    }

    private static async Task<Results<ServerSentEventsResult<AssistantEvent>, ProblemHttpResult, ValidationProblem>> ChatAsync(
        AssistantChatRequest request, CurrentUser currentUser, AssistantSettings settings, AssistantLimiter limiter, AssistantClient client, HttpContext http)
    {
        var ct = http.RequestAborted;
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["message"] = ["Write a message first."] });
        }

        var (model, problem) = await ReadyAsync(currentUser, settings, limiter, ct);
        if (problem is not null)
        {
            return problem;
        }

        var events = Channel.CreateUnbounded<SseItem<AssistantEvent>>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        _ = Task.Run(async () =>
        {
            try
            {
                var answer = await client.CompleteAsync(model!, AssistantPrompts.ChatMessages(request), async text =>
                    await events.Writer.WriteAsync(text is null
                        ? new SseItem<AssistantEvent>(new AssistantEvent(), "thinking")
                        : new SseItem<AssistantEvent>(new AssistantEvent(Text: text), "delta"), ct), ct);
                await events.Writer.WriteAsync(new SseItem<AssistantEvent>(new AssistantEvent(answer.Text, answer.Usage), "done"), ct);
            }
            catch (AssistantException e)
            {
                await events.Writer.WriteAsync(new SseItem<AssistantEvent>(new AssistantEvent(Message: e.Message), "error"), CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                // The person went away.
            }
            finally
            {
                events.Writer.TryComplete();
            }
        }, CancellationToken.None);

        return TypedResults.ServerSentEvents(events.Reader.ReadAllAsync(ct));
    }

    /// <summary>Mapped under the admin-only group.</summary>
    public static RouteGroupBuilder MapAdminAssistantEndpoints(this RouteGroupBuilder admin)
    {
        admin.MapGet("/assistant", (AssistantSettings settings, CancellationToken ct) => settings.AdminAsync(ct))
            .WithSummary("The server's AI model, if any: offered to everyone for Improve and the chat");

        admin.MapPut("/assistant", async Task<Results<Ok<AdminAssistantResponse>, ValidationProblem>> (UpdateAssistantRequest request, AssistantSettings settings,
            CurrentUser currentUser, PinmeldDbContext db, AuditLog audit, CancellationToken ct) =>
        {
            if (await settings.SaveAsync(request, currentUser.Id!.Value, ct) is { } error)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["baseUrl"] = [error] });
            }

            audit.Record(AuditActions.AssistantChanged, null, "instance", (string?)null, new { request.Enabled, request.BaseUrl, request.Model });
            await db.SaveChangesAsync(ct);
            return TypedResults.Ok(await settings.AdminAsync(ct));
        }).WithSummary("Set the server's AI model, or turn it off. The API key is kept encrypted and never sent back.");

        admin.MapPost("/assistant/check", async Task<Results<Ok<AssistantCheckResponse>, ValidationProblem>> (UpdateAssistantRequest request,
            AssistantSettings settings, AssistantClient client, CancellationToken ct) =>
        {
            if (await settings.CandidateAsync(request, ct) is not { } model)
            {
                AssistantModel.Parse(request.BaseUrl, request.Model, null, out var error);
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["baseUrl"] = [error ?? "Check the address and model."] });
            }

            try
            {
                return TypedResults.Ok(new AssistantCheckResponse(true, await client.CheckAsync(model, ct)));
            }
            catch (AssistantException e)
            {
                return TypedResults.Ok(new AssistantCheckResponse(false, e.Message));
            }
        }).WithSummary("Check a model before saving it: its server answers and has it");

        return admin;
    }
}

/// <param name="Message">"qwen3:14b at ollama:11434" when it answered; what's wrong otherwise.</param>
public sealed record AssistantCheckResponse(bool Ok, string Message);

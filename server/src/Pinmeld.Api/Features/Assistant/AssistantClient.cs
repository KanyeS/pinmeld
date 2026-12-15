using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.Assistant;

/// <summary>What a turn used: tokens in and out, the model, and how long it took. Open models have no price.</summary>
public sealed record AssistantUsage(int InputTokens, int OutputTokens, double? CostUsd, string? Model, long DurationMs);

/// <summary>The model's answer, without any thinking it did first.</summary>
public sealed record AssistantAnswer(string Text, AssistantUsage Usage);

/// <summary>Something went wrong with the model, said so that people can act on it.</summary>
public sealed class AssistantException(string message) : Exception(message);

/// <summary>
/// Talks to the model's OpenAI-compatible API: <c>/models</c> to check it, <c>/chat/completions</c> (streamed) to answer.
/// The address is the administrator's, so it may be on this machine or its network (Ollama beside the server).
/// </summary>
public sealed class AssistantClient(IHttpClientFactory http, IOptions<AssistantOptions> options)
{
    public const string HttpClientName = "assistant";

    private static HttpRequestMessage Request(AssistantModel model, HttpMethod method, string path, object? body = null)
    {
        var request = new HttpRequestMessage(method, model.BaseUrl + path);
        if (model.ApiKey is { } key)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    /// <summary>Checks the model's server answers and has the model; returns "model at host".</summary>
    public async Task<string> CheckAsync(AssistantModel model, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        HttpResponseMessage response;
        try
        {
            response = await http.CreateClient(HttpClientName).SendAsync(Request(model, HttpMethod.Get, "/models"), timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw Unreachable(model, e);
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                throw new AssistantException(await ErrorAsync(response, model, ct));
            }

            if (response.IsSuccessStatusCode && await ReadJsonAsync(response, ct) is { } body
                && body["data"] is JsonArray { Count: > 0 } listed)
            {
                var ids = listed.Select(m => m?["id"]?.GetValue<string>()).OfType<string>().ToList();
                if (!ids.Any(id => id == model.Model || id == model.Model + ":latest" || model.Model == id + ":latest"))
                {
                    var some = string.Join(", ", ids.Take(8)) + (ids.Count > 8 ? "…" : "");
                    throw new AssistantException($"{new Uri(model.BaseUrl).Authority} has no model called {model.Model}. It has: {some}");
                }
            }
        }

        return model.Where;
    }

    /// <summary>One answer, streamed: <paramref name="onProgress"/> hears thinking (null text) and new text as it's written.</summary>
    public async Task<AssistantAnswer> CompleteAsync(AssistantModel model, IReadOnlyList<AssistantMessage> messages, Func<string?, Task>? onProgress, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.TimeoutSeconds));
        var body = new
        {
            model = model.Model,
            messages = messages.Select(m => new { role = m.Role, content = m.Content }),
            stream = true,
            stream_options = new { include_usage = true },
        };
        var answer = new Streamed(onProgress);
        try
        {
            using var request = Request(model, HttpMethod.Post, "/chat/completions", body);
            using var response = await http.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new AssistantException(await ErrorAsync(response, model, timeout.Token));
            }

            if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
            {
                // A server that doesn't stream answers in one piece.
                if (await ReadJsonAsync(response, timeout.Token) is { } whole)
                {
                    await answer.TakeAsync(whole);
                }
            }
            else
            {
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var reader = new StreamReader(stream);
                while (await reader.ReadLineAsync(timeout.Token) is { } line)
                {
                    if (!line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var data = line[5..].Trim();
                    if (data.Length == 0 || data == "[DONE]")
                    {
                        continue;
                    }

                    JsonNode? chunk;
                    try
                    {
                        chunk = JsonNode.Parse(data);
                    }
                    catch (JsonException)
                    {
                        continue;
                    }

                    if (chunk is not null)
                    {
                        await answer.TakeAsync(chunk);
                    }
                }
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw Unreachable(model, e);
        }

        var text = ThinkFilter.Visible(answer.Raw).Text.Trim();
        if (text.Length == 0)
        {
            throw new AssistantException("The model gave an empty answer.");
        }

        var usage = answer.Usage;
        int Count(string name) => usage?[name] is JsonValue v && v.TryGetValue<int>(out var n) && n > 0 ? n : 0;
        return new AssistantAnswer(text, new AssistantUsage(Count("prompt_tokens"), Count("completion_tokens"), null,
            answer.Model ?? model.Model, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds));
    }

    private static AssistantException Unreachable(AssistantModel model, Exception e) =>
        new(e is OperationCanceledException
            ? "The model took too long to answer."
            : $"Couldn't reach the model at {new Uri(model.BaseUrl).Authority}. Is it running?");

    private static async Task<JsonNode?> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>An OpenAI-style error body's message, or the status.</summary>
    private static async Task<string> ErrorAsync(HttpResponseMessage response, AssistantModel model, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        string? detail;
        try
        {
            var parsed = JsonNode.Parse(body);
            detail = parsed?["error"] switch
            {
                JsonObject error => error["message"]?.GetValue<string>(),
                JsonValue error => error.GetValue<string>(),
                _ => parsed?["message"]?.GetValue<string>(),
            };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            detail = body;
        }

        var first = (detail ?? "").Trim().Split('\n')[0];
        first = first.Length > 300 ? first[..300] : first;
        if (first.Length > 0)
        {
            return first;
        }

        return response.StatusCode == HttpStatusCode.NotFound
            ? $"{model.BaseUrl} has no chat API. Check the address: it usually ends in /v1."
            : $"The model's server answered {(int)response.StatusCode}.";
    }

    /// <summary>The answer as it streams in: its raw text, usage and model, passing on progress.</summary>
    private sealed class Streamed(Func<string?, Task>? onProgress)
    {
        /// <summary>Where reasoning models put their thinking, when not in a think tag.</summary>
        private static readonly string[] ReasoningFields = ["reasoning_content", "reasoning"];

        private readonly ThinkFilter _filter = new();
        private bool _thinking;

        public string Raw { get; private set; } = "";

        public JsonNode? Usage { get; private set; }

        public string? Model { get; private set; }

        public async Task TakeAsync(JsonNode chunk)
        {
            if (chunk["error"] is { } error)
            {
                var message = error is JsonObject ? error["message"]?.GetValue<string>() : error.GetValue<string>();
                throw new AssistantException((message ?? "The model failed.").Split('\n')[0]);
            }

            if (chunk["model"] is JsonValue model && model.TryGetValue<string>(out var name))
            {
                Model = name;
            }

            if (chunk["usage"] is JsonObject usage)
            {
                Usage = usage;
            }

            var choice = chunk["choices"]?[0];
            var delta = choice?["delta"] as JsonObject ?? choice?["message"] as JsonObject;
            if (delta is null)
            {
                return;
            }

            var reasoning = ReasoningFields.Any(k => delta[k] is JsonValue v && v.TryGetValue<string>(out var r) && r.Length > 0);
            if (reasoning && !_thinking)
            {
                _thinking = true;
                await (onProgress?.Invoke(null) ?? Task.CompletedTask);
            }

            if (delta["content"] is JsonValue content && content.TryGetValue<string>(out var text) && text.Length > 0)
            {
                Raw += text;
                var (added, thinking) = _filter.Push(Raw);
                if (thinking && !_thinking)
                {
                    _thinking = true;
                    await (onProgress?.Invoke(null) ?? Task.CompletedTask);
                }

                if (added.Length > 0)
                {
                    await (onProgress?.Invoke(added) ?? Task.CompletedTask);
                }
            }
        }
    }
}

/// <summary>
/// Hides a reasoning model's thinking: a <c>&lt;think&gt;…&lt;/think&gt;</c> block at the start of its answer, even
/// while the tag is still being written.
/// </summary>
public sealed class ThinkFilter
{
    private int _shown;

    public static (string Text, bool Thinking) Visible(string raw)
    {
        var start = raw.TrimStart();
        if (start.StartsWith("<think>", StringComparison.Ordinal))
        {
            var end = start.IndexOf("</think>", StringComparison.Ordinal);
            return end < 0 ? ("", true) : (start[(end + "</think>".Length)..].TrimStart(), false);
        }

        return "<think>".StartsWith(start, StringComparison.Ordinal) ? ("", false) : (raw, false);
    }

    /// <summary>The text so far: what's newly shown, and whether the model is thinking.</summary>
    public (string Added, bool Thinking) Push(string raw)
    {
        var (visible, thinking) = Visible(raw);
        var added = visible.Length > _shown ? visible[_shown..] : "";
        _shown = visible.Length;
        return (added, thinking);
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using Pinmeld.Tests.Infrastructure;
using Pinmeld.Tests.Network;

namespace Pinmeld.Tests.Features;

public sealed record AdminAssistantDto(bool Enabled, string BaseUrl, string Model, bool HasKey, bool FromConfiguration, string? Name, int TurnsPerHour, bool NeedsKey);

public sealed record AssistantInfoDto(string Name, string Model);

public sealed record FeaturesWithAssistantDto(AssistantInfoDto? Assistant);

public sealed record AssistantUsageDto(int InputTokens, int OutputTokens, double? CostUsd, string? Model);

public sealed record AssistantAnswerDto(string Text, AssistantUsageDto Usage);

public sealed record AssistantCheckDto(bool Ok, string Message);

/// <summary>
/// The server's AI model: an administrator sets an OpenAI-compatible model (Ollama and the like), and everyone can then
/// use it for Improve and the chat, without anything on their own computer. The model is instance-wide, so these run on
/// their own server, one at a time, and put it back.
/// </summary>
[Collection(NetworkTestGroup.Name)]
public sealed class AssistantTests(PinmeldApiFactory factory)
{
    private const string Model = "http://ollama.test:11434/v1";

    /// <summary>The model's server answers each chat with these chunks, streamed the OpenAI way.</summary>
    private void Answer(params string[] contents)
    {
        factory.Outbound.Responders[$"{Model}/chat/completions"] = (_, _) =>
        {
            var events = contents.Select(c => $"data: {JsonSerializer.Serialize(new { model = "qwen3:14b", choices = new[] { new { delta = new { content = c } } } })}\n\n");
            var body = string.Concat(events) + "data: {\"usage\":{\"prompt_tokens\":40,\"completion_tokens\":6}}\n\ndata: [DONE]\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
        };
        factory.Outbound.Responders[$"{Model}/models"] = (_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"id":"qwen3:14b"},{"id":"gemma3:12b"}]}""") };
    }

    private static async Task<AssistantInfoDto?> OfferedAsync(HttpClient client) =>
        (await (await client.GetAsync(new Uri("/api/features", UriKind.Relative))).ReadAsync<FeaturesWithAssistantDto>()).Assistant;

    [Fact]
    public async Task An_administrator_sets_a_model_and_everyone_can_improve_and_chat_with_it()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (person, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var _person = person;
        Answer("<think>They want", " a rewrite</think>\n", "The Save button ", "does nothing.");
        try
        {
            Assert.Null(await OfferedAsync(person));
            await person.PostJsonAsync("/api/assistant/improve", new { text = "save broken" }).ExpectAsync(HttpStatusCode.NotFound);

            // Checked before it's saved, then saved with its key, which is never sent back.
            using (var check = await admin.PostJsonAsync("/api/admin/assistant/check", new { enabled = true, baseUrl = Model + "/", model = "qwen3:14b" }))
            {
                Assert.Equal(new AssistantCheckDto(true, "qwen3:14b at ollama.test:11434"), await check.ReadAsync<AssistantCheckDto>());
            }

            using (var check = await admin.PostJsonAsync("/api/admin/assistant/check", new { enabled = true, baseUrl = Model, model = "llama3.3" }))
            {
                Assert.Equal(new AssistantCheckDto(false, "ollama.test:11434 has no model called llama3.3. It has: qwen3:14b, gemma3:12b"),
                    await check.ReadAsync<AssistantCheckDto>());
            }

            using (var saved = await admin.PutJsonAsync("/api/admin/assistant", new { enabled = true, baseUrl = Model + "/", model = "qwen3:14b", apiKey = "secret-key" }))
            {
                var body = await saved.ReadAsync<AdminAssistantDto>();
                Assert.Equal(new AdminAssistantDto(true, Model, "qwen3:14b", true, false, "Qwen3", 60, false), body);
                Assert.DoesNotContain("secret-key", JsonSerializer.Serialize(body), StringComparison.Ordinal);
            }

            Assert.Equal(new AssistantInfoDto("Qwen3", "qwen3:14b"), await OfferedAsync(person));

            using (var improved = await person.PostJsonAsync("/api/assistant/improve", new
            {
                text = "save broken",
                url = "https://shop.test/cart",
                page = new { title = "Cart", element = new { tag = "button", selector = "#save", text = "Save" } },
            }))
            {
                var answer = await improved.ReadAsync<AssistantAnswerDto>();
                Assert.Equal("The Save button does nothing.", answer.Text);
                Assert.Equal(new AssistantUsageDto(40, 6, null, "qwen3:14b"), answer.Usage);
            }

            var sent = factory.Outbound.To($"{Model}/chat/completions").Last();
            Assert.Equal("Bearer secret-key", sent.Request.Headers.Authorization?.ToString());
            using (var request = JsonDocument.Parse(sent.Body))
            {
                var messages = request.RootElement.GetProperty("messages");
                Assert.Contains("Output only the finished comment", messages[0].GetProperty("content").GetString(), StringComparison.Ordinal);
                Assert.Equal("<page_url>\nhttps://shop.test/cart\n</page_url>\n<page_title>\nCart\n</page_title>\n<element>\ntag: button\nselector: #save\n</element>\n<element_text>\nSave\n</element_text>\n<draft>\nsave broken\n</draft>",
                    messages[1].GetProperty("content").GetString());
            }

            // A chat turn streams back, with the earlier turns sent on (the server keeps no chats).
            using (var chat = await person.PostJsonAsync("/api/assistant/chat", new
            {
                message = "And now?",
                context = "<thread/>",
                history = new object[] { new { role = "user", text = "Hi", context = "<page/>" }, new { role = "assistant", text = "Hello." } },
            }))
            {
                Assert.Equal(HttpStatusCode.OK, chat.StatusCode);
                Assert.Equal("text/event-stream", chat.Content.Headers.ContentType?.MediaType);
                var stream = await chat.Content.ReadAsStringAsync();
                Assert.Matches("^event: thinking\n", stream);
                Assert.Contains("event: delta\ndata: {\"text\":\"The Save button \"", stream, StringComparison.Ordinal);
                Assert.Contains("event: done\ndata: {\"text\":\"The Save button does nothing.\",\"usage\":{\"inputTokens\":40", stream, StringComparison.Ordinal);
            }

            using (var request = JsonDocument.Parse(factory.Outbound.To($"{Model}/chat/completions").Last().Body))
            {
                var messages = request.RootElement.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("content").GetString()).ToList();
                Assert.StartsWith("You are the assistant inside Pinmeld", messages[0], StringComparison.Ordinal);
                Assert.Equal(["<attached>\n<page/>\n</attached>\n<message>\nHi\n</message>", "Hello.", "<attached>\n<thread/>\n</attached>\n<message>\nAnd now?\n</message>"], messages[1..]);
            }

            // The model's own errors reach the person, said plainly.
            factory.Outbound.Responders[$"{Model}/chat/completions"] = (_, _) =>
                new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":{"message":"model \"qwen3:14b\" not found, try pulling it first"}}""") };
            using (var failed = await person.PostJsonAsync("/api/assistant/chat", new { message = "Hi" }))
            {
                var stream = await failed.Content.ReadAsStringAsync();
                Assert.StartsWith("event: error\ndata: ", stream, StringComparison.Ordinal);
                using var error = JsonDocument.Parse(stream["event: error\ndata: ".Length..].Trim());
                Assert.Equal("model \"qwen3:14b\" not found, try pulling it first", error.RootElement.GetProperty("message").GetString());
            }

            await person.PostJsonAsync("/api/assistant/chat", new { message = "  " }).ExpectAsync(HttpStatusCode.BadRequest);
            await person.PutJsonAsync("/api/admin/assistant", new { enabled = false }).ExpectAsync(HttpStatusCode.Forbidden);

            // Turned off: offered to no one, and the key is kept for turning it on again.
            using (var off = await admin.PutJsonAsync("/api/admin/assistant", new { enabled = false, baseUrl = Model, model = "qwen3:14b" }))
            {
                Assert.Equal(new AdminAssistantDto(false, Model, "qwen3:14b", true, false, null, 60, false), await off.ReadAsync<AdminAssistantDto>());
            }

            Assert.Null(await OfferedAsync(person));
            await person.PostJsonAsync("/api/assistant/chat", new { message = "Hi" }).ExpectAsync(HttpStatusCode.NotFound);
        }
        finally
        {
            await admin.PutJsonAsync("/api/admin/assistant", new { enabled = false, baseUrl = "", model = "", apiKey = "" }).ExpectAsync(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Malformed_models_are_refused()
    {
        using var admin = await factory.SignInAsAdminAsync();
        await admin.PutJsonAsync("/api/admin/assistant", new { enabled = true, baseUrl = "ftp://ollama.test", model = "qwen3" }).ExpectAsync(HttpStatusCode.BadRequest);
        await admin.PutJsonAsync("/api/admin/assistant", new { enabled = true, baseUrl = Model, model = " " }).ExpectAsync(HttpStatusCode.BadRequest);
        using var unchanged = await admin.GetAsync(new Uri("/api/admin/assistant", UriKind.Relative));
        Assert.False((await unchanged.ReadAsync<AdminAssistantDto>()).Enabled);
    }
}

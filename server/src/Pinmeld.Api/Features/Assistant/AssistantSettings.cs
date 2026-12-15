using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Domain.Settings;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Assistant;

/// <summary>
/// <c>Pinmeld:Assistant</c>: an AI model on the server, for people who don't run one on their own computer: any server
/// with an OpenAI-compatible chat API (Ollama, vLLM, LM Studio, llama.cpp, LocalAI, or a hosted API), e.g.
/// <c>Pinmeld__Assistant__BaseUrl=http://ollama:11434/v1</c> and <c>Pinmeld__Assistant__Model=qwen3:14b</c>. These are
/// starting values: once an instance administrator sets the model in the Admin panel, their choice wins.
/// The model only rewrites comment drafts and chats; it has no tools and changes nothing itself.
/// </summary>
public sealed class AssistantOptions
{
    public const string SectionName = "Pinmeld:Assistant";

    /// <summary>The API's root, the part before <c>/chat/completions</c>. Empty: no model on the server.</summary>
    public string BaseUrl { get; set; } = "";

    public string Model { get; set; } = "";

    /// <summary>Sent as a bearer token, if the model's server needs one.</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>How many rewrites and chat turns each person may ask for in an hour.</summary>
    public int TurnsPerHour { get; set; } = 60;

    /// <summary>A turn longer than this is given up on.</summary>
    public int TimeoutSeconds { get; set; } = 170;
}

/// <summary>The model to use: its server's API root (no trailing slash), its name there, and its key.</summary>
public sealed record AssistantModel(string BaseUrl, string Model, string? ApiKey)
{
    /// <summary>What it's called where people see it ("Qwen3").</summary>
    public string Name => AssistantPrompts.NameOf(Model);

    /// <summary>"qwen3:14b at ollama:11434".</summary>
    public string Where => $"{Model} at {new Uri(BaseUrl).Authority}";

    /// <summary>The settings as typed, checked: null and what's wrong, or the model.</summary>
    public static AssistantModel? Parse(string? baseUrl, string? model, string? apiKey, out string? error)
    {
        error = null;
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            error = "The model's address must be a web address starting with http:// or https://, such as http://ollama:11434/v1.";
            return null;
        }

        var name = model?.Trim() ?? "";
        if (name.Length is 0 or > 200)
        {
            error = "Name the model to use, such as qwen3:14b.";
            return null;
        }

        var root = new UriBuilder(url) { Query = "", Fragment = "" }.Uri.AbsoluteUri.TrimEnd('/');
        return new AssistantModel(root, name, string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim());
    }
}

/// <summary>What the apps are told about the server's model (in <c>/api/features</c>): null when there's none.</summary>
/// <param name="Name">What it's called where people see it ("Qwen3").</param>
/// <param name="Model">Its name on its server ("qwen3:14b").</param>
public sealed record AssistantInfo(string Name, string Model);

/// <summary>The server's model, as administrators set it (or the configuration, until they do).</summary>
public sealed class AssistantSettings(IServiceScopeFactory scopes, IOptions<AssistantOptions> options, IDataProtectionProvider protection, TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);
    private readonly IDataProtector _protector = protection.CreateProtector("Pinmeld.Assistant.v1");
    private volatile Cached? _cached;

    private sealed record Cached(AssistantModel? Model, Saved? Saved, DateTimeOffset At);

    /// <summary>As kept in <see cref="InstanceSetting.Assistant"/>: the key encrypted.</summary>
    internal sealed record Saved(bool Enabled, string BaseUrl, string Model, string? ProtectedApiKey);

    /// <summary>The model to use now, or null when the server has none (or its key can't be read).</summary>
    public async Task<AssistantModel?> CurrentAsync(CancellationToken ct) => (await LoadAsync(ct)).Model;

    public async Task<AssistantInfo?> InfoAsync(CancellationToken ct) =>
        await CurrentAsync(ct) is { } model ? new AssistantInfo(model.Name, model.Model) : null;

    /// <summary>For the Admin panel: the settings in use, and where they come from. Never the key itself.</summary>
    public async Task<AdminAssistantResponse> AdminAsync(CancellationToken ct)
    {
        var cached = await LoadAsync(ct);
        var o = options.Value;
        if (cached.Saved is { } saved)
        {
            return new AdminAssistantResponse(saved.Enabled, saved.BaseUrl, saved.Model, saved.ProtectedApiKey is not null, false,
                cached.Model?.Name, o.TurnsPerHour, saved.Enabled && saved.ProtectedApiKey is not null && cached.Model is null);
        }

        return new AdminAssistantResponse(cached.Model is not null, o.BaseUrl, o.Model, o.ApiKey.Length > 0, cached.Model is not null,
            cached.Model?.Name, o.TurnsPerHour, false);
    }

    /// <summary>The model an administrator is about to save, checked, with the saved key when they leave it unchanged (null).</summary>
    public async Task<AssistantModel?> CandidateAsync(UpdateAssistantRequest request, CancellationToken ct)
    {
        var key = request.ApiKey ?? (await CurrentAsync(ct))?.ApiKey;
        return AssistantModel.Parse(request.BaseUrl, request.Model, key, out _);
    }

    /// <summary>An administrator sets the model (or turns it off). ApiKey: null keeps the saved one, empty removes it.</summary>
    public async Task<string?> SaveAsync(UpdateAssistantRequest request, Guid userId, CancellationToken ct)
    {
        var current = (await LoadAsync(ct)).Saved;
        string baseUrl = request.BaseUrl?.Trim() ?? "", model = request.Model?.Trim() ?? "";
        if (request.Enabled || baseUrl.Length > 0)
        {
            if (AssistantModel.Parse(baseUrl, model, null, out var error) is not { } parsed)
            {
                return error;
            }

            (baseUrl, model) = (parsed.BaseUrl, parsed.Model);
        }

        var key = request.ApiKey switch
        {
            null => current?.ProtectedApiKey ?? (options.Value.ApiKey.Length > 0 && current is null ? _protector.Protect(options.Value.ApiKey) : null),
            { Length: 0 } => null,
            var k => _protector.Protect(k.Trim()),
        };

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var setting = await db.InstanceSettings.SingleOrDefaultAsync(s => s.Key == InstanceSetting.Assistant, ct);
        if (setting is null)
        {
            setting = new InstanceSetting { Key = InstanceSetting.Assistant, Value = "" };
            db.InstanceSettings.Add(setting);
        }

        setting.Value = JsonSerializer.Serialize(new Saved(request.Enabled, baseUrl, model, key), Json);
        setting.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        setting.UpdatedByUserId = userId;
        await db.SaveChangesAsync(ct);
        _cached = null;
        return null;
    }

    private async Task<Cached> LoadAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (_cached is { } cached && now - cached.At < CacheFor)
        {
            return cached;
        }

        Saved? saved;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            var row = await db.InstanceSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == InstanceSetting.Assistant, ct);
            saved = row is null ? null : JsonSerializer.Deserialize<Saved>(row.Value, Json);
        }

        AssistantModel? model;
        if (saved is not null)
        {
            model = saved.Enabled && Unprotect(saved.ProtectedApiKey, out var key)
                ? AssistantModel.Parse(saved.BaseUrl, saved.Model, key, out _)
                : null;
        }
        else
        {
            var o = options.Value;
            model = o.BaseUrl.Length > 0 ? AssistantModel.Parse(o.BaseUrl, o.Model, o.ApiKey, out _) : null;
        }

        _cached = new Cached(model, saved, now);
        return _cached;
    }

    /// <summary>The saved key, or false if it was encrypted with keys this server doesn't have (it must be entered again).</summary>
    private bool Unprotect(string? protectedKey, out string? key)
    {
        key = null;
        if (protectedKey is null)
        {
            return true;
        }

        try
        {
            key = _protector.Unprotect(protectedKey);
            return true;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }
}

/// <param name="Enabled">The model is offered to everyone on this server.</param>
/// <param name="HasKey">An API key is kept (it's never sent back).</param>
/// <param name="FromConfiguration">Set in the server's configuration, not yet changed in the Admin panel.</param>
/// <param name="Name">What people see it called, when it's on.</param>
/// <param name="TurnsPerHour">How many rewrites and chat turns each person may ask for in an hour (configuration).</param>
/// <param name="NeedsKey">The saved key can't be read on this server (its keys changed): enter it again.</param>
public sealed record AdminAssistantResponse(bool Enabled, string BaseUrl, string Model, bool HasKey, bool FromConfiguration, string? Name, int TurnsPerHour, bool NeedsKey);

/// <param name="ApiKey">Null keeps the saved key; empty removes it.</param>
public sealed record UpdateAssistantRequest(
    bool Enabled,
    [property: System.ComponentModel.DataAnnotations.StringLength(500)] string? BaseUrl,
    [property: System.ComponentModel.DataAnnotations.StringLength(200)] string? Model,
    [property: System.ComponentModel.DataAnnotations.StringLength(500)] string? ApiKey = null);

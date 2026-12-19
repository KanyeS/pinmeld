using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Settings;
using Pinmeld.Infrastructure;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Updates;

/// <summary>
/// Updates of Pinmeld itself. The server learns of new releases from GitHub (<see cref="UpdateChecker"/>) and tells its
/// administrators: by email when it can send one, and in the app. Installing is the updater's job, a container of its own
/// with the Docker socket (deploy/updater/updater.sh), which comes only if the person running the server asked for it
/// (<c>docker compose --profile updates</c>). It asks every few minutes whether to install; the answer is yes when an
/// administrator turned automatic updates on and it's the install hour, or asked for the update now. It has the database
/// backed up first, and says how it went, which administrators are told too.
/// </summary>
public sealed partial class UpdateService(
    IServiceScopeFactory scopes,
    IHttpClientFactory httpClients,
    IOptions<UpdateOptions> options,
    IEmailSender email,
    IConfiguration configuration,
    DataPaths paths,
    TimeProvider clock,
    ILogger<UpdateService> logger) : IDisposable
{
    public const string HttpClientName = "pinmeld-updates";

    /// <summary>How recently the updater must have asked for it to count as running.</summary>
    public static readonly TimeSpan UpdaterGone = TimeSpan.FromMinutes(30);

    /// <summary>Backups made before an update that are kept (the oldest go).</summary>
    public const int BackupsKept = 3;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly SemaphoreSlim _saving = new(1, 1);
    private readonly Lock _updaterLock = new();
    private UpdaterSeen? _updater;
    private InstallProgress? _installing;

    public static string Current => AppVersion.Current;

    public static ReleaseVersion? CurrentRelease => ReleaseVersion.Parse(AppVersion.Current);

    /// <summary>Why this server doesn't check for releases, or null when it does.</summary>
    public string? ChecksOff =>
        !options.Value.Check ? "Checking for new versions is turned off in the server's configuration (Pinmeld:Updates:Check)."
        : CurrentRelease is null ? "This is a development build, not a release, so there's nothing to compare."
        : null;

    /* ------------------------------------------------------------------ state */

    public async Task<SavedUpdates> LoadAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var row = await db.InstanceSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == InstanceSetting.Updates, ct);
        return row is null ? new SavedUpdates() : JsonSerializer.Deserialize<SavedUpdates>(row.Value, Json) ?? new SavedUpdates();
    }

    private async Task<SavedUpdates> ChangeAsync(Func<SavedUpdates, SavedUpdates> change, Guid? userId, CancellationToken ct)
    {
        await _saving.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            var row = await db.InstanceSettings.SingleOrDefaultAsync(s => s.Key == InstanceSetting.Updates, ct);
            if (row is null)
            {
                row = new InstanceSetting { Key = InstanceSetting.Updates, Value = "" };
                db.InstanceSettings.Add(row);
            }

            var saved = row.Value.Length == 0 ? new SavedUpdates() : JsonSerializer.Deserialize<SavedUpdates>(row.Value, Json) ?? new SavedUpdates();
            var changed = change(saved);
            row.Value = JsonSerializer.Serialize(changed, Json);
            row.UpdatedAt = clock.GetUtcNow().UtcDateTime;
            if (userId is not null)
            {
                row.UpdatedByUserId = userId;
            }

            await db.SaveChangesAsync(ct);
            return changed;
        }
        finally
        {
            _saving.Release();
        }
    }

    /// <summary>The newest release, when it's newer than this server. Unit-tested through the endpoints.</summary>
    public static SavedRelease? Available(SavedUpdates saved) =>
        saved.Latest is { } latest && ReleaseVersion.Parse(latest.Version) is { } version && CurrentRelease is { } current && version > current
            ? latest
            : null;

    public UpdaterSeen? Updater
    {
        get
        {
            lock (_updaterLock)
            {
                return _updater is { } seen && clock.GetUtcNow() - seen.At < UpdaterGone ? seen : null;
            }
        }
    }

    /// <summary>
    /// The install under way and how far it's got, going by what the updater has asked for (so any version of its script
    /// shows progress). Null before it starts, after it reports, and once it's been quiet so long that it must have stopped.
    /// Kept in memory: the restart that ends an install clears it.
    /// </summary>
    public InstallProgress? Installing
    {
        get
        {
            lock (_updaterLock)
            {
                return _installing is { } now && clock.GetUtcNow() - now.At < UpdaterGone ? now : null;
            }
        }
    }

    private void SetInstalling(InstallProgress? progress)
    {
        lock (_updaterLock)
        {
            _installing = progress;
        }
    }

    public Task<SavedUpdates> SetAutoAsync(bool auto, Guid userId, CancellationToken ct) =>
        ChangeAsync(s => s with { Auto = auto }, userId, ct);

    /// <summary>Asks the updater to install the newest release when it next checks (within minutes).</summary>
    public Task<SavedUpdates> RequestInstallAsync(string version, Guid userId, CancellationToken ct) =>
        ChangeAsync(s => s with { InstallRequested = version }, userId, ct);

    /* ------------------------------------------------------------------ checking */

    /// <summary>Asks GitHub for the newest release, and tells administrators about one they haven't heard of.</summary>
    public async Task<SavedUpdates> CheckAsync(CancellationToken ct)
    {
        var o = options.Value;
        var http = httpClients.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{o.ApiUrl.TrimEnd('/')}/repos/{o.Repository}/releases/latest");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Pinmeld", Current.Split('+')[0]));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var release = await response.Content.ReadFromJsonAsync<GitHubRelease>(Json, ct)
            ?? throw new InvalidOperationException("GitHub's answer was empty.");
        if (ReleaseVersion.Parse(release.TagName) is not { } version)
        {
            throw new InvalidOperationException($"The newest release's tag isn't a version: {release.TagName}");
        }

        var latest = new SavedRelease(version.ToString(), release.HtmlUrl ?? "", release.PublishedAt);
        var saved = await ChangeAsync(s => s with { Latest = latest, CheckedAt = clock.GetUtcNow() }, null, ct);
        if (Available(saved) is { } available && saved.NotifiedVersion != available.Version)
        {
            await NotifyAdminsAsync($"Pinmeld {available.Version} is available", NewReleaseText(saved, available), ct);
            saved = await ChangeAsync(s => s with { NotifiedVersion = available.Version }, null, ct);
        }

        return saved;
    }

    private string NewReleaseText(SavedUpdates saved, SavedRelease release)
    {
        var how = saved.Auto
            ? $"Automatic updates are on: it installs at {options.Value.InstallHour:00}:00 (server time) if the updater is running."
            : "Automatic updates are off: install it from Admin → Updates (with the updater running), or update the server by hand.";
        return $"""
            Pinmeld {release.Version} is out. This server runs {Current.Split('+')[0]}.

            {how}

            What's new: {release.Url}
            Admin → Updates: {AdminLink()}
            """;
    }

    /* ------------------------------------------------------------------ the updater */

    /// <summary>
    /// The updater asks what to do: the version to install, or nothing. It says which image the server runs and what stops it
    /// installing, if anything (an image built here, or pinned to one build).
    /// </summary>
    public async Task<string?> PlanAsync(string? image, string? problem, CancellationToken ct)
    {
        lock (_updaterLock)
        {
            var now = clock.GetUtcNow();
            // Asking again means it isn't installing: whatever it was doing has ended.
            _installing = null;
            _updater = new UpdaterSeen(now, Trim(image, 300), Trim(problem, 300), _updater is { } before ? now - before.At : null);
        }

        if (!string.IsNullOrWhiteSpace(problem))
        {
            return null;
        }

        var saved = await LoadAsync(ct);
        var version = Install(saved, clock.GetLocalNow().Hour, options.Value.InstallHour);
        if (version is not null)
        {
            SetInstalling(new InstallProgress(version, InstallStep.Backup, clock.GetUtcNow()));
        }

        return version;
    }

    /// <summary>Whether to install now, and what. Unit-tested.</summary>
    public static string? Install(SavedUpdates saved, int hour, int installHour)
    {
        if (Available(saved) is not { } available)
        {
            return null;
        }

        if (saved.InstallRequested == available.Version)
        {
            return available.Version;
        }

        // A release that failed to install isn't tried again by itself: an administrator asks, once it's looked at.
        var failedBefore = saved.LastInstall is { Ok: false } last && last.To == available.Version;
        return saved.Auto && hour == installHour && !failedBefore ? available.Version : null;
    }

    /// <summary>A copy of the database, made just before an update, so a release's migration can be undone by hand.</summary>
    public async Task<string> BackupAsync(CancellationToken ct)
    {
        var folder = Path.Combine(paths.Root, "backups");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"pinmeld-before-update-{clock.GetUtcNow():yyyyMMdd-HHmmss}.db");
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            // The path is ours, never a request's.
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"VACUUM INTO '{path.Replace("'", "''", StringComparison.Ordinal)}'", ct);
#pragma warning restore EF1002
        }

        foreach (var old in Directory.GetFiles(folder, "pinmeld-before-update-*.db").OrderDescending().Skip(BackupsKept))
        {
            File.Delete(old);
        }

        Log.BackedUp(logger, path);
        if (Installing is { } now)
        {
            SetInstalling(now with { Step = InstallStep.Download, At = clock.GetUtcNow() });
        }

        return path;
    }

    /// <summary>The updater says how an install went (from whichever version is running afterwards).</summary>
    public async Task ReportAsync(string from, string to, bool ok, string message, CancellationToken ct)
    {
        var result = new SavedInstall(Trim(from, 50) ?? "", Trim(to, 50) ?? "", ok, Trim(message, 1000) ?? "", clock.GetUtcNow());
        await ChangeAsync(s => s with { LastInstall = result, InstallRequested = null }, null, ct);
        SetInstalling(null);
        if (ok)
        {
            await NotifyAdminsAsync($"Pinmeld updated to {result.To}", $"""
                The updater installed Pinmeld {result.To} (it was {result.From}). A copy of the database from just before is in
                the server's backups folder.

                Admin → Updates: {AdminLink()}
                """, ct);
        }
        else
        {
            await NotifyAdminsAsync($"Pinmeld couldn't update to {result.To}", $"""
                The updater tried to install Pinmeld {result.To} and went back to {result.From}, which is running.

                {result.Message}

                It won't try {result.To} again by itself. Admin → Updates: {AdminLink()}
                """, ct);
        }
    }

    /* ------------------------------------------------------------------ telling administrators */

    private async Task NotifyAdminsAsync(string subject, string text, CancellationToken ct)
    {
        if (!email.IsConfigured)
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var admins = await db.Users.AsNoTracking().Where(u => u.IsSystemAdmin && !u.IsDisabled).Select(u => u.Email).ToListAsync(ct);
        foreach (var address in admins.Where(a => a.Contains('@', StringComparison.Ordinal)))
        {
            try
            {
                await email.SendAsync(address, subject, text, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.EmailFailed(logger, e);
            }
        }
    }

    private string AdminLink() => $"{(configuration["Pinmeld:PublicUrl"] ?? "").TrimEnd('/')}/admin/updates";

    private static string? Trim(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length <= max ? value.Trim() : value.Trim()[..max];

    public void Dispose() => _saving.Dispose();

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Backed up the database before an update, to {Path}")]
        public static partial void BackedUp(ILogger logger, string path);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't email an administrator about an update")]
        public static partial void EmailFailed(ILogger logger, Exception ex);

        [LoggerMessage(Level = LogLevel.Information, Message = "Couldn't check for a new version of Pinmeld: {Reason}")]
        public static partial void CheckFailed(ILogger logger, string reason);
    }

    internal static void CheckFailed(ILogger logger, string reason) => Log.CheckFailed(logger, reason);

    private sealed record GitHubRelease(
        [property: JsonPropertyName("tag_name")] string TagName,
        [property: JsonPropertyName("html_url")] string? HtmlUrl,
        [property: JsonPropertyName("published_at")] DateTimeOffset? PublishedAt);
}

/// <summary>What the server keeps about updates (instance setting <c>updates</c>).</summary>
public sealed record SavedUpdates
{
    public bool Auto { get; init; }

    public SavedRelease? Latest { get; init; }

    public DateTimeOffset? CheckedAt { get; init; }

    /// <summary>The newest release administrators were told about, so each is announced once.</summary>
    public string? NotifiedVersion { get; init; }

    /// <summary>A release an administrator asked to install now.</summary>
    public string? InstallRequested { get; init; }

    public SavedInstall? LastInstall { get; init; }
}

public sealed record SavedRelease(string Version, string Url, DateTimeOffset? PublishedAt);

public sealed record SavedInstall(string From, string To, bool Ok, string Message, DateTimeOffset At);

/// <summary>
/// The updater's last visit: the image it found the server running, what stops it installing, and how long it had been since
/// the visit before (null for the first since the server started).
/// </summary>
public sealed record UpdaterSeen(DateTimeOffset At, string? Image, string? Problem, TimeSpan? Every);

/// <summary>An install under way: the version, the step it's on (<see cref="InstallStep"/>) and since when.</summary>
public sealed record InstallProgress(string Version, string Step, DateTimeOffset At);

/// <summary>The steps of an install the server can see. The restart after them it can't: it's the one restarting.</summary>
public static class InstallStep
{
    public const string Backup = "backup";
    public const string Download = "download";
}

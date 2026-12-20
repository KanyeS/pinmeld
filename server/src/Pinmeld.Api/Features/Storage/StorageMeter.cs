using System.Globalization;
using System.Text.Json;
using Pinmeld.Domain.Settings;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.Storage;

/// <summary>
/// <c>Pinmeld:Storage</c>: storage caps when the server starts, e.g. <c>Pinmeld__Storage__TotalLimitBytes=21474836480</c>.
/// Once an instance administrator saves caps on the Storage page, theirs win.
/// </summary>
public sealed class StorageOptions
{
    public const string SectionName = "Pinmeld:Storage";

    /// <summary>The most the whole server may store (files and database); null for no cap.</summary>
    public long? TotalLimitBytes { get; set; }

    /// <summary>The most each organisation may store unless it has its own cap; null for no cap.</summary>
    public long? DefaultOrgLimitBytes { get; set; }

    /// <summary>Administrators are warned from this share of a cap, in percent.</summary>
    public int WarnPercent { get; set; } = 80;
}

/// <param name="FromAdmin">True once an administrator saved caps, false while they come from the configuration.</param>
public sealed record StorageLimits(long? TotalBytes, long? DefaultOrgBytes, int WarnPercent, bool FromAdmin);

/// <summary>What an organisation stores: its files in the media store, and its docs, history and screenshots in the database.</summary>
internal sealed record OrgUsage(string Name, long FileBytes, long DatabaseBytes, long? LimitBytes)
{
    public long TotalBytes => FileBytes + DatabaseBytes;
}

/// <param name="FileBytes">Every file in the media store, including unattached ones.</param>
/// <param name="DatabaseBytes">The database's used pages (freed pages are reused, so deleting shrinks this straight away).</param>
/// <param name="DatabaseFileBytes">The database file on disk, with its write-ahead log.</param>
internal sealed record UsageSnapshot(IReadOnlyDictionary<Guid, OrgUsage> Orgs, long FileBytes, long DatabaseBytes, long DatabaseFileBytes)
{
    public long TotalBytes => FileBytes + DatabaseBytes;
}

/// <summary>A cap that is reached or nearly so, for the warning administrators see.</summary>
/// <param name="OrganizationId">Null for the whole server's cap.</param>
public sealed record StorageWarningResponse(Guid? OrganizationId, string? OrganizationName, long UsedBytes, long LimitBytes, int Percent);

/// <summary>
/// How much is stored and the caps on it. Usage is counted at most once a minute and kept up to date between counts as files are
/// added, so checking a cap on every upload is cheap. Deleting anything calls <see cref="Invalidate"/>.
/// </summary>
internal sealed class StorageMeter(IOptions<StorageOptions> options, IServiceScopeFactory scopes, TimeProvider clock) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan CountEvery = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private StorageLimits? _limits;
    private UsageSnapshot? _usage;
    private DateTimeOffset _countedAt;

    private sealed record SavedLimits(long? TotalBytes, long? DefaultOrgBytes, int? WarnPercent);

    public async Task<StorageLimits> LimitsAsync(CancellationToken ct)
    {
        if (_limits is { } limits)
        {
            return limits;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var row = await db.InstanceSettings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == InstanceSetting.StorageLimits, ct);
        var config = options.Value;
        if (row is null || JsonSerializer.Deserialize<SavedLimits>(row.Value, Json) is not { } saved)
        {
            return _limits = new StorageLimits(Positive(config.TotalLimitBytes), Positive(config.DefaultOrgLimitBytes), ClampPercent(config.WarnPercent), false);
        }

        return _limits = new StorageLimits(Positive(saved.TotalBytes), Positive(saved.DefaultOrgBytes), ClampPercent(saved.WarnPercent ?? config.WarnPercent), true);
    }

    public async Task SaveLimitsAsync(long? totalBytes, long? defaultOrgBytes, int warnPercent, PinmeldDbContext db, Guid? userId, CancellationToken ct)
    {
        var setting = await db.InstanceSettings.SingleOrDefaultAsync(s => s.Key == InstanceSetting.StorageLimits, ct);
        if (setting is null)
        {
            setting = new InstanceSetting { Key = InstanceSetting.StorageLimits, Value = "" };
            db.InstanceSettings.Add(setting);
        }

        setting.Value = JsonSerializer.Serialize(new SavedLimits(Positive(totalBytes), Positive(defaultOrgBytes), ClampPercent(warnPercent)), Json);
        setting.UpdatedAt = clock.GetUtcNow().UtcDateTime;
        setting.UpdatedByUserId = userId;
        await db.SaveChangesAsync(ct);
        _limits = null;
    }

    /// <summary>The cap that applies to an organisation: its own, or the default for organisations.</summary>
    public static long? OrgLimit(OrgUsage? org, StorageLimits limits) => org?.LimitBytes ?? limits.DefaultOrgBytes;

    public async Task<UsageSnapshot> UsageAsync(CancellationToken ct)
    {
        if (_usage is { } usage && clock.GetUtcNow() - _countedAt < CountEvery)
        {
            return usage;
        }

        await _lock.WaitAsync(ct);
        try
        {
            if (_usage is { } counted && clock.GetUtcNow() - _countedAt < CountEvery)
            {
                return counted;
            }

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            _usage = await CountAsync(db, ct);
            _countedAt = clock.GetUtcNow();
            return _usage;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Counts again on the next look: after deleting, or after a cap changed.</summary>
    public void Invalidate()
    {
        _usage = null;
        _limits = null;
    }

    /// <summary>Adds a file just stored to the current count, so the next upload's check sees it without counting everything again.</summary>
    public void Added(Guid organizationId, long bytes)
    {
        if (_usage is not { } usage)
        {
            return;
        }

        var orgs = new Dictionary<Guid, OrgUsage>(usage.Orgs);
        if (!orgs.TryGetValue(organizationId, out var org))
        {
            _usage = null; // an organisation made since the last count: count again
            return;
        }

        orgs[organizationId] = org with { FileBytes = org.FileBytes + bytes };

        _usage = usage with { Orgs = orgs, FileBytes = usage.FileBytes + bytes };
    }

    /// <summary>The answer to an upload past a cap.</summary>
    public static IResult Full(string detail) =>
        TypedResults.Problem(statusCode: StatusCodes.Status507InsufficientStorage, title: "Storage is full", detail: detail);

    /// <summary>Why <paramref name="incomingBytes"/> more can't be stored for an organisation, or null if they can.</summary>
    public async Task<string?> RefusalAsync(Guid organizationId, long incomingBytes, CancellationToken ct)
    {
        var limits = await LimitsAsync(ct);
        var usage = await UsageAsync(ct);
        usage.Orgs.TryGetValue(organizationId, out var org);
        if (OrgLimit(org, limits) is { } orgLimit && (org?.TotalBytes ?? 0) + incomingBytes > orgLimit)
        {
            return $"Your organisation has used {Bytes(org?.TotalBytes ?? 0)} of its {Bytes(orgLimit)} of storage. Ask an admin to free some space on its Storage page.";
        }

        if (limits.TotalBytes is { } total && usage.TotalBytes + incomingBytes > total)
        {
            return $"This server has used {Bytes(usage.TotalBytes)} of its {Bytes(total)} of storage. Ask your server admin to free some space.";
        }

        return null;
    }

    /// <summary>The caps at or past the warning level, among those the caller looks after.</summary>
    public async Task<List<StorageWarningResponse>> WarningsAsync(bool instanceAdmin, IReadOnlyCollection<Guid> adminOf, CancellationToken ct)
    {
        var limits = await LimitsAsync(ct);
        var warnings = new List<StorageWarningResponse>();
        if (!instanceAdmin && adminOf.Count == 0)
        {
            return warnings;
        }

        var usage = await UsageAsync(ct);
        if (instanceAdmin && limits.TotalBytes is { } total && Percent(usage.TotalBytes, total) >= limits.WarnPercent)
        {
            warnings.Add(new StorageWarningResponse(null, null, usage.TotalBytes, total, Percent(usage.TotalBytes, total)));
        }

        foreach (var (id, org) in usage.Orgs.OrderBy(o => o.Value.Name, StringComparer.OrdinalIgnoreCase))
        {
            if ((instanceAdmin || adminOf.Contains(id)) && OrgLimit(org, limits) is { } limit && Percent(org.TotalBytes, limit) >= limits.WarnPercent)
            {
                warnings.Add(new StorageWarningResponse(id, org.Name, org.TotalBytes, limit, Percent(org.TotalBytes, limit)));
            }
        }

        return warnings;
    }

    public void Dispose() => _lock.Dispose();

    public static int Percent(long used, long limit) => limit <= 0 ? 0 : (int)Math.Min(999, used * 100 / limit);

    /// <summary>A size for people: 812 KB, 3.4 MB, 12 GB.</summary>
    public static string Bytes(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} bytes" : value.ToString(value < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + " " + units[unit];
    }

    private static long? Positive(long? bytes) => bytes is > 0 ? bytes : null;

    private static int ClampPercent(int percent) => Math.Clamp(percent, 1, 100);

    private static async Task<UsageSnapshot> CountAsync(PinmeldDbContext db, CancellationToken ct)
    {
        var orgs = await db.Organizations.AsNoTracking().Select(o => new { o.Id, o.Name, o.StorageLimitBytes }).ToListAsync(ct);
        var files = await db.StoredObjects.AsNoTracking().GroupBy(o => o.OrganizationId)
            .Select(g => new { Org = g.Key, Bytes = g.Sum(o => o.Size) }).ToListAsync(ct);
        var database = await DatabaseBytesByOrgAsync(db, ct);
        var fileBytes = files.ToDictionary(f => f.Org ?? Guid.Empty, f => f.Bytes);
        var used = await db.Database.SqlQueryRaw<long>(
            "SELECT (p.page_count - f.freelist_count) * s.page_size AS Value FROM pragma_page_count() p, pragma_freelist_count() f, pragma_page_size() s").SingleAsync(ct);

        return new UsageSnapshot(
            orgs.ToDictionary(o => o.Id, o => new OrgUsage(o.Name, fileBytes.GetValueOrDefault(o.Id), database.GetValueOrDefault(o.Id), o.StorageLimitBytes)),
            files.Sum(f => f.Bytes), used, DatabaseFileBytes(db));
    }

    /// <summary>What each organisation's rows take in the database: docs, their pending updates and history, and comment screenshots.</summary>
    internal static async Task<Dictionary<Guid, long>> DatabaseBytesByOrgAsync(PinmeldDbContext db, CancellationToken ct)
    {
        var totals = new Dictionary<Guid, long>();
        void Add(Guid org, long bytes) => totals[org] = totals.GetValueOrDefault(org) + bytes;

        foreach (var row in await db.Docs.AsNoTracking().GroupBy(d => d.OrganizationId)
                     .Select(g => new { g.Key, Bytes = g.Sum(d => (long)(d.State == null ? 0 : d.State.Length) + d.Content.Length) }).ToListAsync(ct))
        {
            Add(row.Key, row.Bytes);
        }

        foreach (var row in await db.DocUpdates.AsNoTracking().Join(db.Docs, u => u.DocId, d => d.Id, (u, d) => new { d.OrganizationId, u.Bytes })
                     .GroupBy(x => x.OrganizationId).Select(g => new { g.Key, Bytes = g.Sum(x => (long)x.Bytes.Length) }).ToListAsync(ct))
        {
            Add(row.Key, row.Bytes);
        }

        foreach (var row in await db.DocRevisions.AsNoTracking().GroupBy(r => r.OrganizationId)
                     .Select(g => new { g.Key, Bytes = g.Sum(r => (long)(r.State == null ? 0 : r.State.Length) + r.Content.Length) }).ToListAsync(ct))
        {
            Add(row.Key, row.Bytes);
        }

        foreach (var row in await db.AnnotationScreenshots.AsNoTracking().Join(db.Annotations, s => s.AnnotationId, a => a.Id, (s, a) => new { a.OrganizationId, s.Bytes })
                     .GroupBy(x => x.OrganizationId).Select(g => new { g.Key, Bytes = g.Sum(x => (long)x.Bytes.Length) }).ToListAsync(ct))
        {
            Add(row.Key, row.Bytes);
        }

        return totals;
    }

    private static long DatabaseFileBytes(PinmeldDbContext db)
    {
        var path = db.Database.GetDbConnection().DataSource;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return 0;
        }

        var wal = path + "-wal";
        return new FileInfo(path).Length + (File.Exists(wal) ? new FileInfo(wal).Length : 0);
    }
}

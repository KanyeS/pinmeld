using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Pinmeld.Api.Features.DataSources.Schema;
using Pinmeld.Domain.DataSources;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Network;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.DataSources;

/// <summary>
/// <c>Pinmeld:DataSources</c>. Data sources are reached from the server, and only on the public internet unless an instance
/// administrator lists private networks here (Prometheus and databases often are on one), e.g.
/// <c>Pinmeld__DataSources__AllowedPrivateNetworks=10.0.0.0/8,192.168.1.20</c>: addresses and ranges, not names.
/// </summary>
public sealed class DataSourceOptions
{
    public const string SectionName = "Pinmeld:DataSources";

    /// <summary>Private addresses and ranges data sources may be on, separated by commas.</summary>
    public string AllowedPrivateNetworks { get; set; } = "";

    /// <summary>The most queries an organisation's charts can send to its sources a minute (answers already kept don't count).</summary>
    public int QueriesPerMinute { get; set; } = 120;

    /// <summary>
    /// The Prometheus that watches this server (the <c>monitoring</c> compose profile's: <c>http://prometheus:9090</c>), if
    /// there is one. Instance administrators can then connect it as a data source, though it's on a private network.
    /// </summary>
    public string SelfPrometheusUrl { get; set; } = "";

    /// <summary>Whether <paramref name="url"/> is <see cref="SelfPrometheusUrl"/>, give or take a trailing slash and case.</summary>
    public bool IsSelfPrometheus(string? url) =>
        !string.IsNullOrWhiteSpace(SelfPrometheusUrl) && !string.IsNullOrWhiteSpace(url)
        && string.Equals(url.Trim().TrimEnd('/'), SelfPrometheusUrl.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Encrypts data sources' secrets at rest, with the server's Data Protection keys.</summary>
internal sealed class DataSourceSecrets(IDataProtectionProvider provider)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IDataProtector _protector = provider.CreateProtector("Pinmeld.DataSources.v1");

    public string? Protect(IReadOnlyDictionary<string, string> secrets) =>
        secrets.Count == 0 ? null : _protector.Protect(JsonSerializer.Serialize(secrets, Json));

    /// <summary>The secrets, or none if they can't be read (the server's keys changed): the source then needs them again.</summary>
    public Dictionary<string, string> Unprotect(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(_protector.Unprotect(value), Json) ?? [];
        }
        catch (CryptographicException)
        {
            return [];
        }
    }
}

/// <summary>A query's answer, and the range it covers.</summary>
public sealed record QueryOutcome(QueryResult Result, TimeRange Range, DateTime FetchedAt);

/// <summary>
/// Runs every query against a data source: one at a time per identical question (people opening the same board together
/// ask once), answers kept for the adapter's <see cref="IDataSourceAdapter.CacheFor"/>, each organisation limited to
/// <see cref="DataSourceOptions.QueriesPerMinute"/>, and at most 20 seconds and <see cref="MaxRows"/> rows. Records whether
/// each source last worked, for its Admins.
/// </summary>
internal sealed partial class MetricQueryService : IDisposable
{
    public const string HttpClientName = "data-sources";

    /// <summary>For this server's own Prometheus only: it's on a private network the other sources can't reach.</summary>
    public const string SelfClientName = "data-sources-self";
    public const int MaxRows = 10_000;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RecordSuccessEvery = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, IDataSourceAdapter> _adapters;
    private readonly IHttpClientFactory _clients;
    private readonly IMemoryCache _cache;
    private readonly DataSourceSecrets _secrets;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _clock;
    private readonly ILogger<MetricQueryService> _logger;
    private readonly PinmeldMetrics _metrics;
    private readonly DataSourceOptions _options;
    private readonly PartitionedRateLimiter<Guid> _limiter;
    private readonly ConcurrentDictionary<string, Lazy<Task<QueryOutcome>>> _running = new();

    public MetricQueryService(
        IEnumerable<IDataSourceAdapter> adapters, IHttpClientFactory clients, IMemoryCache cache, DataSourceSecrets secrets,
        IServiceScopeFactory scopes, TimeProvider clock, IOptions<DataSourceOptions> options, ILogger<MetricQueryService> logger, PinmeldMetrics metrics)
    {
        _metrics = metrics;
        _options = options.Value;
        _adapters = adapters.ToDictionary(a => a.Kind, StringComparer.Ordinal);
        _clients = clients;
        _cache = cache;
        _secrets = secrets;
        _scopes = scopes;
        _clock = clock;
        _logger = logger;
        var perMinute = Math.Max(1, options.Value.QueriesPerMinute);
        _limiter = PartitionedRateLimiter.Create<Guid, Guid>(org => RateLimitPartition.GetTokenBucketLimiter(org, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = perMinute,
            TokensPerPeriod = perMinute,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));
    }

    public IReadOnlyCollection<IDataSourceAdapter> Adapters => _adapters.Values;

    public IDataSourceAdapter? Adapter(string kind) => _adapters.GetValueOrDefault(kind);

    public DateTime Now => _clock.GetUtcNow().UtcDateTime;

    /// <summary>What the source needs to be reached: its settings, its secrets and a client that keeps to the allowed networks.</summary>
    public SourceContext Context(DataSource source)
    {
        var settings = JsonSerializer.Deserialize<Dictionary<string, string>>(source.SettingsJson, Json) ?? [];
        var self = source.Kind == DataSourceKinds.Prometheus && _options.IsSelfPrometheus(settings.GetValueOrDefault("url"));
        return new(source.Id, settings, _secrets.Unprotect(source.ProtectedSecrets), _clients.CreateClient(self ? SelfClientName : HttpClientName))
        {
            StoredSchema = ct => StoredSchemaAsync(source.Id, ct),
        };
    }

    /// <summary>Lets the next query read the source's schema map again (it was read, or someone decided something on it).</summary>
    public void ForgetSchema(Guid sourceId) => _cache.Remove("ds-schema:" + sourceId);

    private async Task<SchemaModel?> StoredSchemaAsync(Guid sourceId, CancellationToken ct)
    {
        var key = "ds-schema:" + sourceId;
        if (_cache.TryGetValue(key, out SchemaModel? kept))
        {
            return kept;
        }

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var row = await db.DataSourceSchemas.AsNoTracking().SingleOrDefaultAsync(s => s.DataSourceId == sourceId, ct);
        var model = row is null ? null : SchemaMaps.ForBuilder(row);
        _cache.Set(key, model, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(1), Size = 1 });
        return model;
    }

    public async Task<QueryOutcome> QueryAsync(DataSource source, JsonElement query, TimeRange range, CancellationToken ct)
    {
        var adapter = Adapter(source.Kind) ?? throw new DataSourceException("This server doesn't know that kind of data source any more.");
        if (adapter.ValidateQuery(query) is { } problem)
        {
            throw new DataSourceException(problem);
        }

        var key = $"ds:{source.Id}:{Version(source)}:{Hash(query)}:{range.From.Ticks}:{range.To.Ticks}:{range.Step.Ticks}";
        if (_cache.TryGetValue(key, out QueryOutcome? cached) && cached is not null)
        {
            _metrics.Query(source.Kind, "cached");
            return cached;
        }

        var run = _running.GetOrAdd(key, k => new Lazy<Task<QueryOutcome>>(() => RunOnceAsync(source, adapter, query.Clone(), range, k)));
        return await run.Value.WaitAsync(ct);
    }

    /// <summary>Checks a source can be reached with its settings and secrets, and records the outcome.</summary>
    public async Task<string?> TestAsync(DataSource source, CancellationToken ct)
    {
        var adapter = Adapter(source.Kind);
        if (adapter is null)
        {
            return "This server doesn't know that kind of data source any more.";
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(Timeout);
            await adapter.TestAsync(Context(source), timeout.Token);
            await RecordAsync(source.Id, null, force: true);
            return null;
        }
        catch (DataSourceException ex)
        {
            await RecordAsync(source.Id, ex.Message, force: true);
            return ex.Message;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await RecordAsync(source.Id, "It took too long to answer.", force: true);
            return "It took too long to answer.";
        }
    }

    public async Task<SourceCatalog> DescribeAsync(DataSource source, string? search, CancellationToken ct)
    {
        var adapter = Adapter(source.Kind) ?? throw new DataSourceException("This server doesn't know that kind of data source any more.");
        var key = $"ds-catalog:{source.Id}:{Version(source)}:{search?.Trim().ToLowerInvariant()}";
        if (_cache.TryGetValue(key, out SourceCatalog? cached) && cached is not null)
        {
            return cached;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            var catalog = await adapter.DescribeAsync(Context(source), search, timeout.Token);
            _cache.Set(key, catalog, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5), Size = 1 });
            return catalog;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new DataSourceException("It took too long to answer.");
        }
    }

    /// <summary>Whether only organisation Admins may save or run this query (see <see cref="IDataSourceAdapter.NeedsAdminAsync"/>).</summary>
    public async Task<bool> NeedsAdminAsync(DataSource source, JsonElement query, CancellationToken ct)
    {
        var adapter = Adapter(source.Kind) ?? throw new DataSourceException("This server doesn't know that kind of data source any more.");
        if (adapter.RawQueryNeedsAdmin)
        {
            return true;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Timeout);
        try
        {
            return await adapter.NeedsAdminAsync(Context(source), query, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new DataSourceException("It took too long to answer.");
        }
    }

    public void Dispose() => _limiter.Dispose();

    /// <summary>Counts a failed query, for the server's metrics. Always false, so the failure goes on to its handler.</summary>
    private bool Failed(DataSource source, long started)
    {
        _metrics.Query(source.Kind, "error", _clock.GetElapsedTime(started));
        return false;
    }

    /// <summary>Runs the query, then lets the next identical question run it again (or find the answer kept).</summary>
    private async Task<QueryOutcome> RunOnceAsync(DataSource source, IDataSourceAdapter adapter, JsonElement query, TimeRange range, string key)
    {
        try
        {
            return await RunAsync(source, adapter, query, range, key);
        }
        finally
        {
            _running.TryRemove(key, out _);
        }
    }

    private async Task<QueryOutcome> RunAsync(DataSource source, IDataSourceAdapter adapter, JsonElement query, TimeRange range, string key)
    {
        using var lease = _limiter.AttemptAcquire(source.OrganizationId);
        if (!lease.IsAcquired)
        {
            throw new DataSourceException("Your organisation's charts have asked their data sources a lot this minute. Try again shortly.");
        }

        // Not the caller's token: others may be waiting for the same answer.
        using var timeout = new CancellationTokenSource(Timeout);
        QueryResult result;
        var started = _clock.GetTimestamp();
        try
        {
            result = await adapter.QueryAsync(Context(source), query, range, timeout.Token);
            _metrics.Query(source.Kind, "ok", _clock.GetElapsedTime(started));
        }
        catch (Exception) when (Failed(source, started))
        {
            throw; // never: Failed only counts the failure
        }
        catch (DataSourceException ex)
        {
            await RecordAsync(source.Id, ex.Message, force: false);
            throw;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            await RecordAsync(source.Id, "It took too long to answer.", force: false);
            throw new DataSourceException("The data source took too long to answer. Try a shorter time range.");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            LogUnexpectedAnswer(_logger, ex, source.Id, source.Kind);
            await RecordAsync(source.Id, "It answered in a way Pinmeld didn't expect.", force: false);
            throw new DataSourceException("The data source answered in a way Pinmeld didn't expect.");
        }

        if (result.Rows.Count > MaxRows)
        {
            result = result with { Rows = [.. result.Rows.Take(MaxRows)], Truncated = true };
        }

        var outcome = new QueryOutcome(result, range, Now);
        _cache.Set(key, outcome, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = adapter.CacheFor, Size = 1 });
        await RecordAsync(source.Id, null, force: false);
        return outcome;
    }

    /// <summary>Notes whether the source last worked. Successes are written at most every few minutes; errors always.</summary>
    private async Task RecordAsync(Guid sourceId, string? error, bool force)
    {
        var now = Now;
        if (error is null && !force && _cache.TryGetValue($"ds-ok:{sourceId}", out _))
        {
            return;
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            if (error is null)
            {
                await db.DataSources.Where(s => s.Id == sourceId).ExecuteUpdateAsync(s => s.SetProperty(d => d.LastSuccessAt, now), CancellationToken.None);
                _cache.Set($"ds-ok:{sourceId}", true, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = RecordSuccessEvery, Size = 1 });
            }
            else
            {
                var message = error.Length > 500 ? error[..500] : error;
                await db.DataSources.Where(s => s.Id == sourceId)
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.LastErrorAt, now).SetProperty(d => d.LastError, message), CancellationToken.None);
                _cache.Remove($"ds-ok:{sourceId}");
            }
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
        {
            LogRecordFailed(_logger, ex, sourceId);
        }
    }

    /// <summary>Changes when the source's settings or secrets do, so answers from before an edit aren't served after it.</summary>
    private static string Version(DataSource source) => Hash(source.SettingsJson + "\n" + source.ProtectedSecrets);

    private static string Hash(JsonElement query) => Hash(query.GetRawText());

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 12);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Data source {SourceId} ({Kind}) answered in a way Pinmeld didn't expect")]
    private static partial void LogUnexpectedAnswer(ILogger logger, Exception ex, Guid sourceId, string kind);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Couldn't record data source {SourceId}'s state")]
    private static partial void LogRecordFailed(ILogger logger, Exception ex, Guid sourceId);

    /// <summary>The client data sources are reached with: no proxy, no redirects, public addresses plus the allowed private networks.</summary>
    public static void AddHttpClient(IServiceCollection services)
    {
        // This server's own Prometheus: only its configured address is ever asked (sources pointing elsewhere get the
        // guarded client), so it may be on the private network the compose files put it on.
        services.AddHttpClient(SelfClientName, c =>
            {
                c.Timeout = TimeSpan.FromSeconds(25);
                c.DefaultRequestHeaders.UserAgent.ParseAdd("Pinmeld-DataSources/1.0");
                c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.All,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(5),
            });
        services.AddHttpClient(HttpClientName, c =>
            {
                c.Timeout = TimeSpan.FromSeconds(25);
                c.DefaultRequestHeaders.UserAgent.ParseAdd("Pinmeld-DataSources/1.0");
                c.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            })
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var allowed = IpAllowList.Parse(sp.GetRequiredService<IOptions<DataSourceOptions>>().Value.AllowedPrivateNetworks);
                return new SocketsHttpHandler
                {
                    UseProxy = false,
                    AllowAutoRedirect = false,
                    AutomaticDecompression = DecompressionMethods.All,
                    UseCookies = false,
                    ConnectTimeout = TimeSpan.FromSeconds(5),
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                    ConnectCallback = Hosting.OutboundGuard.ConnectAllowing(
                        a => !allowed.IsEmpty && allowed.Allows(a),
                        "That address is on a private network. An instance administrator can allow it with Pinmeld__DataSources__AllowedPrivateNetworks."),
                };
            });
    }
}

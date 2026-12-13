using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.DataSources;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.DataSources.Schema;

/// <summary>Admins' choices on a schema map.</summary>
public sealed record SchemaDecisions(List<string> Confirmed, List<string> Dismissed, List<string> Hidden)
{
    public static SchemaDecisions Empty => new([], [], []);
}

/// <summary>A description people wrote of a table, and of its columns by name.</summary>
public sealed record SchemaNote(string? Text, Dictionary<string, string> Columns);

public sealed record SchemaChange(DateTime At, string Text);

/// <summary>
/// Schema maps: reads a source's structure (<see cref="ISchemaSource"/>), adds the relations Pinmeld suggests, records what
/// changed since the last read, and applies what people decided (confirmed and dismissed relations, hidden tables).
/// </summary>
internal sealed class SchemaMaps(PinmeldDbContext db, MetricQueryService queries)
{
    public const int MostChanges = 200;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Whether sources of this kind have a schema map.</summary>
    public bool HasMap(string kind) => queries.Adapter(kind) is ISchemaSource;

    /// <summary>The source's map row, made if it has none.</summary>
    public async Task<DataSourceSchema> RowAsync(Guid sourceId, CancellationToken ct)
    {
        // One made in this request and not saved yet is only in the context's own copy.
        if (db.DataSourceSchemas.Local.FirstOrDefault(s => s.DataSourceId == sourceId) is { } made)
        {
            return made;
        }

        if (await db.DataSourceSchemas.SingleOrDefaultAsync(s => s.DataSourceId == sourceId, ct) is { } row)
        {
            return row;
        }

        row = new DataSourceSchema { DataSourceId = sourceId, DecisionsJson = Write(SchemaDecisions.Empty) };
        db.DataSourceSchemas.Add(row);
        return row;
    }

    /// <summary>Reads the schema again. Its failure is recorded on the map (the last good read stays) and returned.</summary>
    public async Task<string?> RefreshAsync(DataSource source, CancellationToken ct)
    {
        var row = await RowAsync(source.Id, ct);
        var now = queries.Now;
        if (queries.Adapter(source.Kind) is not ISchemaSource reader)
        {
            return "This kind of data source has no schema map.";
        }

        SchemaModel read;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(Timeout);
            try
            {
                read = await reader.ReadSchemaAsync(queries.Context(source), timeout.Token);
            }
            catch (Exception ex) when (ex is DataSourceException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                row.LastErrorAt = now;
                row.LastError = (ex is DataSourceException ? ex.Message : "It took too long to answer.") is var m && m.Length > 500 ? m[..500] : m;
                await db.SaveChangesAsync(ct);
                return row.LastError;
            }
        }

        var model = read with { Relations = [.. read.Relations, .. RelationInference.Infer(read)] };
        var json = JsonSerializer.Serialize(model, Json);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        if (row.Hash.Length > 0 && row.Hash != hash && Model(row) is { } before)
        {
            var changes = SchemaDiff.Compare(before, model);
            if (changes.Count > 0)
            {
                row.ChangesJson = JsonSerializer.Serialize(
                    changes.Select(c => new SchemaChange(now, c)).Concat(Changes(row)).Take(MostChanges).ToList(), Json);
            }
        }

        row.SchemaJson = json;
        row.Hash = hash;
        row.ReadAt = now;
        row.LastError = null;
        row.LastErrorAt = null;
        await db.SaveChangesAsync(ct);
        queries.ForgetSchema(source.Id);
        return null;
    }

    /* ------------------------------------------------------------------ reading what's stored */

    public static SchemaModel? Model(DataSourceSchema row) =>
        row.SchemaJson.Length == 0 ? null : JsonSerializer.Deserialize<SchemaModel>(row.SchemaJson, Json);

    public static SchemaDecisions Decisions(DataSourceSchema row)
    {
        var d = Read<SchemaDecisions>(row.DecisionsJson);
        return new(d?.Confirmed ?? [], d?.Dismissed ?? [], d?.Hidden ?? []);
    }

    public static Dictionary<string, SchemaNote> Notes(DataSourceSchema row) =>
        Read<Dictionary<string, SchemaNote>>(row.NotesJson) ?? [];

    public static List<SchemaChange> Changes(DataSourceSchema row) => Read<List<SchemaChange>>(row.ChangesJson) ?? [];

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Json);

    /// <summary>
    /// The map as people see it: dismissed suggestions gone, confirmed ones marked so, and hidden tables (and their
    /// relations) left out unless <paramref name="withHidden"/>.
    /// </summary>
    public static SchemaModel Applied(SchemaModel model, SchemaDecisions decisions, bool withHidden)
    {
        var hidden = decisions.Hidden.ToHashSet(StringComparer.Ordinal);
        var confirmed = decisions.Confirmed.ToHashSet(StringComparer.Ordinal);
        var dismissed = decisions.Dismissed.ToHashSet(StringComparer.Ordinal);
        var tables = model.Tables.Where(t => withHidden || !hidden.Contains(t.Key)).ToList();
        var present = tables.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var relations = model.Relations
            .Where(r => r.Kind != SchemaRelation.Inferred || !dismissed.Contains(r.Id))
            .Select(r => r.Kind == SchemaRelation.Inferred && confirmed.Contains(r.Id) ? r with { Kind = SchemaRelation.Confirmed } : r)
            .Where(r => present.Contains(r.FromKey) && present.Contains(r.ToKey))
            .ToList();
        return new SchemaModel(tables, relations) { Truncated = model.Truncated };
    }

    /// <summary>What the chart builder uses: the stored map, decisions applied, without hidden tables. Null until it's been read.</summary>
    public static SchemaModel? ForBuilder(DataSourceSchema row) =>
        row.ReadAt is null || Model(row) is not { } model ? null : Applied(model, Decisions(row), withHidden: false);

    private static T? Read<T>(string json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? default : JsonSerializer.Deserialize<T>(json, Json);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}

/// <summary>Reads each schema map again once a day, and reads new sources' maps (or those whose settings changed) soon after.</summary>
internal sealed partial class SchemaRefresher(IServiceScopeFactory scopes, FeatureSwitches features, TimeProvider clock, ILogger<SchemaRefresher> logger)
    : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ReadEvery = TimeSpan.FromDays(1);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);
    private const int PerRound = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Every, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LogFailed(logger, ex);
            }
        }
    }

    /// <summary>Reads the maps that are due. Returns how many were read.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        if (!await features.IsEnabledAsync(Feature.DataSources, ct))
        {
            return 0;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var maps = scope.ServiceProvider.GetRequiredService<SchemaMaps>();
        var now = clock.GetUtcNow().UtcDateTime;
        var readBefore = now - ReadEvery;
        var failedBefore = now - RetryAfter;
        var sources = await db.DataSources.AsNoTracking()
            .Where(s => !db.DataSourceSchemas.Any(m => m.DataSourceId == s.Id && ((m.ReadAt != null && m.ReadAt > readBefore) || (m.LastErrorAt != null && m.LastErrorAt > failedBefore))))
            .ToListAsync(ct);
        var read = 0;
        foreach (var source in sources.Where(s => maps.HasMap(s.Kind)).Take(PerRound))
        {
            await maps.RefreshAsync(source, ct);
            read++;
        }

        return read;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading data sources' schema maps failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}

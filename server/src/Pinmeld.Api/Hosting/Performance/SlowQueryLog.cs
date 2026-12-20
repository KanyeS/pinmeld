using System.Collections.Concurrent;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Pinmeld.Api.Hosting.Performance;

/// <summary>
/// Logs queries that take longer than <c>Pinmeld:Logging:SlowQueryMs</c> (100 by default; 0 turns it off): tests can't tell
/// which are slow with a real server's data. The SQL is logged without its parameters' values, which are people's data.
/// <para>
/// A query's time includes reading its rows, as SQLite finds most of them only as they're asked for. Each query is logged at
/// most once a minute: when the server is too busy everything is slow, and a line for each would add to the load.
/// </para>
/// </summary>
internal sealed partial class SlowQueryLog(IConfiguration configuration, TimeProvider clock, ILogger<SlowQueryLog> logger) : DbCommandInterceptor
{
    public const int DefaultMs = 100;
    private const int MaxSqlLength = 4000;
    private const int MaxRemembered = 500;
    private static readonly TimeSpan Again = TimeSpan.FromMinutes(1);

    private readonly double _slowMs = configuration.GetValue("Pinmeld:Logging:SlowQueryMs", DefaultMs) is > 0 and var ms ? ms : double.PositiveInfinity;

    /// <summary>How long each open reader's query took to give its first row.</summary>
    private readonly ConditionalWeakTable<DbDataReader, StrongBox<double>> _started = [];
    private readonly ConcurrentDictionary<string, DateTimeOffset> _logged = new(StringComparer.Ordinal);

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        _started.AddOrUpdate(result, new StrongBox<double>(eventData.Duration.TotalMilliseconds));
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(ReaderExecuted(command, eventData, result));

    public override InterceptionResult DataReaderDisposing(DbCommand command, DataReaderDisposingEventData eventData, InterceptionResult result)
    {
        var first = _started.TryGetValue(eventData.DataReader, out var started) ? started.Value : 0;
        Check(command, first + eventData.Duration.TotalMilliseconds, eventData.ReadCount);
        return result;
    }

    public override int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        Check(command, eventData.Duration.TotalMilliseconds, result);
        return result;
    }

    public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(NonQueryExecuted(command, eventData, result));

    public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
    {
        Check(command, eventData.Duration.TotalMilliseconds, 1);
        return result;
    }

    public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(ScalarExecuted(command, eventData, result));

    /// <param name="rows">About: for a query that gives rows, reading past the last one counts too.</param>
    private void Check(DbCommand command, double ms, int rows)
    {
        if (ms < _slowMs)
        {
            return;
        }

        // EF writes a list's values one by one: the same query with a longer list is still the same query.
        var sql = ValueList().Replace(command.CommandText, "(@list)");
        var now = clock.GetUtcNow();
        if (_logged.TryGetValue(sql, out var last) && now - last < Again)
        {
            return;
        }

        if (_logged.Count >= MaxRemembered)
        {
            _logged.Clear();
        }

        _logged[sql] = now;
        LogSlow(logger, Math.Round(ms), rows, sql.Length > MaxSqlLength ? sql[..MaxSqlLength] + "…" : sql);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Slow query: {ElapsedMs} ms, about {Rows} rows. {Sql}")]
    private static partial void LogSlow(ILogger logger, double elapsedMs, int rows, string sql);

    [GeneratedRegex(@"\(@\w+(?:, @\w+)+\)")]
    private static partial Regex ValueList();
}

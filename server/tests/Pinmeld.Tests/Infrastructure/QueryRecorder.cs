using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Pinmeld.Tests.Infrastructure;

/// <summary>A table read from start to end, and the method whose query did it.</summary>
/// <param name="Method">The method that ran the query, such as <c>DocGraph.GraphAsync</c>.</param>
public sealed record TableScan(string Method, string Table, string Sql);

/// <summary>
/// Sees every query the server under test runs. It asks SQLite how it would run each one, to find those that read a whole
/// table (<see cref="Scans"/>), and lists the ones a piece of work ran (<see cref="CollectAsync"/>).
/// <para>SQLite picks a plan from the query and the indexes, not from how many rows there are, so a small test database shows
/// the same plans as a big one.</para>
/// </summary>
public sealed partial class QueryRecorder : DbCommandInterceptor, IStartupFilter
{
    /// <summary>A request with this header has its queries listed under the header's value.</summary>
    private const string Header = "X-Test-Queries";

    private static readonly AsyncLocal<ConcurrentQueue<string>?> Current = new();

    private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> _requests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _scannedTables = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<(string Method, string Table), TableScan> AllScans = new();

    /// <summary>What every server the tests have started so far has scanned.</summary>
    public static IReadOnlyCollection<TableScan> Scans => [.. AllScans.Values];

    /// <summary>The queries <paramref name="work"/> ran in this process, in order.</summary>
    public static async Task<IReadOnlyList<string>> CollectAsync(Func<Task> work)
    {
        var queries = new ConcurrentQueue<string>();
        Current.Value = queries;
        try
        {
            await work();
        }
        finally
        {
            Current.Value = null;
        }

        return [.. queries];
    }

    /// <summary>Sends a request, and lists the queries the server ran to answer it.</summary>
    public async Task<(HttpResponseMessage Response, IReadOnlyList<string> Queries)> SendAsync(HttpClient client, HttpRequestMessage request)
    {
        var id = Guid.NewGuid().ToString("N");
        var queries = _requests[id] = new ConcurrentQueue<string>();
        request.Headers.Add(Header, id);
        try
        {
            var response = await client.SendAsync(request);
            return (response, [.. queries]);
        }
        finally
        {
            _requests.TryRemove(id, out _);
        }
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            if (_requests.TryGetValue(context.Request.Headers[Header].ToString(), out var queries))
            {
                Current.Value = queries;
            }

            return nextMiddleware(context);
        });
        next(app);
    };

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Record(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Record(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Record(command);
        return ValueTask.FromResult(result);
    }

    private void Record(DbCommand command)
    {
        var sql = command.CommandText;
        Current.Value?.Enqueue(sql);
        if (!Explainable().IsMatch(sql))
        {
            return;
        }

        var tables = _scannedTables.GetOrAdd(sql, _ => ScannedTables(sql, Plan(command)));
        if (tables.Count > 0 && CallingMethod() is { } method && !method.StartsWith("MigrationHostedService.", StringComparison.Ordinal)) // once per database
        {
            foreach (var table in tables)
            {
                AllScans.TryAdd((method, table), new TableScan(method, table, sql));
            }
        }
    }

    private static List<string> Plan(DbCommand command)
    {
        using var explain = command.Connection!.CreateCommand();
        explain.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        explain.Transaction = command.Transaction;
        foreach (DbParameter parameter in command.Parameters)
        {
            var copy = explain.CreateParameter();
            copy.ParameterName = parameter.ParameterName;
            copy.Value = parameter.Value;
            explain.Parameters.Add(copy);
        }

        var steps = new List<string>();
        using var reader = explain.ExecuteReader();
        while (reader.Read())
        {
            steps.Add(reader.GetString(3));
        }

        return steps;
    }

    /// <summary>
    /// The tables a plan reads from start to end, whether through an index or not. An "automatic index" is one too: SQLite
    /// reads the table to build an index it throws away after the query.
    /// </summary>
    internal static IReadOnlyList<string> ScannedTables(string sql, IEnumerable<string> plan)
    {
        // What EF writes for a list with nothing in it. SQLite sees that no row can match, and reads none.
        if (NeverTrue().IsMatch(sql))
        {
            return [];
        }

        var tables = TableName().Matches(sql).Select(m => m.Groups["table"].Value).ToHashSet(StringComparer.Ordinal);
        var names = TableName().Matches(sql).Where(m => m.Groups["alias"].Success)
            .ToLookup(m => m.Groups["alias"].Value, m => m.Groups["table"].Value, StringComparer.Ordinal);
        return
        [
            .. plan.Where(step => !step.Contains("VIRTUAL TABLE", StringComparison.Ordinal))
                .Select(step => FullRead().Match(step)).Where(m => m.Success)
                .Select(m => m.Groups["name"].Value)
                .SelectMany(name => names.Contains(name) ? names[name] : [name])
                .Where(tables.Contains) // not a subquery's name: what that reads has steps of its own
                .Distinct(StringComparer.Ordinal),
        ];
    }

    /// <summary>
    /// The nearest async method of Pinmeld's on the stack: whatever awaits the query is always there, as a query starts
    /// before anything is awaited. Others are skipped where possible, as the compiler may inline them.
    /// </summary>
    private static string? CallingMethod()
    {
        var methods = new StackTrace(2, fNeedFileInfo: false).GetFrames().Select(f => f.GetMethod())
            .Where(m => m?.DeclaringType?.Assembly.GetName().Name is { } name
                && name.StartsWith("Pinmeld.", StringComparison.Ordinal) && name != "Pinmeld.Tests").ToList();
        var method = methods.Find(m => m!.Name == "MoveNext") ?? methods.FirstOrDefault();
        return method is null ? null : MethodName(method.DeclaringType!.FullName!, method.Name);
    }

    /// <summary><c>DocGraph.GraphAsync</c> for the compiler's <c>Pinmeld.Api.Features.Docs.DocGraph+&lt;GraphAsync&gt;d__1</c>.</summary>
    internal static string MethodName(string type, string method)
    {
        var parts = type.Split('[')[0].Split('+');
        var written = parts.Append(method).Select(p => WrittenName().Match(p)).FirstOrDefault(m => m.Success)?.Groups["name"].Value ?? method;
        var owner = string.Join('.', parts.Where(p => !p.StartsWith('<')));
        return $"{owner[(owner.LastIndexOf('.') + 1)..]}.{written}";
    }

    [GeneratedRegex(@"^\s*(SELECT|UPDATE|DELETE|WITH)\b")]
    private static partial Regex Explainable();

    [GeneratedRegex("""\b(?:FROM|JOIN|UPDATE)\s+"(?<table>\w+)"(?:\s+AS\s+"(?<alias>\w+)")?""")]
    private static partial Regex TableName();

    [GeneratedRegex(@"\bWHERE 0\b")]
    private static partial Regex NeverTrue();

    [GeneratedRegex(@"^(?:SCAN (?<name>\w+)\b(?! ROW)|SEARCH (?<name>\w+) USING AUTOMATIC )")]
    private static partial Regex FullRead();

    [GeneratedRegex(@"<(?<name>\w+)>")]
    private static partial Regex WrittenName();
}

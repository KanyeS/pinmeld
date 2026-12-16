using System.Collections.Concurrent;
using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Pinmeld.Api.Features.DataSources.Schema;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Network;

namespace Pinmeld.Api.Features.DataSources.Adapters.Sql;

/// <summary>
/// A database, read-only. Settings: <c>host</c>, <c>port</c>, <c>database</c>, <c>username</c>, <c>tls</c>, <c>schemas</c>.
/// Secret: <c>password</c>. Queries are built from the schema's tables and columns (<see cref="SqlBuilderSpec"/>), or
/// written by organisation Admins as <c>{"sql":"SELECT ..."}</c> with <c>@from</c> and <c>@to</c> for the range.
/// Every query is one statement that reads, in a transaction that's read-only where the database allows and always rolled
/// back, with a time limit. Pinmeld connects to the address it checked: public, or on a network the instance allows.
/// </summary>
internal abstract class SqlAdapter(SqlDialect dialect, IOptions<DataSourceOptions> options, TimeProvider clock) : IDataSourceAdapter, ISchemaSource
{
    /// <summary>The most tables and views a schema map keeps; past it, an Admin picks which schemas to map.</summary>
    public const int MaxTables = 1000;
    private const int TimeoutSeconds = 15;
    private static readonly TimeSpan SchemaKeptFor = TimeSpan.FromMinutes(10);
    private readonly IpAllowList _allowed = IpAllowList.Parse(options.Value.AllowedPrivateNetworks);
    private readonly ConcurrentDictionary<string, (SchemaModel Schema, DateTimeOffset Until)> _schemas = new();

    public SqlDialect Dialect => dialect;

    public string Kind => dialect.Kind;

    public string DisplayName => dialect.DisplayName;

    public IReadOnlyList<SettingField> Fields =>
    [
        new("host", "Host", Required: true, Placeholder: "db.example.com",
            Help: "On the public internet, or on a private network the instance allows (Pinmeld__DataSources__AllowedPrivateNetworks)."),
        new("port", "Port", Placeholder: dialect.DefaultPort.ToString(CultureInfo.InvariantCulture)),
        new("database", "Database", Required: true),
        new("username", "Username", Required: true, Help: "Use a user that can only read: Pinmeld never writes, and this makes sure."),
        new("password", "Password", Secret: true),
        new("tls", "Encryption", Placeholder: "require",
            Help: "require (encrypted), verify (encrypted, and the server's certificate checked), prefer, or off for a database on a private network."),
        .. dialect.Kind == "mysql" ? Array.Empty<SettingField>() :
        [
            new SettingField("schemas", "Schemas", Placeholder: "public, sales",
                Help: "Which schemas the schema map and the chart builder show, separated by commas. Empty: all of them."),
        ],
    ];

    /// <summary>Builder queries only read the schema's tables; hand-written SQL is decided per query.</summary>
    public bool RawQueryNeedsAdmin => false;

    public TimeSpan CacheFor => TimeSpan.FromMinutes(1);

    public IReadOnlyDictionary<string, string> Validate(IReadOnlyDictionary<string, string> settings)
    {
        var errors = new Dictionary<string, string>();
        var host = settings.GetValueOrDefault("host")?.Trim() ?? "";
        if (host.Length is 0 or > 253 || Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            errors["host"] = "Give the database's host name or address, without a port or scheme.";
        }

        if (settings.GetValueOrDefault("port") is { Length: > 0 } port && !(int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is > 0 and < 65536))
        {
            errors["port"] = "A port is a number up to 65535.";
        }

        if (string.IsNullOrWhiteSpace(settings.GetValueOrDefault("database")))
        {
            errors["database"] = "Give the database's name.";
        }

        if (string.IsNullOrWhiteSpace(settings.GetValueOrDefault("username")))
        {
            errors["username"] = "Give the user Pinmeld signs in as.";
        }

        if (settings.GetValueOrDefault("tls") is { Length: > 0 } tls && tls.Trim().ToLowerInvariant() is not ("require" or "verify" or "prefer" or "off"))
        {
            errors["tls"] = "Write require, verify, prefer or off.";
        }

        return errors;
    }

    public string? ValidateQuery(JsonElement query)
    {
        if (query.ValueKind == JsonValueKind.Object && query.TryGetProperty("sql", out var sql))
        {
            return sql.ValueKind == JsonValueKind.String ? SqlText.Check(sql.GetString()!, dialect.Kind) : "Write a query.";
        }

        return SqlBuilderSpec.From(query) is { } spec ? spec.Problem() : "Choose a table to chart.";
    }

    /// <summary>Hand-written SQL can read anything the database user can: only organisation Admins write it.</summary>
    public Task<bool> NeedsAdminAsync(SourceContext context, JsonElement query, CancellationToken ct) =>
        Task.FromResult(query.ValueKind == JsonValueKind.Object && query.TryGetProperty("sql", out _));

    public async Task TestAsync(SourceContext context, CancellationToken ct)
    {
        _ = await RunAsync(context, "SELECT 1", [], null, ct);
    }

    /// <summary>
    /// With no search, the tables (kind <c>table</c> or <c>view</c>). Searching for a table's name: its columns and the
    /// columns of the tables it refers to (kind <c>column:date|number|text|boolean</c>, the table as the description),
    /// which is what the builder offers for that table.
    /// </summary>
    public async Task<SourceCatalog> DescribeAsync(SourceContext context, string? search, CancellationToken ct)
    {
        var schema = await SchemaAsync(context, ct);
        var q = search?.Trim() ?? "";
        if (SqlBuilder.Find(schema, q) is { } table)
        {
            var reachable = schema.Tables.Where(t => SqlBuilder.Path(schema, table, t) is not null).ToList();
            return new SourceCatalog([.. reachable.SelectMany(t => t.Columns.Select(c => new CatalogEntry(c.Name, t.Key, "column:" + TypeClass(c.Type))))]);
        }

        return new SourceCatalog([.. schema.Tables
            .Where(t => q.Length == 0 || t.Key.Contains(q, StringComparison.OrdinalIgnoreCase))
            .Select(t => new CatalogEntry(t.Key, t.Rows is { } n && n > 0 ? string.Create(CultureInfo.InvariantCulture, $"about {n:N0} rows") : null, t.Kind))], schema.Truncated);
    }

    public async Task<QueryResult> QueryAsync(SourceContext context, JsonElement query, TimeRange range, CancellationToken ct)
    {
        if (query.TryGetProperty("sql", out var sql))
        {
            var (names, rows) = await RunAsync(context, sql.GetString()!, [], range, ct);
            return ResultShapes.FromCells(names, [.. rows.Select(r => (IReadOnlyList<object?>)r)]);
        }

        var spec = SqlBuilderSpec.From(query)!;
        var schema = await SchemaAsync(context, ct);
        var (text, parameters) = SqlBuilder.Build(spec, schema, dialect, range.To - range.From <= TimeSpan.FromDays(3));
        var (_, answer) = await RunAsync(context, text, parameters, range, ct);
        return SqlBuilder.Shape(spec, answer);
    }

    /* ------------------------------------------------------------------ the schema */

    /// <summary>
    /// The schema the builder joins by: the stored schema map with Admins' decisions (confirmed relations, hidden tables
    /// left out), or, until the map has been read, the database's own, read at most every few minutes.
    /// </summary>
    public async Task<SchemaModel> SchemaAsync(SourceContext context, CancellationToken ct)
    {
        if (context.StoredSchema is { } stored && await stored(ct) is { } map)
        {
            return map;
        }

        var key = context.SourceId + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(context.Settings))));
        if (_schemas.TryGetValue(key, out var kept) && kept.Until > clock.GetUtcNow())
        {
            return kept.Schema;
        }

        var schema = await ReadSchemaAsync(context, ct);
        _schemas[key] = (schema, clock.GetUtcNow() + SchemaKeptFor);
        return schema;
    }

    /// <summary>Reads the database's catalog: tables and views, columns, keys and indexes. Never a row of data.</summary>
    public async Task<SchemaModel> ReadSchemaAsync(SourceContext context, CancellationToken ct)
    {
        var (tableRows, columnRows, keyRows, indexRows) = await WithTransactionAsync(context, async (connection, transaction) => (
            await ReadAsync(connection, transaction, dialect.TablesSql, [], null, ct),
            await ReadAsync(connection, transaction, dialect.ColumnsSql, [], null, ct),
            await ReadAsync(connection, transaction, dialect.KeysSql, [], null, ct),
            await ReadAsync(connection, transaction, dialect.IndexesSql, [], null, ct)), ct);
        var only = context.Setting("schemas").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        return Assemble(tableRows.Rows, columnRows.Rows, keyRows.Rows, indexRows.Rows, only);
    }

    internal static SchemaModel Assemble(
        IReadOnlyList<object?[]> tables, IReadOnlyList<object?[]> columns, IReadOnlyList<object?[]> keys, IReadOnlyList<object?[]> indexes, IReadOnlySet<string> onlySchemas)
    {
        static string S(object?[] r, int i) => i < r.Length && r[i] is { } v ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";
        static string? N(object?[] r, int i) => S(r, i) is { Length: > 0 } s ? s : null;
        static bool B(object?[] r, int i) => i < r.Length && r[i] is { } v && (v is bool b ? b : Convert.ToInt64(v, CultureInfo.InvariantCulture) != 0);
        static string K(string schema, string table) => schema.Length > 0 ? $"{schema}.{table}" : table;

        var kept = tables.Where(r => onlySchemas.Count == 0 || onlySchemas.Contains(S(r, 0))).ToList();
        var keys2 = keys.GroupBy(r => (Kind: S(r, 0), Name: S(r, 1), Key: K(S(r, 2), S(r, 3))))
            .Select(g => (g.Key.Kind, g.Key.Name, g.Key.Key, Rows: g.OrderBy(r => Convert.ToInt64(r[9] ?? 0, CultureInfo.InvariantCulture)).ToList())).ToList();
        var primary = keys2.Where(k => k.Kind == "p").SelectMany(k => k.Rows.Select(r => (k.Key, Column: S(r, 4)))).ToHashSet();
        var columnsByTable = columns.ToLookup(r => K(S(r, 0), S(r, 1)), StringComparer.Ordinal);
        var indexesByTable = indexes.GroupBy(r => (Table: K(S(r, 0), S(r, 1)), Name: S(r, 2)))
            .ToLookup(g => g.Key.Table, g => new SchemaIndex(g.Key.Name, [.. g.Select(r => S(r, 4))], B(g.First(), 3)), StringComparer.Ordinal);
        var result = kept.Take(MaxTables).Select(r =>
        {
            var key = K(S(r, 0), S(r, 1));
            return new SchemaTable(S(r, 0), S(r, 1), S(r, 2) == "view" ? "view" : "table", N(r, 3),
                r.Length > 4 && r[4] is { } n ? Convert.ToInt64(n, CultureInfo.InvariantCulture) : null,
                [.. columnsByTable[key].Select(c => new SchemaColumn(S(c, 2), S(c, 3), B(c, 4), primary.Contains((key, S(c, 2))), N(c, 5), N(c, 6)))],
                [.. indexesByTable[key]], []);
        }).ToList();
        var present = result.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
        var relations = keys2.Where(k => k.Kind == "f").Select(k => new SchemaRelation(
            S(k.Rows[0], 2), S(k.Rows[0], 3), [.. k.Rows.Select(r => S(r, 4))],
            S(k.Rows[0], 5), S(k.Rows[0], 6), [.. k.Rows.Select(r => S(r, 7))],
            SchemaRelation.Declared, N(k.Rows[0], 8) is { } onDelete && onDelete != "NO ACTION" ? $"on delete {onDelete.ToLowerInvariant()}" : null))
            .Where(r => present.Contains(r.FromKey) && present.Contains(r.ToKey))
            .ToList();
        return new SchemaModel(result, relations) { Truncated = kept.Count > MaxTables };
    }

    /// <summary>A column's type as the builder groups them.</summary>
    internal static string TypeClass(string type)
    {
        var t = type.ToLowerInvariant();
        if (t.Contains("date", StringComparison.Ordinal) || t.StartsWith("timestamp", StringComparison.Ordinal) || t is "datetime2" or "smalldatetime" or "datetimeoffset")
        {
            return "date";
        }

        if (t is "boolean" or "bool" or "bit" or "tinyint(1)")
        {
            return "boolean";
        }

        string[] numbers = ["int", "numeric", "decimal", "real", "double", "float", "money", "serial", "number"];
        return numbers.Any(n => t.Contains(n, StringComparison.Ordinal)) && !t.Contains("interval", StringComparison.Ordinal) && !t.Contains("point", StringComparison.Ordinal) ? "number" : "text";
    }

    /* ------------------------------------------------------------------ running queries */

    private Task<(IReadOnlyList<string> Names, IReadOnlyList<object?[]> Rows)> RunAsync(
        SourceContext context, string sql, Dictionary<string, object> parameters, TimeRange? range, CancellationToken ct) =>
        WithTransactionAsync(context, (connection, transaction) => ReadAsync(connection, transaction, sql, parameters, range, ct), ct);

    /// <summary>Connects to the checked address, runs <paramref name="work"/> in a read-only transaction, and always rolls it back.</summary>
    private async Task<T> WithTransactionAsync<T>(SourceContext context, Func<DbConnection, DbTransaction, Task<T>> work, CancellationToken ct)
    {
        var settings = Settings(context);
        var address = await AddressAsync(settings.Host, ct);
        try
        {
            await using var connection = dialect.Connect(settings, address);
            await connection.OpenAsync(ct);
            await using var transaction = await dialect.BeginAsync(connection, TimeoutSeconds, ct);
            try
            {
                return await work(connection, transaction);
            }
            finally
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }
        catch (DbException ex)
        {
            throw new DataSourceException($"{dialect.DisplayName}: {Message(ex)}");
        }
        catch (InvalidOperationException ex) when (ex.InnerException is DbException inner)
        {
            throw new DataSourceException($"{dialect.DisplayName}: {Message(inner)}");
        }
    }

    private static async Task<(IReadOnlyList<string> Names, IReadOnlyList<object?[]> Rows)> ReadAsync(
        DbConnection connection, DbTransaction transaction, string sql, Dictionary<string, object> parameters, TimeRange? range, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.CommandTimeout = TimeoutSeconds;
        var all = new Dictionary<string, object>(parameters);
        if (range is not null && (sql.Contains("@from", StringComparison.OrdinalIgnoreCase) || sql.Contains("@to", StringComparison.OrdinalIgnoreCase)))
        {
            all["from"] = DateTime.SpecifyKind(range.From, DateTimeKind.Utc);
            all["to"] = DateTime.SpecifyKind(range.To, DateTimeKind.Utc);
        }

        foreach (var (name, value) in all)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@" + name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        await using var reader = await command.ExecuteReaderAsync(ct);
        var names = Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetName(i) is { Length: > 0 } n ? n : $"column {i + 1}").ToList();
        var rows = new List<object?[]>();
        while (rows.Count <= MetricQueryService.MaxRows && await reader.ReadAsync(ct))
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = Cell(reader.IsDBNull(i) ? null : reader.GetValue(i));
            }

            rows.Add(row);
        }

        return (names, rows);
    }

    private static object? Cell(object? value) => value switch
    {
        null => null,
        byte[] => "(binary)",
        Guid g => g.ToString(),
        TimeSpan t => t.ToString(),
        string[] a => string.Join(", ", a),
        Array a => string.Join(", ", a.Cast<object?>()),
        _ => value,
    };

    private static string Message(DbException ex)
    {
        var message = ex switch
        {
            Npgsql.PostgresException pg => pg.MessageText + (pg.Position > 0 ? string.Create(CultureInfo.InvariantCulture, $" (at character {pg.Position})") : ""),
            _ => ex.Message,
        };
        return message.Length > 400 ? message[..400] : message;
    }

    private SqlConnectionSettings Settings(SourceContext context)
    {
        var port = int.TryParse(context.Setting("port"), NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : dialect.DefaultPort;
        var tls = context.Setting("tls").Trim().ToLowerInvariant() is { Length: > 0 } t ? t : "require";
        return new SqlConnectionSettings(context.Setting("host").Trim(), port, context.Setting("database").Trim(), context.Setting("username").Trim(), context.Secret("password"), tls);
    }

    /// <summary>The host's address, if it's one data sources may reach: public, or on a network the instance allows.</summary>
    private async Task<IPAddress> AddressAsync(string host, CancellationToken ct)
    {
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
        }
        catch (System.Net.Sockets.SocketException)
        {
            throw new DataSourceException($"Couldn't find {host}. Check the host name.");
        }

        return addresses.FirstOrDefault(a => OutboundGuard.IsPublic(a) || !_allowed.IsEmpty && _allowed.Allows(a))
            ?? throw new DataSourceException("That address is on a private network. An instance administrator can allow it with Pinmeld__DataSources__AllowedPrivateNetworks.");
    }
}

internal sealed class PostgresAdapter(IOptions<DataSourceOptions> options, TimeProvider clock) : SqlAdapter(new PostgresDialect(), options, clock);

internal sealed class MySqlAdapter(IOptions<DataSourceOptions> options, TimeProvider clock) : SqlAdapter(new MySqlDialect(), options, clock);

internal sealed class SqlServerAdapter(IOptions<DataSourceOptions> options, TimeProvider clock) : SqlAdapter(new SqlServerDialect(), options, clock);

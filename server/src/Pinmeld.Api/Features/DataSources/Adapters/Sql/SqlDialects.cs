using System.Data;
using System.Data.Common;
using System.Net;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;

namespace Pinmeld.Api.Features.DataSources.Adapters.Sql;

/// <summary>How Pinmeld reaches a database: where, as whom, and whether the connection is encrypted.</summary>
/// <param name="Tls"><c>require</c> (encrypted), <c>verify</c> (encrypted, and the certificate checked), <c>prefer</c> or <c>off</c>.</param>
internal sealed record SqlConnectionSettings(string Host, int Port, string Database, string User, string? Password, string Tls);

/// <summary>
/// What differs between databases: quoting names, cutting time into hours or days, limiting rows, connecting, making a
/// transaction read-only, and the catalog queries a schema is read with. The catalog queries answer in fixed columns:
/// <list type="bullet">
/// <item>tables: schema, name, kind (table|view), comment, approximate rows;</item>
/// <item>columns: schema, table, name, type, nullable, default, comment;</item>
/// <item>keys, a row per column: kind (p|f), name, schema, table, column, referenced schema, table and column, on delete, position;</item>
/// <item>indexes, a row per column: schema, table, index, unique, column.</item>
/// </list>
/// </summary>
internal abstract class SqlDialect
{
    public abstract string Kind { get; }

    public abstract string DisplayName { get; }

    public abstract int DefaultPort { get; }

    /// <summary>A name quoted so it can only be that name.</summary>
    public abstract string Quote(string name);

    /// <summary>The start of the hour or day a time column's value is in.</summary>
    public abstract string Bucket(string column, bool hourly);

    /// <summary>A SELECT (without its own limit) keeping its first <paramref name="rows"/> rows.</summary>
    public abstract string Limit(string select, int rows);

    /// <summary>The average of a column, as a fractional number even when the column is a whole one.</summary>
    public virtual string Average(string column) => $"AVG({column})";

    /// <summary>Whether a column's value contains a parameter's text.</summary>
    public abstract string Contains(string column, string parameter);

    public abstract DbConnection Connect(SqlConnectionSettings settings, IPAddress address);

    /// <summary>Opens the transaction a query runs in: read-only where the database can say so, with a time limit.</summary>
    public abstract Task<DbTransaction> BeginAsync(DbConnection connection, int timeoutSeconds, CancellationToken ct);

    public abstract string TablesSql { get; }

    public abstract string ColumnsSql { get; }

    public abstract string KeysSql { get; }

    public abstract string IndexesSql { get; }

    /// <summary>Names "schema.table" the way the database does, or just "table" where there are no schemas.</summary>
    public string Table(string schema, string name) => schema.Length > 0 ? $"{Quote(schema)}.{Quote(name)}" : Quote(name);

    protected static async Task RunAsync(DbConnection connection, DbTransaction transaction, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct);
    }
}

internal sealed class PostgresDialect : SqlDialect
{
    private const string NotSystem = "n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\\_toast%' AND n.nspname NOT LIKE 'pg\\_temp%'";

    public override string Kind => "postgres";

    public override string DisplayName => "PostgreSQL";

    public override int DefaultPort => 5432;

    public override string Quote(string name) => $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    public override string Bucket(string column, bool hourly) => $"date_trunc('{(hourly ? "hour" : "day")}', {column})";

    public override string Limit(string select, int rows) => $"{select}\nLIMIT {rows}";

    public override string Average(string column) => $"AVG({column})::float8";

    public override string Contains(string column, string parameter) => $"strpos({column}::text, {parameter}) > 0";

    public override DbConnection Connect(SqlConnectionSettings s, IPAddress address) => new NpgsqlConnection(new NpgsqlConnectionStringBuilder
    {
        Host = address.ToString(), Port = s.Port, Database = s.Database, Username = s.User, Password = s.Password,
        SslMode = s.Tls switch { "off" => SslMode.Disable, "prefer" => SslMode.Prefer, "verify" => SslMode.VerifyCA, _ => SslMode.Require },
        Timeout = 5, CommandTimeout = 20, ApplicationName = "Pinmeld", MaxPoolSize = 5, ConnectionIdleLifetime = 60,
    }.ConnectionString);

    public override async Task<DbTransaction> BeginAsync(DbConnection connection, int timeoutSeconds, CancellationToken ct)
    {
        var transaction = await connection.BeginTransactionAsync(ct);
        await RunAsync(connection, transaction, $"SET TRANSACTION READ ONLY; SET LOCAL statement_timeout = {timeoutSeconds * 1000}", ct);
        return transaction;
    }

    public override string TablesSql => $"""
        SELECT n.nspname, c.relname, CASE WHEN c.relkind IN ('v', 'm') THEN 'view' ELSE 'table' END,
               obj_description(c.oid, 'pg_class'), GREATEST(c.reltuples, 0)::bigint
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'v', 'm', 'p', 'f') AND NOT c.relispartition AND {NotSystem}
        ORDER BY 1, 2
        """;

    public override string ColumnsSql => $"""
        SELECT n.nspname, c.relname, a.attname, format_type(a.atttypid, a.atttypmod), NOT a.attnotnull,
               pg_get_expr(d.adbin, d.adrelid), col_description(c.oid, a.attnum)
        FROM pg_attribute a
        JOIN pg_class c ON c.oid = a.attrelid JOIN pg_namespace n ON n.oid = c.relnamespace
        LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE a.attnum > 0 AND NOT a.attisdropped AND c.relkind IN ('r', 'v', 'm', 'p', 'f') AND NOT c.relispartition AND {NotSystem}
        ORDER BY 1, 2, a.attnum
        """;

    public override string KeysSql => $"""
        SELECT con.contype::text, con.conname, n.nspname, c.relname, a.attname, fn.nspname, fc.relname, fa.attname,
               CASE con.confdeltype WHEN 'c' THEN 'CASCADE' WHEN 'n' THEN 'SET NULL' WHEN 'd' THEN 'SET DEFAULT' WHEN 'r' THEN 'RESTRICT' ELSE NULL END,
               k.o
        FROM pg_constraint con
        JOIN pg_class c ON c.oid = con.conrelid JOIN pg_namespace n ON n.oid = c.relnamespace
        CROSS JOIN LATERAL unnest(con.conkey, coalesce(con.confkey, con.conkey)) WITH ORDINALITY AS k(col, fcol, o)
        JOIN pg_attribute a ON a.attrelid = con.conrelid AND a.attnum = k.col
        LEFT JOIN pg_class fc ON fc.oid = con.confrelid LEFT JOIN pg_namespace fn ON fn.oid = fc.relnamespace
        LEFT JOIN pg_attribute fa ON fa.attrelid = con.confrelid AND fa.attnum = k.fcol
        WHERE con.contype IN ('p', 'f') AND {NotSystem}
        ORDER BY 2, 10
        """;

    public override string IndexesSql => $"""
        SELECT n.nspname, c.relname, i.relname, ix.indisunique, pg_get_indexdef(ix.indexrelid, k + 1, true)
        FROM pg_index ix
        JOIN pg_class i ON i.oid = ix.indexrelid JOIN pg_class c ON c.oid = ix.indrelid JOIN pg_namespace n ON n.oid = c.relnamespace
        CROSS JOIN LATERAL generate_subscripts(ix.indkey, 1) AS k
        WHERE {NotSystem}
        ORDER BY 1, 2, 3, k
        """;
}

internal sealed class MySqlDialect : SqlDialect
{
    public override string Kind => "mysql";

    public override string DisplayName => "MySQL / MariaDB";

    public override int DefaultPort => 3306;

    public override string Quote(string name) => $"`{name.Replace("`", "``", StringComparison.Ordinal)}`";

    public override string Bucket(string column, bool hourly) =>
        hourly ? $"DATE_FORMAT({column}, '%Y-%m-%d %H:00:00')" : $"DATE({column})";

    public override string Limit(string select, int rows) => $"{select}\nLIMIT {rows}";

    public override string Contains(string column, string parameter) => $"LOCATE({parameter}, {column}) > 0";

    public override DbConnection Connect(SqlConnectionSettings s, IPAddress address) => new MySqlConnection(new MySqlConnectionStringBuilder
    {
        Server = address.ToString(), Port = (uint)s.Port, Database = s.Database, UserID = s.User, Password = s.Password,
        SslMode = s.Tls switch { "off" => MySqlSslMode.None, "prefer" => MySqlSslMode.Preferred, "verify" => MySqlSslMode.VerifyCA, _ => MySqlSslMode.Required },
        ConnectionTimeout = 5, DefaultCommandTimeout = 20, ApplicationName = "Pinmeld", MaximumPoolSize = 5, ConnectionIdleTimeout = 60,
        AllowLoadLocalInfile = false, AllowUserVariables = false,
    }.ConnectionString);

    public override async Task<DbTransaction> BeginAsync(DbConnection connection, int timeoutSeconds, CancellationToken ct)
    {
        await using (var command = connection.CreateCommand())
        {
            // Before the transaction: MariaDB has no MAX_EXECUTION_TIME, and says so; then it relies on the command's own limit.
            command.CommandText = $"SET SESSION MAX_EXECUTION_TIME = {timeoutSeconds * 1000}";
            try
            {
                await command.ExecuteNonQueryAsync(ct);
            }
            catch (MySqlException)
            {
                // MariaDB.
            }
        }

        return await ((MySqlConnection)connection).BeginTransactionAsync(IsolationLevel.RepeatableRead, isReadOnly: true, ct);
    }

    public override string TablesSql => """
        SELECT '', TABLE_NAME, CASE WHEN TABLE_TYPE = 'VIEW' THEN 'view' ELSE 'table' END, NULLIF(TABLE_COMMENT, ''), TABLE_ROWS
        FROM information_schema.TABLES WHERE TABLE_SCHEMA = DATABASE() ORDER BY TABLE_NAME
        """;

    public override string ColumnsSql => """
        SELECT '', TABLE_NAME, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE = 'YES', COLUMN_DEFAULT, NULLIF(COLUMN_COMMENT, '')
        FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() ORDER BY TABLE_NAME, ORDINAL_POSITION
        """;

    public override string KeysSql => """
        SELECT 'f', k.CONSTRAINT_NAME, '', k.TABLE_NAME, k.COLUMN_NAME, '', k.REFERENCED_TABLE_NAME, k.REFERENCED_COLUMN_NAME, r.DELETE_RULE, k.ORDINAL_POSITION
        FROM information_schema.KEY_COLUMN_USAGE k
        JOIN information_schema.REFERENTIAL_CONSTRAINTS r
          ON r.CONSTRAINT_SCHEMA = k.CONSTRAINT_SCHEMA AND r.CONSTRAINT_NAME = k.CONSTRAINT_NAME AND r.TABLE_NAME = k.TABLE_NAME
        WHERE k.TABLE_SCHEMA = DATABASE() AND k.REFERENCED_TABLE_NAME IS NOT NULL AND k.REFERENCED_TABLE_SCHEMA = DATABASE()
        UNION ALL
        SELECT 'p', CONCAT(TABLE_NAME, '_pkey'), '', TABLE_NAME, COLUMN_NAME, NULL, NULL, NULL, NULL, SEQ_IN_INDEX
        FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND INDEX_NAME = 'PRIMARY'
        ORDER BY 2, 10
        """;

    public override string IndexesSql => """
        SELECT '', TABLE_NAME, INDEX_NAME, NON_UNIQUE = 0, COLUMN_NAME
        FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = DATABASE() AND INDEX_NAME <> 'PRIMARY'
        ORDER BY TABLE_NAME, INDEX_NAME, SEQ_IN_INDEX
        """;
}

internal sealed class SqlServerDialect : SqlDialect
{
    public override string Kind => "sqlserver";

    public override string DisplayName => "SQL Server / Azure SQL";

    public override int DefaultPort => 1433;

    public override string Quote(string name) => $"[{name.Replace("]", "]]", StringComparison.Ordinal)}]";

    public override string Bucket(string column, bool hourly) =>
        hourly ? $"DATEADD(hour, DATEDIFF(hour, 0, {column}), 0)" : $"CAST(CAST({column} AS date) AS datetime2)";

    public override string Limit(string select, int rows) =>
        select.StartsWith("SELECT ", StringComparison.Ordinal) ? $"SELECT TOP ({rows}) {select[7..]}" : select;

    public override string Average(string column) => $"AVG(CAST({column} AS float))";

    public override string Contains(string column, string parameter) => $"CHARINDEX({parameter}, {column}) > 0";

    /// <param name="address">The address checked; the server's name is still what its certificate is checked against.</param>
    public override DbConnection Connect(SqlConnectionSettings s, IPAddress address) => new SqlConnection(new SqlConnectionStringBuilder
    {
        DataSource = $"tcp:{address},{s.Port}", InitialCatalog = s.Database, UserID = s.User, Password = s.Password,
        Encrypt = s.Tls is "off" or "prefer" ? SqlConnectionEncryptOption.Optional : SqlConnectionEncryptOption.Mandatory,
        TrustServerCertificate = s.Tls != "verify",
        HostNameInCertificate = s.Host,
        ConnectTimeout = 5, CommandTimeout = 20, ApplicationName = "Pinmeld", MaxPoolSize = 5, ApplicationIntent = ApplicationIntent.ReadOnly,
    }.ConnectionString);

    /// <summary>SQL Server can't make a transaction read-only: this one is always rolled back, so anything a query changes is undone.</summary>
    public override async Task<DbTransaction> BeginAsync(DbConnection connection, int timeoutSeconds, CancellationToken ct)
    {
        var transaction = await connection.BeginTransactionAsync(ct);
        await RunAsync(connection, transaction, "SET LOCK_TIMEOUT 5000", ct);
        return transaction;
    }

    public override string TablesSql => """
        SELECT s.name, o.name, CASE o.type WHEN 'V' THEN 'view' ELSE 'table' END, CAST(ep.value AS nvarchar(max)),
               (SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id = o.object_id AND p.index_id IN (0, 1))
        FROM sys.objects o JOIN sys.schemas s ON s.schema_id = o.schema_id
        LEFT JOIN sys.extended_properties ep ON ep.class = 1 AND ep.major_id = o.object_id AND ep.minor_id = 0 AND ep.name = 'MS_Description'
        WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0
        ORDER BY 1, 2
        """;

    public override string ColumnsSql => """
        SELECT s.name, o.name, c.name,
               TYPE_NAME(c.user_type_id) + CASE
                 WHEN TYPE_NAME(c.user_type_id) IN ('varchar', 'char', 'varbinary', 'binary') THEN '(' + IIF(c.max_length = -1, 'max', CAST(c.max_length AS varchar(10))) + ')'
                 WHEN TYPE_NAME(c.user_type_id) IN ('nvarchar', 'nchar') THEN '(' + IIF(c.max_length = -1, 'max', CAST(c.max_length / 2 AS varchar(10))) + ')'
                 WHEN TYPE_NAME(c.user_type_id) IN ('decimal', 'numeric') THEN '(' + CAST(c.precision AS varchar(5)) + ',' + CAST(c.scale AS varchar(5)) + ')'
                 ELSE '' END,
               c.is_nullable, OBJECT_DEFINITION(c.default_object_id), CAST(ep.value AS nvarchar(max))
        FROM sys.columns c
        JOIN sys.objects o ON o.object_id = c.object_id JOIN sys.schemas s ON s.schema_id = o.schema_id
        LEFT JOIN sys.extended_properties ep ON ep.class = 1 AND ep.major_id = c.object_id AND ep.minor_id = c.column_id AND ep.name = 'MS_Description'
        WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0
        ORDER BY s.name, o.name, c.column_id
        """;

    public override string KeysSql => """
        SELECT 'f', fk.name, ps.name, pt.name, pc.name, rs.name, rt.name, rc.name,
               REPLACE(fk.delete_referential_action_desc, '_', ' '), fkc.constraint_column_id
        FROM sys.foreign_keys fk
        JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
        JOIN sys.tables pt ON pt.object_id = fkc.parent_object_id JOIN sys.schemas ps ON ps.schema_id = pt.schema_id
        JOIN sys.columns pc ON pc.object_id = fkc.parent_object_id AND pc.column_id = fkc.parent_column_id
        JOIN sys.tables rt ON rt.object_id = fkc.referenced_object_id JOIN sys.schemas rs ON rs.schema_id = rt.schema_id
        JOIN sys.columns rc ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
        UNION ALL
        SELECT 'p', i.name, s.name, t.name, c.name, NULL, NULL, NULL, NULL, ic.key_ordinal
        FROM sys.indexes i
        JOIN sys.tables t ON t.object_id = i.object_id JOIN sys.schemas s ON s.schema_id = t.schema_id
        JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.is_primary_key = 1
        ORDER BY 2, 10
        """;

    public override string IndexesSql => """
        SELECT s.name, t.name, i.name, i.is_unique, c.name
        FROM sys.indexes i
        JOIN sys.objects t ON t.object_id = i.object_id JOIN sys.schemas s ON s.schema_id = t.schema_id
        JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE t.is_ms_shipped = 0 AND t.type IN ('U', 'V') AND i.name IS NOT NULL AND i.is_primary_key = 0 AND ic.is_included_column = 0
        ORDER BY s.name, t.name, i.name, ic.key_ordinal
        """;
}

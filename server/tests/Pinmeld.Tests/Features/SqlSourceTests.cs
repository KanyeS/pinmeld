using System.Net;
using System.Text.Json;
using Pinmeld.Api.Features.DataSources.Adapters.Sql;
using Pinmeld.Api.Features.DataSources.Schema;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

/// <summary>SQL databases: one statement that reads, builder SQL from the schema, and the network and Admin rules.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class SqlSourceTests(PinmeldApiFactory factory)
{
    [Theory]
    [InlineData("postgres", "SELECT 1", null)]
    [InlineData("postgres", "  with x as (select 1) select * from x;  ", null)]
    [InlineData("postgres", "SELECT ';' AS semi, \"a;b\" FROM t -- ; trailing comment", null)]
    [InlineData("postgres", "SELECT $$;$$, $tag$ ; $tag$ /* ; /* nested ; */ */", null)]
    [InlineData("postgres", "SELECT 1; DROP TABLE orders", "one statement")]
    [InlineData("postgres", "SELECT 'it''s'; COMMIT", "one statement")]
    [InlineData("postgres", "SELECT E'\\';' ; DELETE FROM t", "one statement")]
    [InlineData("postgres", "DELETE FROM orders", "start the query")]
    [InlineData("postgres", "SELECT 'unclosed", "isn't closed")]
    [InlineData("mysql", "SELECT 'a\\';' # ; comment", null)]
    [InlineData("mysql", "SELECT `x;y` FROM t; UPDATE t SET a = 1", "one statement")]
    [InlineData("mysql", "VALUES ROW(1)", "start the query")]
    [InlineData("sqlserver", "SELECT [a;b] FROM t", null)]
    [InlineData("sqlserver", "SELECT 1 EXEC('drop table t')", null)] // one statement by semicolons: the rolled-back transaction and a read-only user are the walls here
    [InlineData("sqlserver", "SELECT 1; EXEC sp_who", "one statement")]
    public void Hand_written_SQL_is_one_statement_that_reads(string kind, string sql, string? problem)
    {
        var found = SqlText.Check(sql, kind);
        if (problem is null)
        {
            Assert.Null(found);
        }
        else
        {
            Assert.Contains(problem, found, StringComparison.Ordinal);
        }
    }

    private static readonly SchemaModel Shop = new(
        [
            Table("shop", "orders", "id", "customer_id", "status", "total", "created_at"),
            Table("shop", "customers", "id", "name", "country", "region_id"),
            Table("shop", "regions", "id", "name"),
            Table("shop", "order_items", "order_id", "qty"),
            Table("other", "weird\"name", "id", "x]y"),
        ],
        [
            new("shop", "orders", ["customer_id"], "shop", "customers", ["id"], SchemaRelation.Declared),
            new("shop", "customers", ["region_id"], "shop", "regions", ["id"], SchemaRelation.Declared),
            new("shop", "order_items", ["order_id"], "shop", "orders", ["id"], SchemaRelation.Declared),
            new("shop", "orders", ["id"], "other", "weird\"name", ["id"], SchemaRelation.Inferred), // not followed until confirmed
        ]);

    private static SchemaTable Table(string schema, string name, params string[] columns) =>
        new(schema, name, "table", null, null, [.. columns.Select(c => new SchemaColumn(c, c.EndsWith("_at", StringComparison.Ordinal) ? "timestamptz" : "text", true, c == "id", null, null))], [], []);

    private static SqlBuilderSpec Spec(string json) => SqlBuilderSpec.From(JsonDocument.Parse(json).RootElement)!;

    [Fact]
    public void Builder_SQL_follows_relations_from_the_referring_side_and_quotes_every_name()
    {
        var spec = Spec("""
            {"table":"shop.orders","measures":[{"fn":"sum","column":"total"}],"date":"created_at","over":"time",
             "breakdown":{"table":"shop.regions","column":"name"},"filter":{"column":"status","match":"contains","value":"pa'id"}}
            """);
        Assert.Null(spec.Problem());
        var (sql, parameters) = SqlBuilder.Build(spec, Shop, new PostgresDialect(), hourly: false);
        Assert.Equal("""
            SELECT date_trunc('day', t0."created_at") AS t, t2."name" AS k, SUM(t0."total") AS m0
            FROM "shop"."orders" t0
            LEFT JOIN "shop"."customers" t1 ON t0."customer_id" = t1."id"
            LEFT JOIN "shop"."regions" t2 ON t1."region_id" = t2."id"
            WHERE t0."created_at" >= @from AND t0."created_at" < @to AND strpos(t0."status"::text, @filter) > 0
            GROUP BY date_trunc('day', t0."created_at"), t2."name"
            ORDER BY t
            LIMIT 10001
            """.ReplaceLineEndings("\n"), sql);
        Assert.Equal("pa'id", parameters["filter"]); // a value is a parameter, never SQL

        var totals = SqlBuilder.Build(Spec("""{"table":"shop.orders","measures":[{"fn":"count"},{"fn":"avg","column":"total"}],"over":"total","breakdown":{"column":"status"},"limit":3}"""),
            Shop, new SqlServerDialect(), hourly: false).Sql;
        Assert.StartsWith("SELECT TOP (4) t0.[status] AS k, COUNT(*) AS m0, AVG(CAST(t0.[total] AS float)) AS m1", totals, StringComparison.Ordinal);

        // A name can only be a name.
        Assert.Equal("`a``b`", new MySqlDialect().Quote("a`b"));
        Assert.Equal("[x]]y]", new SqlServerDialect().Quote("x]y"));

        // Names the schema hasn't got, and tables only reachable against a relation's direction, are refused.
        Assert.Throws<Pinmeld.Api.Features.DataSources.DataSourceException>(() => SqlBuilder.Build(Spec("""{"table":"shop.orders","measures":[{"fn":"sum","column":"total; DROP TABLE x"}],"over":"total"}"""), Shop, new PostgresDialect(), false));
        var reverse = Assert.Throws<Pinmeld.Api.Features.DataSources.DataSourceException>(() =>
            SqlBuilder.Build(Spec("""{"table":"shop.orders","measures":[{"fn":"count"}],"over":"total","breakdown":{"table":"shop.order_items","column":"qty"}}"""), Shop, new PostgresDialect(), false));
        Assert.Contains("isn't one shop.orders refers to", reverse.Message, StringComparison.Ordinal);
        Assert.Throws<Pinmeld.Api.Features.DataSources.DataSourceException>(() =>
            SqlBuilder.Build(Spec("""{"table":"shop.orders","measures":[{"fn":"count"}],"over":"total","breakdown":{"table":"other.weird\"name","column":"id"}}"""), Shop, new PostgresDialect(), false));
    }

    [Fact]
    public void A_schema_map_keeps_at_most_a_thousand_tables()
    {
        var tables = Enumerable.Range(0, 1500).Select(i => new object?[] { "public", $"t{i:D4}", "table", null, 0L }).ToList();
        var schema = SqlAdapter.Assemble(tables, [], [], [], new HashSet<string>());

        Assert.Equal(1000, SqlAdapter.MaxTables);
        Assert.Equal(1000, schema.Tables.Count);
        Assert.True(schema.Truncated);
        Assert.False(SqlAdapter.Assemble([.. tables.Take(1000)], [], [], [], new HashSet<string>()).Truncated);
    }

    [Fact]
    public void A_schema_is_assembled_from_the_catalog_rows()
    {
        var schema = SqlAdapter.Assemble(
            [["shop", "orders", "table", "Every order", 300L], ["shop", "customers", "table", null, 3L], ["audit", "log", "table", null, 0L]],
            [["shop", "orders", "id", "integer", false, "nextval('x')", null], ["shop", "orders", "customer_id", "integer", false, null, null],
             ["shop", "customers", "id", "integer", false, null, null]],
            [["p", "orders_pkey", "shop", "orders", "id", null, null, null, null, 1L],
             ["f", "orders_customer_fk", "shop", "orders", "customer_id", "shop", "customers", "id", "CASCADE", 1L]],
            [["shop", "orders", "orders_customer", false, "customer_id"]],
            new HashSet<string> { "shop" });

        Assert.Equal(["shop.orders", "shop.customers"], schema.Tables.Select(t => t.Key)); // only the schemas chosen
        var orders = schema.Tables[0];
        Assert.Equal(("Every order", 300L), (orders.Comment, orders.Rows));
        Assert.True(orders.Columns.Single(c => c.Name == "id").PrimaryKey);
        Assert.Equal("orders_customer", Assert.Single(orders.Indexes).Name);
        var relation = Assert.Single(schema.Relations);
        Assert.Equal("shop.orders(customer_id)->shop.customers(id)", relation.Id);
        Assert.Equal("on delete cascade", relation.Note);

        Assert.Equal("date", SqlAdapter.TypeClass("timestamp with time zone"));
        Assert.Equal("number", SqlAdapter.TypeClass("numeric(10,2)"));
        Assert.Equal("text", SqlAdapter.TypeClass("interval"));
        Assert.Equal("boolean", SqlAdapter.TypeClass("bit"));
    }

    [Fact]
    public async Task Databases_on_private_networks_are_refused_and_hand_written_SQL_is_for_Admins()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        var (commenter, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");
        using var _ = admin;
        using var __ = commenter;

        using (var bad = await admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "postgres", name = "Shop", settings = new { host = "db.example.com:5432", database = "", username = "r", tls = "maybe" }, secrets = new { },
            spaces = new { general = true, projectIds = Array.Empty<Guid>() },
        }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            var body = await bad.Content.ReadAsStringAsync();
            Assert.Contains("host", body, StringComparison.Ordinal);
            Assert.Contains("database", body, StringComparison.Ordinal);
            Assert.Contains("tls", body, StringComparison.Ordinal);
        }

        using var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "postgres", name = "Shop", settings = new { host = "127.0.0.1", database = "shop", username = "reader" }, secrets = new { password = "pw" },
            spaces = new { general = false, projectIds = new[] { project.Id } },
        });
        var source = await created.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
        using (var test = await admin.PostAsync(new Uri($"/api/orgs/{org.Id}/data-sources/{source.Id}/test", UriKind.Relative), null))
        {
            var result = await test.ReadAsync<TestResultDto>();
            Assert.False(result.Ok);
            Assert.Contains("private network", result.Error, StringComparison.Ordinal);
        }

        var sql = new { sql = "SELECT created_at, total FROM shop.orders WHERE created_at >= @from" };
        await commenter.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new { projectId = project.Id, dataSourceId = source.Id, name = "Raw", query = sql }).ExpectAsync(HttpStatusCode.Forbidden);
        await admin.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new { projectId = project.Id, dataSourceId = source.Id, name = "Two", query = new { sql = "SELECT 1; SELECT 2" } })
            .ExpectAsync(HttpStatusCode.BadRequest);
        using var raw = await admin.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new { projectId = project.Id, dataSourceId = source.Id, name = "Raw", query = sql });
        Assert.Equal(HttpStatusCode.Created, raw.StatusCode);

        // The builder is for everyone who makes charts.
        using var built = await commenter.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new
        {
            projectId = project.Id, dataSourceId = source.Id, name = "Orders",
            query = new { table = "shop.orders", measures = new[] { new { fn = "count" } }, date = "created_at", over = "time" },
        });
        Assert.Equal(HttpStatusCode.Created, built.StatusCode);
    }
}

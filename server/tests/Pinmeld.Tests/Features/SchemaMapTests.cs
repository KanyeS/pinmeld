using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pinmeld.Api.Features.DataSources.Schema;
using Pinmeld.Domain.DataSources;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record SchemaColumnDto(string Name, string Type, string TypeClass, bool PrimaryKey, string? Note);

public sealed record SchemaTableDto(string Key, string Name, List<SchemaColumnDto> Columns, string? Note, bool Hidden);

public sealed record SchemaRelationDto(string Id, string From, string To, string Kind);

public sealed record SchemaChangeDto(DateTime At, string Text);

public sealed record SchemaMapDto(Guid SourceId, DateTime? ReadAt, string? Error, List<SchemaTableDto> Tables, List<SchemaRelationDto> Relations, List<SchemaChangeDto> Changes, bool CanManage);

public sealed record SchemaBoardDto(Guid BoardId, string Title, int Tables);

/// <summary>Schema maps: suggested relations, what changed between reads, Admins' decisions, notes, and boards made of them.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class SchemaMapTests(PinmeldApiFactory factory)
{
    private static SchemaTable Table(string schema, string name, params (string Name, string Type, bool Key)[] columns) =>
        new(schema, name, "table", null, null, [.. columns.Select(c => new SchemaColumn(c.Name, c.Type, true, c.Key, null, null))], [], []);

    private static readonly SchemaModel Shop = new(
        [
            Table("shop", "orders", ("id", "integer", true), ("customer_id", "integer", false), ("category_id", "bigint", false), ("paid", "boolean", false), ("created_at", "timestamptz", false)),
            Table("shop", "customers", ("id", "integer", true), ("name", "text", false), ("region_id", "integer", false)),
            Table("shop", "regions", ("id", "integer", true), ("name", "text", false)),
            Table("shop", "categories", ("id", "integer", true), ("label", "text", false)),
            Table("shop", "audit", ("id", "uuid", true), ("ordersId", "uuid", false)),
            Table("shop", "lonely", ("id", "integer", true)),
        ],
        [new("shop", "customers", ["region_id"], "shop", "regions", ["id"], SchemaRelation.Declared)]);

    [Fact]
    public void Relations_are_suggested_from_names_and_matching_key_types()
    {
        var found = RelationInference.Infer(Shop).Select(SchemaDiff.Describe).ToList();
        Assert.Contains("shop.orders.customer_id → shop.customers.id", found);
        Assert.Contains("shop.orders.category_id → shop.categories.id", found); // categor(y→ies), integer and bigint are both numbers
        Assert.DoesNotContain(found, f => f.StartsWith("shop.customers.region_id", StringComparison.Ordinal)); // declared already
        Assert.DoesNotContain(found, f => f.StartsWith("shop.audit", StringComparison.Ordinal)); // a uuid can't refer to an integer key
        Assert.Equal(2, found.Count);

        Assert.Equal("customer", RelationInference.Stem("CustomerId"));
        Assert.Equal("customer", RelationInference.Stem("customerID"));
        Assert.Null(RelationInference.Stem("paid"));
        Assert.Null(RelationInference.Stem("valid"));
        Assert.Null(RelationInference.Stem("id"));
    }

    [Fact]
    public void Changes_between_reads_are_listed()
    {
        var after = new SchemaModel(
            [
                Table("shop", "orders", ("id", "integer", true), ("customer_id", "bigint", false), ("status", "text", false), ("created_at", "timestamptz", false)),
                Table("shop", "customers", ("id", "integer", true), ("name", "text", false), ("region_id", "integer", false)),
                Table("shop", "regions", ("id", "integer", true), ("name", "text", false)),
                Table("shop", "categories", ("id", "integer", true), ("label", "text", false)),
                Table("shop", "audit", ("id", "uuid", true), ("ordersId", "uuid", false)),
                Table("shop", "refunds", ("id", "integer", true)),
            ],
            [new("shop", "orders", ["customer_id"], "shop", "customers", ["id"], SchemaRelation.Declared)]);
        var changes = SchemaDiff.Compare(Shop, after);
        Assert.Equal(
            [
                "Table shop.refunds was added",
                "Table shop.lonely was removed",
                "shop.orders.status (text) was added",
                "shop.orders.category_id was removed",
                "shop.orders.paid was removed",
                "shop.orders.customer_id became bigint (was integer)",
                "Relation shop.orders.customer_id → shop.customers.id was added",
                "Relation shop.customers.region_id → shop.regions.id was removed",
            ],
            changes);
        Assert.Empty(SchemaDiff.Compare(Shop, Shop));
    }

    [Fact]
    public void A_schema_board_puts_related_tables_in_columns_and_draws_their_relations()
    {
        var model = Shop with { Relations = [.. Shop.Relations, .. RelationInference.Infer(Shop)] };
        var applied = SchemaMaps.Applied(model, new SchemaDecisions(
            [model.Relations.Single(r => r.ToTable == "customers").Id], [model.Relations.Single(r => r.ToTable == "categories").Id], ["shop.audit"]), withHidden: false);
        Assert.DoesNotContain(applied.Tables, t => t.Name == "audit");
        Assert.Equal(["declared", "confirmed"], applied.Relations.Select(r => r.Kind));

        var (cards, arrows) = SchemaBoard.Build(applied, applied.Tables, Guid.NewGuid());
        Assert.Equal(5, cards.Count);
        Assert.All(cards, c => Assert.Equal("table", c.Type));
        var at = cards.ToDictionary(c => c.Fields!["table"], c => (c.X, c.Y));
        Assert.Equal(40, at["shop.customers"].X); // the busiest table starts its group
        Assert.True(at["shop.orders"].X > at["shop.customers"].X);
        Assert.Equal(at["shop.orders"].X, at["shop.regions"].X); // both one relation away
        Assert.True(at["shop.lonely"].Y > at["shop.regions"].Y); // tables on their own go below
        Assert.Equal(2, arrows.Count);
        Assert.Contains(arrows, a => cards[a.From].Fields!["table"] == "shop.orders" && cards[a.To].Fields!["table"] == "shop.customers" && a.Label == "customer_id");

        Assert.Equal(["shop.customers", "shop.orders", "shop.regions"], SchemaBoard.Pick(applied, "shop.customers", 1).Select(t => t.Key).Order());
        Assert.Equal(["shop.orders"], SchemaBoard.Pick(applied, "shop.orders", 0).Select(t => t.Key));
    }

    [Fact]
    public async Task People_of_a_space_see_the_map_Admins_decide_on_it_and_anyone_who_comments_describes_it()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        var (commenter, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");
        using var _ = admin;
        using var __ = commenter;

        using var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "postgres", name = "Shop", settings = new { host = "127.0.0.1", database = "shop", username = "reader" }, secrets = new { password = "pw" },
            spaces = new { general = false, projectIds = new[] { project.Id } },
        });
        var source = await created.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
        var model = Shop with { Relations = [.. Shop.Relations, .. RelationInference.Infer(Shop)] };
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            db.DataSourceSchemas.Add(new DataSourceSchema
            {
                DataSourceId = source.Id, SchemaJson = SchemaMaps.Write(model), Hash = "x", ReadAt = DateTime.UtcNow, DecisionsJson = SchemaMaps.Write(SchemaDecisions.Empty),
            });
            await db.SaveChangesAsync();
        }

        var url = $"/api/orgs/{org.Id}/data-sources/{source.Id}/schema";
        var map = await (await commenter.GetAsync(new Uri($"{url}?projectId={project.Id}", UriKind.Relative))).ReadAsync<SchemaMapDto>();
        Assert.False(map.CanManage);
        Assert.Equal(6, map.Tables.Count);
        var suggested = map.Relations.Single(r => r.Kind == "inferred" && r.To == "shop.customers");
        await commenter.GetAsync(new Uri(url, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound); // General isn't given it
        await commenter.PostAsync(new Uri($"{url}/refresh", UriKind.Relative), null).ExpectAsync(HttpStatusCode.Forbidden);
        await commenter.PutJsonAsync($"{url}/hidden", new { tables = new[] { "shop.audit" }, hidden = true }).ExpectAsync(HttpStatusCode.Forbidden);

        map = await (await admin.PutJsonAsync($"{url}/relations", new { id = suggested.Id, decision = "confirm" })).ReadAsync<SchemaMapDto>();
        Assert.Equal("confirmed", map.Relations.Single(r => r.Id == suggested.Id).Kind);
        await admin.PutJsonAsync($"{url}/relations", new { id = "nope", decision = "confirm" }).ExpectAsync(HttpStatusCode.BadRequest);
        map = await (await admin.PutJsonAsync($"{url}/hidden", new { tables = new[] { "shop.audit" }, hidden = true })).ReadAsync<SchemaMapDto>();
        Assert.True(map.Tables.Single(t => t.Key == "shop.audit").Hidden); // Admins still see it

        map = await (await commenter.PutJsonAsync($"{url}/notes", new { projectId = project.Id, table = "shop.orders", column = "paid", text = "  Set when the card payment clears. " }))
            .ReadAsync<SchemaMapDto>();
        Assert.Equal("Set when the card payment clears.", map.Tables.Single(t => t.Key == "shop.orders").Columns.Single(c => c.Name == "paid").Note);
        Assert.DoesNotContain(map.Tables, t => t.Key == "shop.audit"); // hidden from everyone else
        await commenter.PutJsonAsync($"{url}/notes", new { projectId = project.Id, table = "shop.audit", text = "x" }).ExpectAsync(HttpStatusCode.BadRequest);

        using var board = await commenter.PostJsonAsync($"{url}/board", new { projectId = project.Id, table = "shop.orders", hops = 1 });
        var made = await board.ReadAsync<SchemaBoardDto>(HttpStatusCode.Created);
        Assert.Equal(3, made.Tables); // orders, customers (confirmed) and categories (suggested, still drawn)
        Assert.Equal("Shop shop.orders", made.Title);

        // A source whose map was never read is read when first opened; this one can't be reached, so it says why.
        using var other = await admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "mysql", name = "Other", settings = new { host = "127.0.0.1", database = "shop", username = "reader" }, secrets = new { },
            spaces = new { general = true, projectIds = Array.Empty<Guid>() },
        });
        var otherSource = await other.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
        var unread = await (await commenter.GetAsync(new Uri($"/api/orgs/{org.Id}/data-sources/{otherSource.Id}/schema", UriKind.Relative))).ReadAsync<SchemaMapDto>();
        Assert.Null(unread.ReadAt);
        Assert.Contains("private network", unread.Error, StringComparison.Ordinal);
        Assert.Empty(unread.Tables);

        // New settings may be another database: the map is read again when opened. This one can't be reached, so the last read stays, with why.
        await admin.PatchJsonAsync($"/api/orgs/{org.Id}/data-sources/{source.Id}", new { settings = new { host = "127.0.0.2", database = "shop", username = "reader" } })
            .ExpectAsync(HttpStatusCode.OK);
        map = await (await admin.GetAsync(new Uri(url, UriKind.Relative))).ReadAsync<SchemaMapDto>();
        Assert.Contains("private network", map.Error, StringComparison.Ordinal);
        Assert.Equal(6, map.Tables.Count);
    }
}

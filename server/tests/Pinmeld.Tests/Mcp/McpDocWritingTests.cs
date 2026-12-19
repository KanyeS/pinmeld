using System.Text.Json;
using Pinmeld.Api.Features.DataSources.Schema;
using Pinmeld.Domain.DataSources;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Features;
using Pinmeld.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Pinmeld.Tests.Mcp;

/// <summary>Writing docs that use everything a doc can do: the syntax reference, and the real names of charts and tables to embed.</summary>
public sealed partial class McpTests
{
    [Fact]
    public async Task Assistants_are_told_the_doc_syntax_as_instructions_a_tool_and_a_resource()
    {
        var (admin, _, member) = await MemberAsync("Commenter");
        await using var mcp = await ConnectAsync((await SignInAppAsync(member)).AccessToken);

        Assert.Contains("![[feed:https://…]]", mcp.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("doc_syntax", mcp.ServerInstructions, StringComparison.Ordinal);

        var syntax = Text(await mcp.CallToolAsync("doc_syntax"));
        foreach (var part in new[] { "![[metric:Signups@30d]]", "![[table:Shop DB/public.orders]]", "![[feed:https://example.com/feed.xml]]", "![[countdown:2027-01-31 17:00]]", "![[video:https://example.com/demo.mp4]]", "> [!note]", "{% for d in docs(" })
        {
            Assert.Contains(part, syntax, StringComparison.Ordinal);
        }

        var resource = Assert.Single(await mcp.ListResourcesAsync(), r => r.Uri == "pinmeld://help/doc-syntax.md");
        Assert.Equal("text/markdown", resource.MimeType);
        var read = await mcp.ReadResourceAsync(resource.Uri);
        Assert.Equal(syntax, Assert.IsType<TextResourceContents>(Assert.Single(read.Contents)).Text);
        admin.Dispose();
        member.Dispose();
    }

    [Fact]
    public async Task List_charts_gives_a_spaces_charts_and_tables_with_their_embed_text()
    {
        var (admin, orgId, member) = await MemberAsync("Commenter");
        await using var mcp = await ConnectAsync((await SignInAppAsync(member)).AccessToken);

        // Nothing yet: says how charts come to be.
        using (var empty = JsonDocument.Parse(Text(await mcp.CallToolAsync("list_charts", new Dictionary<string, object?> { ["orgId"] = orgId }))))
        {
            Assert.Contains("Nothing to chart", empty.RootElement.GetProperty("note").GetString(), StringComparison.Ordinal);
        }

        using var sampleCreated = await admin.PostJsonAsync($"/api/orgs/{orgId}/data-sources", new { kind = "sample", name = "Sample", spaces = new { general = true } });
        var sample = await sampleCreated.ReadAsync<DataSourceDto>(System.Net.HttpStatusCode.Created);
        using var metric = await member.PostJsonAsync($"/api/orgs/{orgId}/metrics", new { dataSourceId = sample.Id, name = "Visits", query = new { series = "visits" } });
        await metric.ReadAsync<MetricDto>(System.Net.HttpStatusCode.Created);

        using var shopCreated = await admin.PostJsonAsync($"/api/orgs/{orgId}/data-sources", new
        {
            kind = "postgres", name = "Shop DB", settings = new { host = "127.0.0.1", database = "shop", username = "reader" }, secrets = new { password = "pw" },
            spaces = new { general = true },
        });
        var shop = await shopCreated.ReadAsync<DataSourceDto>(System.Net.HttpStatusCode.Created);
        static SchemaTable Table(string name) => new("public", name, "table", null, null, [new SchemaColumn("id", "integer", false, true, null, null)], [], []);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            db.DataSourceSchemas.Add(new DataSourceSchema
            {
                DataSourceId = shop.Id, Hash = "x", ReadAt = DateTime.UtcNow,
                SchemaJson = SchemaMaps.Write(new SchemaModel([Table("orders"), Table("customers"), Table("audit")], [])),
                DecisionsJson = SchemaMaps.Write(new SchemaDecisions([], [], ["public.audit"])),
            });
            await db.SaveChangesAsync();
        }

        var listed = Text(await mcp.CallToolAsync("list_charts", new Dictionary<string, object?> { ["orgId"] = orgId }));
        Assert.Contains("\"embed\":\"![[metric:Visits]]\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"diagram\":\"![[schema:Shop DB]]\"", listed, StringComparison.Ordinal);
        Assert.Contains("\"embed\":\"![[table:Shop DB/public.orders]]\"", listed, StringComparison.Ordinal);
        Assert.DoesNotContain("public.audit", listed, StringComparison.Ordinal); // hidden by an Admin

        var searched = Text(await mcp.CallToolAsync("list_charts", new Dictionary<string, object?> { ["orgId"] = orgId, ["search"] = "CUST" }));
        Assert.Contains("public.customers", searched, StringComparison.Ordinal);
        Assert.DoesNotContain("public.orders", searched, StringComparison.Ordinal);

        // Someone outside the organisation gets nothing.
        var (otherAdmin, _, outsider) = await MemberAsync("Owner");
        await using var asOutsider = await ConnectAsync((await SignInAppAsync(outsider)).AccessToken);
        Assert.True((await asOutsider.CallToolAsync("list_charts", new Dictionary<string, object?> { ["orgId"] = orgId })).IsError);
        admin.Dispose();
        member.Dispose();
        otherAdmin.Dispose();
        outsider.Dispose();
    }
}

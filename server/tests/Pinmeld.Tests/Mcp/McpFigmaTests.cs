using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using Pinmeld.Tests.Features;
using Pinmeld.Tests.Infrastructure;
using ModelContextProtocol.Protocol;

namespace Pinmeld.Tests.Mcp;

/// <summary>Figma through MCP: an assistant finds a page's design and looks at it, and the tools go when Figma is off.</summary>
public sealed partial class McpTests
{
    [Fact]
    public async Task An_assistant_finds_a_pages_design_and_sees_its_picture()
    {
        const string api = "https://api.figma.com";
        var key = $"M{Guid.NewGuid():N}"[..22];
        static HttpResponseMessage Json(object body) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        factory.Outbound.Responders[$"{api}/v1/me"] = (_, _) => Json(new { id = "1", handle = "renders" });
        factory.Outbound.Responders[$"{api}/v1/files/{key}"] = (_, _) => Json(new
        {
            name = "Checkout", version = "9", lastModified = "2026-12-01T10:00:00Z",
            document = new { children = new[] { new { name = "Web", type = "CANVAS", children = new[] { new { id = "1:2", name = "Cart", type = "FRAME", absoluteBoundingBox = new { width = 1440.0, height = 900.0 } } } } } },
        });
        factory.Outbound.Responders[$"{api}/v1/images/{key}"] = (request, _) =>
            Json(new { err = (string?)null, images = new Dictionary<string, string> { ["1:2"] = $"https://figma-images.test/{key}/cart.png" } });
        factory.Outbound.Responders[$"https://figma-images.test/{key}/"] = (_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3]) };

        var (admin, orgId, viewer) = await MemberAsync("Viewer");
        using var _a = admin;
        using var _v = viewer;
        var productId = (await Scenario.CreateProjectAsync(admin, orgId)).Id;
        await admin.PutJsonAsync($"/api/orgs/{orgId}/figma", new { token = "figd_renders" }).ExpectAsync(HttpStatusCode.OK);
        using var linked = await admin.PostJsonAsync($"/api/projects/{productId}/figma/files", new { url = $"https://www.figma.com/design/{key}/Checkout?node-id=1-2" });
        var file = (await linked.ReadAsync<FigmaLinkedDto>(HttpStatusCode.Created)).File;
        await admin.PutJsonAsync($"/api/projects/{productId}/figma/files/{file.Id}", new { frames = new[] { new { nodeId = "1:2", pagePatterns = new[] { "shop.test/cart*" } } } })
            .ExpectAsync(HttpStatusCode.OK);

        await using var mcp = await ConnectAsync((await SignInAppAsync(admin)).AccessToken);
        Assert.Contains("\"name\":\"Cart\"", Text(await mcp.CallToolAsync("list_figma_designs", new Dictionary<string, object?> { ["productId"] = productId })), StringComparison.Ordinal);
        using var designs = JsonDocument.Parse(Text(await mcp.CallToolAsync("page_designs", new Dictionary<string, object?> { ["productId"] = productId, ["url"] = "https://shop.test/cart" })));
        var frameId = designs.RootElement[0].GetProperty("frame").GetProperty("id").GetGuid();

        var frame = await mcp.CallToolAsync("read_figma_frame", new Dictionary<string, object?> { ["frameId"] = frameId });
        Assert.Contains("Cart", Text(frame), StringComparison.Ordinal);
        var image = Assert.Single(frame.Content.OfType<ImageContentBlock>());
        Assert.Equal("image/png", image.MimeType);
        Assert.True((await mcp.CallToolAsync("read_figma_frame", new Dictionary<string, object?> { ["frameId"] = Guid.NewGuid() })).IsError);

        await admin.PutJsonAsync("/api/admin/features", new { figma = false }).ExpectAsync(HttpStatusCode.OK);
        try
        {
            await using var off = await ConnectAsync((await SignInAppAsync(viewer)).AccessToken);
            Assert.DoesNotContain(await off.ListToolsAsync(), t => t.Name is "list_figma_designs" or "read_figma_frame" or "import_figma_site");
        }
        finally
        {
            await admin.PutJsonAsync("/api/admin/features", new { figma = true }).ExpectAsync(HttpStatusCode.OK);
        }
    }
}

using System.Text.Json;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Mcp;

/// <summary>An assistant and the person's vault: making it, reaching their organisations from it, and moving out of it only after a warning.</summary>
public sealed partial class McpTests
{
    [Fact]
    public async Task An_assistant_opens_the_vault_reaches_the_organisation_and_moves_out_only_once_told_to()
    {
        var (admin, orgId, member) = await MemberAsync("Commenter");
        using var _a = admin;
        using var _m = member;
        await using var mcp = await ConnectAsync((await SignInAppAsync(member)).AccessToken);

        using var vault = JsonDocument.Parse(Text(await mcp.CallToolAsync("open_vault", new Dictionary<string, object?>())));
        var vaultId = vault.RootElement.GetProperty("id").GetGuid();
        Assert.True(vault.RootElement.GetProperty("isVault").GetBoolean());
        Assert.Contains("isVault", Text(await mcp.CallToolAsync("whoami", new Dictionary<string, object?>())), StringComparison.Ordinal);

        // The vault doesn't make paths need an orgId: they still mean the organisation.
        Assert.NotEqual(true, (await mcp.CallToolAsync("create_doc", new Dictionary<string, object?> { ["orgId"] = orgId, ["title"] = "Roadmap", ["content"] = "zebra launch" })).IsError);
        Assert.Contains("Roadmap", Text(await mcp.CallToolAsync("glob_docs", new Dictionary<string, object?> { ["pattern"] = "**" })), StringComparison.Ordinal);

        // A task in the organisation is in reach from the vault, when asked.
        using var kanban = JsonDocument.Parse(Text(await mcp.CallToolAsync("create_kanban", new Dictionary<string, object?> { ["orgId"] = orgId, ["title"] = "Launch", ["keyPrefix"] = "LCH" })));
        Assert.NotEqual(true, (await mcp.CallToolAsync("create_task", new Dictionary<string, object?>
        {
            ["kanbanId"] = kanban.RootElement.GetProperty("id").GetGuid(), ["task"] = new Dictionary<string, object?> { ["title"] = "Print posters" },
        })).IsError);
        var own = Text(await mcp.CallToolAsync("list_tasks", new Dictionary<string, object?> { ["orgId"] = vaultId, ["assignee"] = "anyone" }));
        Assert.DoesNotContain("LCH-1", own, StringComparison.Ordinal);
        var reached = Text(await mcp.CallToolAsync("list_tasks", new Dictionary<string, object?> { ["orgId"] = vaultId, ["assignee"] = "anyone", ["reach"] = true }));
        Assert.Contains("LCH-1", reached, StringComparison.Ordinal);
        Assert.Contains("Roadmap", Text(await mcp.CallToolAsync("search_docs", new Dictionary<string, object?> { ["orgId"] = vaultId, ["query"] = "zebra" })), StringComparison.Ordinal);

        using var draft = JsonDocument.Parse(Text(await mcp.CallToolAsync("create_doc", new Dictionary<string, object?> { ["orgId"] = vaultId, ["title"] = "Idea", ["content"] = "See [[Roadmap]]" })));
        var draftId = draft.RootElement.GetProperty("id").GetGuid();

        // Without acknowledged it only warns.
        using var warned = JsonDocument.Parse(Text(await mcp.CallToolAsync("move_doc_to_organization", new Dictionary<string, object?> { ["docId"] = draftId, ["organizationId"] = orgId })));
        Assert.False(warned.RootElement.GetProperty("moved").GetBoolean());
        Assert.Contains(warned.RootElement.GetProperty("warnings").EnumerateArray(), w => w.GetProperty("kind").GetString() == "permanent");
        using (var still = JsonDocument.Parse(Text(await mcp.CallToolAsync("read_doc", new Dictionary<string, object?> { ["docId"] = draftId }))))
        {
            Assert.Equal(vaultId, still.RootElement.GetProperty("organizationId").GetGuid());
        }

        using var moved = JsonDocument.Parse(Text(await mcp.CallToolAsync("move_doc_to_organization", new Dictionary<string, object?>
        {
            ["docId"] = draftId, ["organizationId"] = orgId, ["acknowledged"] = true,
        })));
        Assert.True(moved.RootElement.GetProperty("moved").GetBoolean());
        Assert.Equal(orgId, moved.RootElement.GetProperty("organizationId").GetGuid());

        // Nothing goes back.
        Assert.True((await mcp.CallToolAsync("move_doc_to_organization", new Dictionary<string, object?> { ["docId"] = draftId, ["organizationId"] = vaultId })).IsError);
    }
}

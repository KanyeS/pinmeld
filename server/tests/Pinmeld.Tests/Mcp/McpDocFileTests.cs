using System.Text.Json;
using Pinmeld.Tests.Features;
using Pinmeld.Tests.Infrastructure;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Pinmeld.Tests.Mcp;

/// <summary>Docs as an assistant works with files in a repo: by path, with globs, grep, line ranges, resources and a CLAUDE doc.</summary>
public sealed partial class McpTests
{
    /// <summary>A commenter in a new organisation with a product, and docs in General and in the product.</summary>
    private async Task<(HttpClient Admin, Guid OrgId, HttpClient Member, string Product, McpClient Mcp)> DocTreeAsync()
    {
        var (admin, orgId, member) = await MemberAsync("Commenter");
        var product = await Scenario.CreateProjectAsync(admin, orgId, $"Checkout {Guid.NewGuid():N}"[..14]);
        using (var me = await member.GetAsync(new Uri("/api/me", UriKind.Relative)))
        {
            await Scenario.GrantAsync(admin, product.Id, (await me.ReadAsync<MeDto>()).Id, "Commenter");
        }

        var mcp = await ConnectAsync((await SignInAppAsync(member)).AccessToken);
        async Task Create(string title, string? folder, string content, Guid? productId = null) =>
            Assert.NotEqual(true, (await mcp.CallToolAsync("create_doc", new Dictionary<string, object?>
            {
                ["orgId"] = orgId, ["title"] = title, ["folder"] = folder, ["content"] = content, ["productId"] = productId,
            })).IsError);
        await Create("Flow", "Specs", "# Flow\n\nStep one\nPay with card\nStep three");
        await Create("Refunds", "Specs/Payments", "Refunds take 5 days.\nCARD refunds are instant.");
        await Create("Notes", null, "Nothing here");
        await Create("Flow", "Specs", "# Product flow\n\nPay by card in the product", product.Id);
        return (admin, orgId, member, product.Name, mcp);
    }

    [Fact]
    public async Task Docs_are_found_by_glob_and_grep_like_files()
    {
        var (admin, _, member, product, mcp) = await DocTreeAsync();
        await using var client = mcp;

        var glob = Text(await mcp.CallToolAsync("glob_docs", new Dictionary<string, object?> { ["pattern"] = "Specs/**" }));
        Assert.Contains("Specs/Flow\tGeneral", glob, StringComparison.Ordinal);
        Assert.Contains("Specs/Payments/Refunds\tGeneral", glob, StringComparison.Ordinal);
        Assert.Contains($"Specs/Flow\t{product}", glob, StringComparison.Ordinal);
        Assert.DoesNotContain("Notes", glob, StringComparison.Ordinal);

        // * stays in its folder; a folder alone finds what's in it.
        var shallow = Text(await mcp.CallToolAsync("glob_docs", new Dictionary<string, object?> { ["pattern"] = "Specs/*", ["space"] = "general" }));
        Assert.Contains("Specs/Flow", shallow, StringComparison.Ordinal);
        Assert.DoesNotContain("Refunds", shallow, StringComparison.Ordinal);
        Assert.Contains("Refunds", Text(await mcp.CallToolAsync("glob_docs", new Dictionary<string, object?> { ["pattern"] = "specs/payments" })), StringComparison.Ordinal);

        var grep = Text(await mcp.CallToolAsync("grep_docs", new Dictionary<string, object?> { ["pattern"] = "card", ["ignoreCase"] = true, ["context"] = 1 }));
        Assert.Contains("Specs/Flow\n3- Step one\n4: Pay with card\n5- Step three", grep, StringComparison.Ordinal);
        Assert.Contains("Specs/Payments/Refunds\n1- Refunds take 5 days.\n2: CARD refunds are instant.", grep, StringComparison.Ordinal);
        Assert.Contains($"Specs/Flow  (space: {product})\n2- \n3: Pay by card in the product", grep, StringComparison.Ordinal);
        Assert.Contains("3 matching lines in 3 docs.", grep, StringComparison.Ordinal);

        // Case counts by default; a regex, a folder, the docs alone.
        var docs = Text(await mcp.CallToolAsync("grep_docs", new Dictionary<string, object?> { ["pattern"] = "^Step (one|three)$", ["path"] = "Specs", ["output"] = "docs" }));
        Assert.Equal("Specs/Flow\n\n1 docs match.", docs);
        var bad = await mcp.CallToolAsync("grep_docs", new Dictionary<string, object?> { ["pattern"] = "(unclosed" });
        Assert.True(bad.IsError);
        Assert.Contains("literal: true", Text(bad), StringComparison.Ordinal);
        Assert.StartsWith("No matches in 4 docs.", Text(await mcp.CallToolAsync("grep_docs", new Dictionary<string, object?> { ["pattern"] = "(unclosed", ["literal"] = true })), StringComparison.Ordinal);
        admin.Dispose();
        member.Dispose();
    }

    [Fact]
    public async Task Docs_are_read_and_edited_by_path_and_line_range()
    {
        var (admin, _, member, product, mcp) = await DocTreeAsync();
        await using var client = mcp;

        // The same path in two spaces: which one has to be said.
        var ambiguous = await mcp.CallToolAsync("read_doc", new Dictionary<string, object?> { ["path"] = "Specs/Flow" });
        Assert.True(ambiguous.IsError);
        Assert.Contains("more than one doc", Text(ambiguous), StringComparison.Ordinal);

        using (var general = JsonDocument.Parse(Text(await mcp.CallToolAsync("read_doc", new Dictionary<string, object?> { ["path"] = "Specs/Flow.md", ["space"] = "general" }))))
        {
            Assert.Equal("# Flow\n\nStep one\nPay with card\nStep three", general.RootElement.GetProperty("markdown").GetString());
            Assert.Equal("Specs/Flow", general.RootElement.GetProperty("path").GetString());
            Assert.False(general.RootElement.TryGetProperty("lines", out _));
        }

        // A space's name leading the path; a range of lines.
        using (var inProduct = JsonDocument.Parse(Text(await mcp.CallToolAsync("read_doc", new Dictionary<string, object?> { ["path"] = $"{product}/Specs/Flow", ["offset"] = 3, ["limit"] = 1 }))))
        {
            Assert.Equal("Pay by card in the product", inProduct.RootElement.GetProperty("markdown").GetString());
            Assert.Equal(product, inProduct.RootElement.GetProperty("space").GetString());
            Assert.Equal(3, inProduct.RootElement.GetProperty("lines").GetProperty("from").GetInt32());
            Assert.Equal(3, inProduct.RootElement.GetProperty("lines").GetProperty("total").GetInt32());
        }

        // A unique title alone.
        Assert.Contains("CARD refunds", Text(await mcp.CallToolAsync("read_doc", new Dictionary<string, object?> { ["path"] = "Refunds" })), StringComparison.Ordinal);
        Assert.Contains("no doc at", Text(await mcp.CallToolAsync("read_doc", new Dictionary<string, object?> { ["path"] = "Specs/Nope" })), StringComparison.Ordinal);

        // Several edits at once, in order, all or none.
        var args = new Dictionary<string, object?>
        {
            ["path"] = "Specs/Payments/Refunds",
            ["edits"] = new[] { new { find = "5 days", text = "3 days" }, new { find = "missing", text = "x" } },
        };
        var refused = await mcp.CallToolAsync("edit_doc", args);
        Assert.True(refused.IsError);
        Assert.Contains("Edit 2 of 2", Text(refused), StringComparison.Ordinal);
        args["edits"] = new[] { new { find = "5 days", text = "3 days" }, new { find = "3 days.", text = "3 working days." } };
        Assert.Contains("Saved.", Text(await mcp.CallToolAsync("edit_doc", args)), StringComparison.Ordinal);
        using var edited = JsonDocument.Parse(Text(await mcp.CallToolAsync("read_doc", new Dictionary<string, object?> { ["path"] = "Specs/Payments/Refunds" })));
        Assert.Equal("Refunds take 3 working days.\nCARD refunds are instant.", edited.RootElement.GetProperty("markdown").GetString());
        admin.Dispose();
        member.Dispose();
    }

    [Fact]
    public async Task Docs_are_resources_the_person_can_attach()
    {
        var (admin, _, member, product, mcp) = await DocTreeAsync();
        await using var client = mcp;

        var resources = await mcp.ListResourcesAsync();
        var flow = Assert.Single(resources, r => r.Name == "Specs/Flow" && r.Description!.Contains("General", StringComparison.Ordinal));
        Assert.Matches("^pinmeld://org-[a-z0-9]+/general/Specs/Flow\\.md$", flow.Uri);
        Assert.Equal("text/markdown", flow.MimeType);
        var refunds = Assert.Single(resources, r => r.Name == "Specs/Payments/Refunds");
        Assert.Single(resources, r => r.Name == "Specs/Flow" && r.Uri.Contains("/" + product.ToLowerInvariant().Replace(' ', '-') + "/", StringComparison.Ordinal));

        var read = await mcp.ReadResourceAsync(refunds.Uri);
        Assert.Equal("Refunds take 5 days.\nCARD refunds are instant.", Assert.IsType<TextResourceContents>(Assert.Single(read.Contents)).Text);
        await Assert.ThrowsAnyAsync<Exception>(() => mcp.ReadResourceAsync(flow.Uri.Replace("Flow", "Nope", StringComparison.Ordinal)).AsTask());

        // Someone outside the organisation sees none of it.
        var (otherAdmin, _, outsider) = await MemberAsync("Owner");
        await using var asOutsider = await ConnectAsync((await SignInAppAsync(outsider)).AccessToken);
        Assert.DoesNotContain(await asOutsider.ListResourcesAsync(), r => r.Name == "Specs/Payments/Refunds");
        await Assert.ThrowsAnyAsync<Exception>(() => asOutsider.ReadResourceAsync(refunds.Uri).AsTask());
        admin.Dispose();
        member.Dispose();
        otherAdmin.Dispose();
        outsider.Dispose();
    }

    [Fact]
    public async Task A_CLAUDE_doc_is_in_the_instructions_of_the_people_who_can_see_it()
    {
        var (admin, orgId, member) = await MemberAsync("Commenter");
        await using (var mcp = await ConnectAsync((await SignInAppAsync(member)).AccessToken))
        {
            Assert.DoesNotContain("Your team's instructions", mcp.ServerInstructions, StringComparison.Ordinal);
            Assert.NotEqual(true, (await mcp.CallToolAsync("create_doc", new Dictionary<string, object?>
            {
                ["orgId"] = orgId, ["title"] = "CLAUDE", ["content"] = "Write in British English. Keep specs under Specs/.",
            })).IsError);
        }

        await using var again = await ConnectAsync((await SignInAppAsync(member)).AccessToken);
        Assert.Contains("# Your team's instructions", again.ServerInstructions, StringComparison.Ordinal);
        Assert.Contains("## General space: \"CLAUDE\"\n\nWrite in British English. Keep specs under Specs/.", again.ServerInstructions, StringComparison.Ordinal);

        // Not for anyone else.
        var (otherAdmin, _, outsider) = await MemberAsync("Owner");
        await using var asOutsider = await ConnectAsync((await SignInAppAsync(outsider)).AccessToken);
        Assert.DoesNotContain("British English", asOutsider.ServerInstructions, StringComparison.Ordinal);
        admin.Dispose();
        member.Dispose();
        otherAdmin.Dispose();
        outsider.Dispose();
    }
}

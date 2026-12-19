using System.ComponentModel;
using System.Reflection;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;
using Pinmeld.Domain.Authorization;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Tests.Architecture;

/// <summary>
/// Rules about how the server is put together that the compiler can't check, read from its own assemblies. Each says what to
/// do when it fails. They check that something is declared, not that it works: that's what the other tests are for.
/// </summary>
public sealed partial class ArchitectureTests
{
    private static readonly Assembly Domain = typeof(Role).Assembly;
    private static readonly Assembly Infrastructure = typeof(PinmeldDbContext).Assembly;
    private static readonly Assembly Api = typeof(Program).Assembly;

    private static string[] References(Assembly assembly) => [.. assembly.GetReferencedAssemblies().Select(a => a.Name!)];

    [Fact]
    public void The_domain_depends_on_nothing_but_the_base_library()
    {
        var others = References(Domain).Where(name => !name.StartsWith("System.", StringComparison.Ordinal)).ToList();
        Assert.True(others.Count == 0,
            "Pinmeld.Domain holds the rules and knows nothing of databases or the web. Move what needs these to Infrastructure or Api: " + string.Join(", ", others));
    }

    [Fact]
    public void Infrastructure_does_not_depend_on_the_api() =>
        Assert.DoesNotContain(Api.GetName().Name, References(Infrastructure));

    [Fact]
    public void Every_AI_tool_says_what_it_does_and_whether_it_only_reads()
    {
        var tools = Api.GetTypes().Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() is not null)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            .Select(m => (Method: m, Tool: m.GetCustomAttribute<McpServerToolAttribute>()))
            .Where(x => x.Tool is not null).ToList();
        Assert.True(tools.Count > 40, $"Only {tools.Count} tools found: is this still looking in the right place?");

        var problems = new List<string>();
        foreach (var (method, tool) in tools)
        {
            var name = tool!.Name ?? method.Name;
            // Only what the attribute says counts: left out, assistants assume the worst (it destroys things, anywhere).
            var said = method.GetCustomAttributesData().Single(a => a.AttributeType == typeof(McpServerToolAttribute)).NamedArguments.Select(a => a.MemberName).ToHashSet();
            if (!ToolName().IsMatch(name))
            {
                problems.Add($"{name}: name it in snake_case");
            }

            if (string.IsNullOrWhiteSpace(method.GetCustomAttribute<DescriptionAttribute>()?.Description))
            {
                problems.Add($"{name}: add a [Description] saying what it does");
            }

            if (!said.Contains(nameof(tool.ReadOnly)) && !said.Contains(nameof(tool.OpenWorld)) && !said.Contains(nameof(tool.Destructive)))
            {
                problems.Add($"{name}: say ReadOnly = true if it only looks; else OpenWorld (does it reach outside Pinmeld?) and, if it deletes, Destructive = true");
            }

            if (LooksReadOnly().IsMatch(name) != tool.ReadOnly)
            {
                problems.Add($"{name}: its name and ReadOnly = {tool.ReadOnly} don't agree");
            }
        }

        problems.AddRange(tools.GroupBy(x => x.Tool!.Name).Where(g => g.Count() > 1).Select(g => $"{g.Key}: there are {g.Count()} tools with this name"));
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [GeneratedRegex("^[a-z]+(_[a-z]+)*$")]
    private static partial Regex ToolName();

    /// <summary>Names that say a tool only looks. Making an upload address (<c>get_…_upload_url</c>) changes something.</summary>
    [GeneratedRegex("^(whoami|(list|read|search|grep|glob)_.+|get_(?!.*upload_url$).+|doc_(history|syntax)|recent_activity|page_designs)$")]
    private static partial Regex LooksReadOnly();
}

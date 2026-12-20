using Pinmeld.Api.Hosting;

namespace Pinmeld.Tests.Api;

public sealed class EmbeddedTextTests
{
    [Fact]
    public void Values_go_in_as_they_are()
    {
        // A value that looks like a placeholder isn't filled in again, and a doc's own {{ … }} is left alone.
        Assert.Equal("${b} and 2, {{ a }}", EmbeddedText.Fill("${a} and ${b}, {{ a }}", ("a", "${b}"), ("b", "2")));
    }

    [Fact]
    public void A_name_only_one_side_knows_is_an_error()
    {
        Assert.Throws<InvalidOperationException>(() => EmbeddedText.Fill("${a}"));
        Assert.Throws<InvalidOperationException>(() => EmbeddedText.Fill("a", ("a", "1")));
        Assert.Throws<InvalidOperationException>(() => EmbeddedText.Read("Pinmeld.Api.Nothing.md"));
    }

    [Fact]
    public void AI_tools_get_the_servers_instructions() =>
        Assert.StartsWith("Pinmeld is a team's comments on live web pages", Pinmeld.Api.Features.Mcp.PinmeldTools.Instructions, StringComparison.Ordinal);
}

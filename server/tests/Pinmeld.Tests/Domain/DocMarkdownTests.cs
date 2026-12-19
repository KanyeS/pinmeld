using Pinmeld.Domain.Docs;

namespace Pinmeld.Tests.Domain;

public sealed class DocMarkdownTests
{
    [Fact]
    public void Links_follow_obsidian_syntax()
    {
        var (links, _) = DocMarkdown.Extract("See [[Roadmap]], [[Research/Interviews|the interviews]], [[Launch plan#Risks]] and ![[Diagram]].");

        Assert.Equal(["Roadmap", "Research/Interviews", "Launch plan", "Diagram"], links.Select(l => l.Target));
        Assert.Equal("the interviews", links[1].Alias);
        Assert.Equal("research/interviews", links[1].Key);
        Assert.Equal("Risks", links[2].Heading);
        Assert.True(links[3].Embed);
    }

    [Fact]
    public void Figma_frames_are_not_doc_links()
    {
        var (links, _) = DocMarkdown.Extract("![[figma:AbCdEf1234567890/1:2]] [[figma:AbCdEf1234567890/12-34|Cart]] [[figma:nope/1:2]] `![[figma:AbCdEf1234567890/9:9]]`");

        Assert.Equal(2, links.Count);
        Assert.All(links, l => Assert.Null(l.Target));
        Assert.Equal(("AbCdEf1234567890", "12:34", "Cart", false), (links[1].FigmaFileKey, links[1].FigmaNodeId, links[1].Alias, links[1].Embed));
        Assert.Equal([("AbCdEf1234567890", "1:2")], DocMarkdown.FigmaFrames("![[figma:AbCdEf1234567890/1:2]] [[figma:AbCdEf1234567890/1:3]]"));
    }

    [Fact]
    public void Comment_links_carry_the_comment_id()
    {
        var id = Guid.NewGuid();
        var link = Assert.Single(DocMarkdown.Links($"As discussed in [[comment:{id}]]"));
        Assert.Equal(id, link.CommentId);
        Assert.Null(link.Target);

        Assert.Empty(DocMarkdown.Links("[[comment:not-a-guid]]"));
    }

    [Fact]
    public void Code_is_not_parsed()
    {
        const string Markdown = "Before [[Real]]\n```\n[[Not a link]] #nottag\n```\nInline `[[No]] #no` and #yes";
        var (links, tags) = DocMarkdown.Extract(Markdown);

        Assert.Equal(["Real"], links.Select(l => l.Target));
        Assert.Equal(["yes"], tags);
    }

    [Theory]
    [InlineData("#idea and #Project/Alpha", new[] { "idea", "project/alpha" })]
    [InlineData("# Heading\n## Another", new string[0])]
    [InlineData("issue #123 page#anchor https://x.test/#frag", new string[0])]
    [InlineData("#2024-review", new[] { "2024-review" })]
    [InlineData("[[Doc#Heading]] #real", new[] { "real" })]
    public void Tags(string markdown, string[] expected)
    {
        Assert.Equal(expected, DocMarkdown.Extract(markdown).Tags);
    }

    [Theory]
    [InlineData("  Roadmap  ", "Roadmap", null)]
    [InlineData("", null, "A title is required.")]
    [InlineData("a/b", null, "Titles can't contain [ ] | # / \\ or ^.")]
    [InlineData("x[y]", null, "Titles can't contain [ ] | # / \\ or ^.")]
    public void Titles_are_checked(string input, string? expected, string? error)
    {
        Assert.Equal(expected, DocPaths.NormalizeTitle(input, out var actualError));
        Assert.Equal(error, actualError);
    }

    [Fact]
    public void Folders_are_normalised()
    {
        Assert.Equal("Research/Interviews", DocPaths.NormalizeFolder(" Research / Interviews/ ", out _));
        Assert.Equal("", DocPaths.NormalizeFolder("  ", out _));
        Assert.Null(DocPaths.NormalizeFolder("a/../b", out _));
        Assert.True(DocPaths.IsWithin("Research/Interviews", "research"));
        Assert.False(DocPaths.IsWithin("Researchers", "Research"));
    }

    [Fact]
    public void Charts_are_not_links_to_docs()
    {
        var id = Guid.NewGuid();
        var (links, _) = DocMarkdown.Extract($"![[metric:Signups@30d]] ![[snapshot:{id}|frozen]] [[Roadmap]] `![[snapshot:{Guid.NewGuid()}]]`");
        Assert.Equal("Roadmap", Assert.Single(links).Target);
        Assert.Equal([id], DocMarkdown.SnapshotIds($"![[snapshot:{id}]] again ![[snapshot:{id.ToString().ToUpperInvariant()}]] ![[snapshot:nope]]"));
    }

    [Fact]
    public void Videos_are_never_links_to_docs()
    {
        var links = DocMarkdown.Links("![[video:https://youtu.be/dQw4w9WgXcQ|Demo]] [[Video:https://example.com/a.mp4#t=5]] and [[Roadmap]]");
        Assert.Equal(["Roadmap"], links.Select(l => l.Target));
    }

    [Fact]
    public void Countdowns_are_never_links_to_docs()
    {
        var links = DocMarkdown.Links("![[countdown:2027-01-31 17:00|Launch]] [[Countdown:2027-01-31]] and [[Roadmap]]");
        Assert.Equal(["Roadmap"], links.Select(l => l.Target));
    }
}

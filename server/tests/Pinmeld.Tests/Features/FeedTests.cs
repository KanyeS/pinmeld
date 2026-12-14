using System.Net;
using System.Text;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.Docs;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

/// <summary>![[feed:…]] in docs: RSS and Atom read by the server as plain text, only from public addresses, for people in the organisation.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class FeedTests(PinmeldApiFactory factory)
{
    private static readonly Uri FeedUrl = new("https://example.com/blog/feed.xml");

    private static FeedResponse Parse(string xml) => FeedReader.Parse(Encoding.UTF8.GetBytes(xml), FeedUrl);

    [Fact]
    public void Rss_items_become_plain_text_with_web_links_only()
    {
        var feed = Parse("""
            <?xml version="1.0"?>
            <rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/">
              <channel>
                <title>Ship  log</title><link>https://example.com/blog/</link>
                <item>
                  <title>Release &amp; notes</title><link>/blog/release</link>
                  <pubDate>Mon, 14 Dec 2026 09:30:00 GMT</pubDate>
                  <description>&lt;p&gt;New &lt;b&gt;charts&lt;/b&gt;&lt;script&gt;alert(1)&lt;/script&gt; &amp;amp; feeds.&lt;/p&gt;</description>
                </item>
                <item>
                  <title>Sneaky</title><link>javascript:alert(1)</link><guid isPermaLink="false">abc</guid>
                  <pubDate>Fri, 11 Dec 2026 08:00:00 EST</pubDate>
                </item>
                <item><title>By guid</title><guid>https://example.com/p/3</guid><pubDate>not a date</pubDate></item>
              </channel>
            </rss>
            """);
        Assert.Equal(("Ship log", "https://example.com/blog/"), (feed.Title, feed.Link));
        Assert.Equal(3, feed.Items.Count);
        var first = feed.Items[0];
        Assert.Equal(("Release & notes", "https://example.com/blog/release", "New charts & feeds."), (first.Title, first.Link, first.Summary));
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero), first.Published);
        Assert.Equal((null, new DateTimeOffset(2026, 12, 11, 13, 0, 0, TimeSpan.Zero)), (feed.Items[1].Link, feed.Items[1].Published));
        Assert.Equal(("https://example.com/p/3", null), (feed.Items[2].Link, feed.Items[2].Published));
    }

    [Fact]
    public void Atom_and_rss_1_feeds_are_read_too()
    {
        var atom = Parse("""
            <feed xmlns="http://www.w3.org/2005/Atom">
              <title>Atom blog</title>
              <link rel="self" href="https://example.com/atom.xml"/><link href="https://example.com/"/>
              <entry>
                <title type="html">&lt;em&gt;Hello&lt;/em&gt;</title>
                <link rel="alternate" href="posts/hello"/>
                <updated>2026-12-01T10:00:00+01:00</updated>
                <summary>First post.</summary>
              </entry>
            </feed>
            """);
        Assert.Equal(("Atom blog", "https://example.com/"), (atom.Title, atom.Link));
        Assert.Equal(("Hello", "https://example.com/blog/posts/hello", "First post."), (atom.Items[0].Title, atom.Items[0].Link, atom.Items[0].Summary));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), atom.Items[0].Published);

        var rdf = Parse("""
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#" xmlns="http://purl.org/rss/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/">
              <channel><title>Old school</title><link>https://example.org/</link></channel>
              <item><title>One</title><link>https://example.org/1</link><dc:date>2026-11-30T12:00:00Z</dc:date></item>
            </rdf:RDF>
            """);
        Assert.Equal(("Old school", "One", "https://example.org/1"), (rdf.Title, rdf.Items[0].Title, rdf.Items[0].Link));
    }

    [Fact]
    public void Entities_and_dtds_are_never_expanded()
    {
        // A "billion laughs" feed: the DTD is ignored, so its entities are unknown and the document doesn't parse.
        const string bomb = """
            <?xml version="1.0"?>
            <!DOCTYPE rss [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">]>
            <rss version="2.0"><channel><title>&b;</title></channel></rss>
            """;
        Assert.Throws<FeedException>(() => Parse(bomb));
        Assert.Throws<FeedException>(() => Parse("<html><body>Not a feed</body></html>"));
        Assert.Throws<FeedException>(() => Parse("{\"not\": \"xml\"}"));
    }

    [Fact]
    public void A_page_that_names_its_feed_leads_to_it()
    {
        var page = new Uri("https://example.com/blog/");
        Assert.Equal(new Uri("https://example.com/blog/rss.xml"), FeedReader.DiscoverFeed(
            """<html><head><link rel="stylesheet" href="a.css"><link rel="alternate" type="application/rss+xml" href="rss.xml"></head></html>""", page));
        Assert.Null(FeedReader.DiscoverFeed("""<link rel="alternate" type="application/rss+xml" href="javascript:alert(1)">""", page));
        Assert.Null(FeedReader.DiscoverFeed("<html><head><title>No feed</title></head></html>", page));
    }

    [Fact]
    public void Feed_links_are_never_links_to_docs()
    {
        var links = DocMarkdown.Links("![[feed:https://example.com/feed.xml@5]] and [[Roadmap]]");
        Assert.Equal(["Roadmap"], links.Select(l => l.Target));
    }

    [Fact]
    public async Task Feeds_are_for_people_in_the_organisation_and_only_from_public_addresses()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var other = await Scenario.CreateOrganizationAsync(admin);
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        var (outsider, _) = await Scenario.AddMemberAsync(factory, admin, other.Id, "Viewer");
        using (viewer)
        using (outsider)
        {
            Uri Feed(string url) => new($"/api/orgs/{org.Id}/feed?url={Uri.EscapeDataString(url)}", UriKind.Relative);
            await outsider.GetAsync(Feed("https://example.com/feed.xml")).ExpectAsync(HttpStatusCode.NotFound); // another organisation isn't even there
            await viewer.GetAsync(Feed("file:///etc/passwd")).ExpectAsync(HttpStatusCode.BadRequest);
            await viewer.GetAsync(Feed("ftp://example.com/feed.xml")).ExpectAsync(HttpStatusCode.BadRequest);
            await viewer.GetAsync(Feed("http://127.0.0.1:1/feed.xml")).ExpectAsync(HttpStatusCode.BadGateway);
            await viewer.GetAsync(Feed("http://169.254.169.254/latest/meta-data/")).ExpectAsync(HttpStatusCode.BadGateway);
        }
    }
}

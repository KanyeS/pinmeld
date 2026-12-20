using System.Text;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Api.Features.Sites;
using Pinmeld.Domain.Docs;

namespace Pinmeld.Tests.Features;

/// <summary>HTML and markdown from outside are read the way a browser reads them, whatever is in them.</summary>
public class HtmlReadingTests
{
    private const string Slug = "0123456789abcdef0123456789abcdef";
    private static readonly Uri Page = new("https://example.com/blog/post");

    /* ---- Link previews and feeds ---- */

    [Fact]
    public void A_preview_ignores_tags_in_comments_and_scripts()
    {
        var preview = LinkPreviewer.Parse(
            "<!-- <title>Old</title><meta property='og:image' content='/old.png'> --><script>var t = \"<title>Script</title>\";</script>"
            + "<title>Real &amp; current</title><meta content='a > b' name=description>", Page);
        Assert.Equal(("Real & current", "a > b", null), (preview.Title, preview.Description, preview.Image));
    }

    [Fact]
    public void A_preview_decodes_entities_once() =>
        Assert.Equal("Write &lt; for <", LinkPreviewer.Parse("<title>Write &amp;lt; for &lt;</title>", Page).Title);

    [Fact]
    public void A_feed_link_in_a_comment_is_not_the_pages_feed() =>
        Assert.Equal(new Uri("https://example.com/new.xml"), FeedReader.DiscoverFeed(
            "<!-- <link rel=alternate type=application/rss+xml href=/old.xml> --><link title='a > b' rel=alternate type=application/rss+xml href=/new.xml>", Page));

    [Theory]
    [InlineData("<p title='a > b'>One</p><p>Two &amp; three</p>", "One Two & three")]
    [InlineData("<style>p { color: red }</style>Text<script>if (a < b) alert('</p>')</script>", "Text")]
    [InlineData("1 < 2 and 3 > 2", "1 < 2 and 3 > 2")]
    [InlineData("How the <script> tag works", "How the tag works")] // a title about HTML, not a script
    [InlineData("Before<!-- a > b -->after", "Beforeafter")]
    public void A_feeds_html_becomes_plain_text(string html, string expected) => Assert.Equal(expected, FeedReader.Text(html, 300));

    /* ---- Issue trackers ---- */

    [Theory]
    [InlineData("<div>Repro on <b>Edge</b> &amp; Firefox</div><div>Thanks</div>", "Repro on Edge & Firefox\nThanks")]
    [InlineData("One<br class=\"x\">Two<br/>Three", "One\nTwo\nThree")]
    [InlineData("<img alt=\"a > b\" src=x>After", "After")]
    [InlineData("<ul><li>a</li><li>b</li></ul><h2>c</h2>d", "a\nb\nc\nd")]
    public void A_trackers_html_becomes_plain_text_with_its_lines(string html, string expected) => Assert.Equal(expected, Trackers.TextFromHtml(html));

    [Theory]
    [InlineData("\u00010\u0002")]
    [InlineData("\u0001999999999999\u0002")]
    public void Control_characters_in_a_comment_are_only_text(string text) =>
        Assert.Contains("after", Trackers.HtmlFromText($"{text} after"), StringComparison.Ordinal);

    [Fact]
    public void Markdown_for_a_tracker_leaves_code_and_html_as_written()
    {
        var html = Trackers.HtmlFromText("`**not bold** https://a.example/x` <script>alert(1)</script> <img src=x onerror=alert(1)>");
        Assert.Contains("<code>**not bold** https://a.example/x</code>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[text](javascript:alert(1))")]
    [InlineData("[text](<JavaScript:alert(1)>)")]
    [InlineData("[text](&#106;avascript:alert(1))")]
    [InlineData("[text][r]\n\n[r]: javascript:alert(1)")]
    [InlineData("text <javascript:alert(1)>")]
    [InlineData("![text](data:image/svg+xml;base64,AAAA)")]
    [InlineData("[text](/relative)")]
    public void Markdown_for_a_tracker_only_links_to_web_addresses(string markdown)
    {
        var html = Trackers.HtmlFromText(markdown);
        Assert.Contains("text", html, StringComparison.Ordinal);
        Assert.DoesNotContain("href", html, StringComparison.Ordinal);
        Assert.DoesNotContain("src=", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_nested_too_deep_is_sent_as_plain_text()
    {
        var html = Trackers.HtmlFromText(new string('>', 5000) + " <b>deep</b>\nnext");
        Assert.Contains("&lt;b&gt;deep&lt;/b&gt;<br>next", html, StringComparison.Ordinal);
    }

    /* ---- Hosted sites ---- */

    private static string Shimmed(string html) =>
        Encoding.UTF8.GetString(SitePolicy.WithShim(Encoding.UTF8.GetBytes(html))).Replace(SitePolicy.StorageShim, "[shim]", StringComparison.Ordinal);

    [Theory]
    [InlineData("<!doctype html><html><head><title>x</title>", "<!doctype html><html><head>[shim]<title>x</title>")]
    [InlineData("<!doctype html>\r\n<!-- the <head> -->\r\n<HTML lang=en>\r\n<HEAD data-x='a>b'>\r\n<title>x</title>",
        "<!doctype html>\r\n<!-- the <head> -->\r\n<HTML lang=en>\r\n<HEAD data-x='a>b'>[shim]\r\n<title>x</title>")]
    [InlineData("<html><body>x", "<html>[shim]<body>x")]
    [InlineData("<!doctype html><title>x</title>", "<!doctype html>[shim]<title>x</title>")] // before the doctype, it would mean quirks mode
    [InlineData("\uFEFF<!doctype html><html><head>", "\uFEFF<!doctype html><html><head>[shim]")]
    [InlineData("<p>x</p><script>'<head>'</script>", "[shim]<p>x</p><script>'<head>'</script>")]
    [InlineData("just text", "[shim]just text")]
    [InlineData("", "[shim]")]
    public void The_storage_shim_runs_first_in_the_page(string html, string expected) => Assert.Equal(expected, Shimmed(html));

    [Theory]
    [InlineData("<a href=\"/x\">", "<a href=\"{0}x\">")]
    [InlineData("<A HREF = '/x' title=y>", "<A HREF = '{0}x' title=y>")]
    [InlineData("<img src=/x.png><form action=/>", "<img src={0}x.png><form action={0}>")]
    [InlineData("<video poster=\"/p.png\"\r\n  src=\"/v.mp4\"></video>", "<video poster=\"{0}p.png\"\r\n  src=\"{0}v.mp4\"></video>")]
    [InlineData("😀é\r\n<a title=\"😀 &amp; é\" href=\"/x\">😀</a><a href=\"/y\">", "😀é\r\n<a title=\"😀 &amp; é\" href=\"{0}x\">😀</a><a href=\"{0}y\">")]
    [InlineData("<script src=\"/a.js\">el.innerHTML = '<img src=\"/x.png\">'</script><a href=\"/y\">",
        "<script src=\"{0}a.js\">el.innerHTML = '<img src=\"{0}x.png\">'</script><a href=\"{0}y\">")] // pages that draw themselves
    public void Absolute_paths_point_at_the_sites_folder(string html, string expected) =>
        Assert.Equal(expected.Replace("{0}", HostedSite.PathOf(Slug), StringComparison.Ordinal), SitePolicy.Rewrite("index.html", html, Slug));

    [Theory]
    [InlineData("<a href=\"//cdn.example/x\">")]
    [InlineData("<a href=\"/\\evil.example\">")]
    [InlineData("<a href=\"x\" data-src=\"/x\">")]
    [InlineData("<p>Write src=\"/x\" for a path</p>")]
    [InlineData("<p title='use href=/x here'>")]
    [InlineData("<!-- <a href=\"/x\"> -->")]
    public void Everything_else_in_a_page_is_left_as_written(string html) => Assert.Null(SitePolicy.Rewrite("index.html", html, Slug));
}

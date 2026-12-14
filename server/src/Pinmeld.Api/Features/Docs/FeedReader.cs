using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Caching.Memory;
using Pinmeld.Api.Hosting;

namespace Pinmeld.Api.Features.Docs;

/// <summary>An RSS or Atom feed, as a doc shows it (<c>![[feed:…]]</c>).</summary>
/// <param name="Url">The feed's address, after redirects (and after finding it from a page that names it).</param>
/// <param name="Title">The feed's own name, if it gives one.</param>
/// <param name="Link">The site the feed is from, if it says.</param>
/// <param name="Items">The newest entries first, at most <see cref="FeedReader.MaxItems"/>.</param>
public sealed record FeedResponse(string Url, string? Title, string? Link, List<FeedItemResponse> Items);

/// <summary>One entry. Text is plain text, never HTML; links are only ever http or https.</summary>
public sealed record FeedItemResponse(string? Title, string? Link, DateTimeOffset? Published, string? Summary);

/// <summary>Why a feed can't be shown, in words for the doc's reader.</summary>
internal sealed class FeedException(string message) : Exception(message);

/// <summary>
/// Reads RSS (2.0 and 1.0) and Atom feeds for docs. Like <see cref="LinkPreviewer"/>, the server fetches on someone's
/// behalf, so it only connects to public addresses (<see cref="OutboundGuard"/>, redirects included). At most
/// <see cref="MaxBytes"/> are read, with no DTDs or outside entities; entries become plain text. Given a web page
/// instead of a feed, it follows the feed the page names (<c>&lt;link rel="alternate" type="application/rss+xml"&gt;</c>)
/// once. Feeds are kept for 15 minutes, failures for 2.
/// </summary>
internal sealed partial class FeedReader(IHttpClientFactory clients, IMemoryCache cache)
{
    public const string HttpClientName = "feeds";
    public const int MaxItems = 50;
    private const int MaxBytes = 5 * 1024 * 1024;
    private const int MaxSummary = 280;
    private const int MaxTitle = 300;
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan FailureCacheFor = TimeSpan.FromMinutes(2);

    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly XNamespace Rss1 = "http://purl.org/rss/1.0/";
    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Content = "http://purl.org/rss/1.0/modules/content/";

    public static void Configure(IServiceCollection services)
    {
        services.AddHttpClient(HttpClientName, c =>
            {
                c.Timeout = TimeSpan.FromSeconds(8);
                c.DefaultRequestHeaders.UserAgent.ParseAdd("Pinmeld-FeedReader/1.0");
                c.DefaultRequestHeaders.Accept.ParseAdd(
                    "application/rss+xml, application/atom+xml, application/rdf+xml;q=0.9, application/xml;q=0.9, text/xml;q=0.9, text/html;q=0.5, */*;q=0.1");
            })
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 3,
                AutomaticDecompression = DecompressionMethods.All,
                UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(4),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectCallback = OutboundGuard.ConnectPublicAsync,
            });
        services.AddSingleton<FeedReader>();
    }

    /// <summary>The feed at <paramref name="url"/>; throws <see cref="FeedException"/> when it can't be read.</summary>
    public async Task<FeedResponse> ReadAsync(Uri url, CancellationToken ct)
    {
        var key = $"feed:{url.AbsoluteUri}";
        if (cache.TryGetValue(key, out object? cached))
        {
            return cached as FeedResponse ?? throw new FeedException((string)cached!);
        }

        try
        {
            var feed = await FetchAsync(url, followPage: true, ct);
            cache.Set(key, feed, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = CacheFor, Size = 1 });
            return feed;
        }
        catch (FeedException e)
        {
            cache.Set(key, e.Message, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = FailureCacheFor, Size = 1 });
            throw;
        }
    }

    private async Task<FeedResponse> FetchAsync(Uri url, bool followPage, CancellationToken ct)
    {
        try
        {
            using var response = await clients.CreateClient(HttpClientName).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            var final = response.RequestMessage?.RequestUri ?? url;
            if (!response.IsSuccessStatusCode)
            {
                throw new FeedException($"{final.Host} answered {(int)response.StatusCode} {response.ReasonPhrase}.");
            }

            if (response.Content.Headers.ContentLength > MaxBytes)
            {
                throw new FeedException("The feed is too big to show (over 5 MB).");
            }

            var bytes = await ReadAllAsync(response, ct);
            var type = response.Content.Headers.ContentType?.MediaType;
            if (type is "text/html" or "application/xhtml+xml")
            {
                var html = Decode(bytes, response.Content.Headers.ContentType?.CharSet);
                if (followPage && DiscoverFeed(html, final) is { } found)
                {
                    return await FetchAsync(found, followPage: false, ct);
                }

                throw new FeedException("That address is a web page, not a feed, and the page doesn't name a feed.");
            }

            return Parse(bytes, final);
        }
        catch (HttpRequestException e)
        {
            throw new FeedException($"Couldn't reach {url.Host}: {e.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FeedException($"{url.Host} took too long to answer.");
        }
    }

    private static async Task<byte[]> ReadAllAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                throw new FeedException("The feed is too big to show (over 5 MB).");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static string Decode(byte[] bytes, string? charset)
    {
        try
        {
            return (string.IsNullOrEmpty(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim('"'))).GetString(bytes);
        }
        catch (ArgumentException)
        {
            return Encoding.UTF8.GetString(bytes);
        }
    }

    /// <summary>The feed a web page names in its head, made absolute against the page; null if it names none.</summary>
    internal static Uri? DiscoverFeed(string html, Uri page)
    {
        foreach (Match tag in LinkTag().Matches(html.Length > 512 * 1024 ? html[..(512 * 1024)] : html))
        {
            var attrs = Attributes(tag.Value);
            var rel = attrs.GetValueOrDefault("rel") ?? "";
            var type = attrs.GetValueOrDefault("type") ?? "";
            if (rel.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("alternate", StringComparer.OrdinalIgnoreCase)
                && type.Trim().ToLowerInvariant() is "application/rss+xml" or "application/atom+xml" or "application/rdf+xml"
                && WebAddress(page, attrs.GetValueOrDefault("href")) is { } href)
            {
                return new Uri(href);
            }
        }

        return null;
    }

    /// <summary>The feed in <paramref name="bytes"/>, read from <paramref name="url"/> (for relative links).</summary>
    internal static FeedResponse Parse(byte[] bytes, Uri url)
    {
        XDocument xml;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                MaxCharactersFromEntities = 0,
                MaxCharactersInDocument = MaxBytes * 2L,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            };
            using var stream = new MemoryStream(bytes);
            using var reader = XmlReader.Create(stream, settings);
            xml = XDocument.Load(reader, System.Xml.Linq.LoadOptions.None);
        }
        catch (XmlException)
        {
            throw new FeedException("That address isn't an RSS or Atom feed.");
        }

        var root = xml.Root!;
        if (root.Name == Atom + "feed")
        {
            return new FeedResponse(
                url.AbsoluteUri,
                Text(root.Element(Atom + "title")?.Value, MaxTitle),
                AtomLink(root, url),
                [.. root.Elements(Atom + "entry").Take(MaxItems).Select(e => new FeedItemResponse(
                    Text(e.Element(Atom + "title")?.Value, MaxTitle),
                    AtomLink(e, url),
                    Date(e.Element(Atom + "published")?.Value ?? e.Element(Atom + "updated")?.Value),
                    Text((e.Element(Atom + "summary") ?? e.Element(Atom + "content"))?.Value, MaxSummary)))]);
        }

        if (root.Name.LocalName == "rss" && root.Element("channel") is { } channel)
        {
            return new FeedResponse(
                url.AbsoluteUri,
                Text(channel.Element("title")?.Value, MaxTitle),
                WebAddress(url, channel.Element("link")?.Value),
                [.. channel.Elements("item").Take(MaxItems).Select(i => new FeedItemResponse(
                    Text(i.Element("title")?.Value, MaxTitle),
                    WebAddress(url, i.Element("link")?.Value)
                        ?? (i.Element("guid") is { } guid && (string?)guid.Attribute("isPermaLink") != "false" ? WebAddress(url, guid.Value) : null),
                    Date(i.Element("pubDate")?.Value ?? i.Element(Dc + "date")?.Value),
                    Text((i.Element("description") ?? i.Element(Content + "encoded"))?.Value, MaxSummary)))]);
        }

        if (root.Name == Rdf + "RDF")
        {
            var channel1 = root.Element(Rss1 + "channel");
            return new FeedResponse(
                url.AbsoluteUri,
                Text(channel1?.Element(Rss1 + "title")?.Value, MaxTitle),
                WebAddress(url, channel1?.Element(Rss1 + "link")?.Value),
                [.. root.Elements(Rss1 + "item").Take(MaxItems).Select(i => new FeedItemResponse(
                    Text(i.Element(Rss1 + "title")?.Value, MaxTitle),
                    WebAddress(url, i.Element(Rss1 + "link")?.Value),
                    Date(i.Element(Dc + "date")?.Value),
                    Text(i.Element(Rss1 + "description")?.Value, MaxSummary)))]);
        }

        throw new FeedException("That address isn't an RSS or Atom feed.");
    }

    /// <summary>An Atom element's page: its rel="alternate" link (the default rel), else its first link.</summary>
    private static string? AtomLink(XElement e, Uri url)
    {
        var links = e.Elements(Atom + "link").ToList();
        var page = links.FirstOrDefault(l => ((string?)l.Attribute("rel") ?? "alternate") == "alternate") ?? links.FirstOrDefault();
        return WebAddress(url, (string?)page?.Attribute("href"));
    }

    /// <summary>An absolute http or https address; anything else (javascript:, data:, nothing) is null.</summary>
    private static string? WebAddress(Uri baseUri, string? href) =>
        !string.IsNullOrWhiteSpace(href) && Uri.TryCreate(baseUri, WebUtility.HtmlDecode(href.Trim()), out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri.AbsoluteUri
            : null;

    /// <summary>Plain text from a feed's text, which is often HTML: tags dropped, entities decoded, spaces collapsed, cut to <paramref name="max"/>.</summary>
    internal static string? Text(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = ScriptOrStyle().Replace(value, " ");
        text = Tag().Replace(text, " ");
        text = Whitespace().Replace(WebUtility.HtmlDecode(text), " ").Trim();
        return text.Length == 0 ? null : text.Length > max ? text[..max].TrimEnd() + "…" : text;
    }

    /// <summary>RFC 822 dates (RSS, with zone names like GMT or EST) and ISO 8601 (Atom, Dublin Core); null if neither.</summary>
    internal static DateTimeOffset? Date(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = Whitespace().Replace(value.Trim(), " ");
        var zone = ZoneName().Match(text);
        if (zone.Success && Zones.TryGetValue(zone.Groups[1].Value.ToUpperInvariant(), out var offset))
        {
            text = text[..zone.Groups[1].Index] + offset;
        }

        text = DayName().Replace(text, ""); // "Mon, " is often wrong, and only ever repeats the date
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var date)
            ? date.ToUniversalTime()
            : null;
    }

    private static readonly Dictionary<string, string> Zones = new()
    {
        ["GMT"] = "+00:00", ["UT"] = "+00:00", ["UTC"] = "+00:00", ["Z"] = "+00:00",
        ["EST"] = "-05:00", ["EDT"] = "-04:00", ["CST"] = "-06:00", ["CDT"] = "-05:00",
        ["MST"] = "-07:00", ["MDT"] = "-06:00", ["PST"] = "-08:00", ["PDT"] = "-07:00",
    };

    private static Dictionary<string, string> Attributes(string tag)
    {
        var attrs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match a in Attribute().Matches(tag))
        {
            attrs.TryAdd(a.Groups["name"].Value, a.Groups["dq"].Success ? a.Groups["dq"].Value : a.Groups["sq"].Success ? a.Groups["sq"].Value : a.Groups["bare"].Value);
        }

        return attrs;
    }

    [GeneratedRegex("<link\\b[^>]*>", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LinkTag();

    [GeneratedRegex("""(?<name>[a-zA-Z:_-]+)\s*=\s*(?:"(?<dq>[^"]*)"|'(?<sq>[^']*)'|(?<bare>[^\s>]+))""", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Attribute();

    [GeneratedRegex("<(script|style)\\b[^>]*>.*?</\\1\\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ScriptOrStyle();

    [GeneratedRegex("<[^>]*>", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Tag();

    [GeneratedRegex("\\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex("\\s([A-Za-z]{1,3})$")]
    private static partial Regex ZoneName();

    [GeneratedRegex("^[A-Za-z]{3},\\s*")]
    private static partial Regex DayName();
}

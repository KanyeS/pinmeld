using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Features.SiteMaps;

/// <summary><c>Pinmeld:SiteMaps</c>.</summary>
public sealed class SiteMapOptions
{
    public const string SectionName = "Pinmeld:SiteMaps";

    /// <summary>A Google API key for PageSpeed Insights. Optional: without one, Google allows only a few audits a day.</summary>
    public string PageSpeedApiKey { get; set; } = "";

    /// <summary>
    /// The key the crawler service sends (<c>X-Pinmeld-Crawler-Key</c>): at least 32 characters. Usually left empty and
    /// made by the server, in <see cref="CrawlerKeyFile"/> (docker compose) or, in development, for the crawler it starts.
    /// Empty with neither: no crawler, so maps run only from the extension.
    /// </summary>
    public string CrawlerKey { get; set; } = "";

    /// <summary>
    /// A file the server keeps the crawler's key in, making it on first start: docker compose shares its folder with the
    /// crawler's container. Readable by the server's group only.
    /// </summary>
    public string CrawlerKeyFile { get; set; } = "";

    /// <summary>In development: start the crawler (client/apps/crawler/dist, once built) alongside the server.</summary>
    public bool DevCrawler { get; set; } = true;

    /// <summary>
    /// In development: more <c>host:port</c> pairs the crawler may visit though they're on this machine (a site you're
    /// building, like the practice site's <c>vite dev</c> at localhost:5180). They're yours, so they needn't publish a map's
    /// line in pinmeld.txt. Ignored unless the development crawler runs.
    /// </summary>
    public string DevCrawlerAllow { get; set; } = "";

    /// <summary>Whether the development crawler runs (set at startup, never from configuration).</summary>
    internal bool DevCrawlerRunning { get; set; }

    /// <summary>A site the development crawler may visit on this machine, which needn't be verified for server runs.</summary>
    internal bool IsDevSite(Uri start) =>
        DevCrawlerRunning && DevCrawlerAllow.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Contains(start.Authority, StringComparer.OrdinalIgnoreCase);

    public bool CrawlerEnabled => CrawlerKey.Length >= 32;
}

/// <summary>Lighthouse's category scores, 0 to 100.</summary>
public sealed record PageSpeedScores(int? Performance, int? Accessibility, int? BestPractices, int? Seo);

/// <summary>What Lighthouse measured in its own test load.</summary>
/// <param name="LcpMs">Largest Contentful Paint.</param>
/// <param name="Cls">Cumulative Layout Shift.</param>
/// <param name="TbtMs">Total Blocking Time (stands in for responsiveness in a test load).</param>
/// <param name="FcpMs">First Contentful Paint.</param>
/// <param name="SpeedIndexMs">Speed Index.</param>
public sealed record PageSpeedLab(double? LcpMs, double? Cls, double? TbtMs, double? FcpMs, double? SpeedIndexMs);

/// <summary>Real Chrome visitors' Core Web Vitals over the last 28 days (the 75th percentile).</summary>
/// <param name="Overall">FAST, AVERAGE or SLOW.</param>
public sealed record PageSpeedField(double? LcpMs, double? Cls, double? InpMs, string? Overall);

public sealed record PageSpeedResult(PageSpeedScores Scores, PageSpeedLab Lab, PageSpeedField? Field);

/// <summary>Thrown when Google can't audit the page, with its reason (the page isn't public, say).</summary>
public sealed class PageSpeedException(string message) : Exception(message);

public interface IPageSpeedClient
{
    /// <summary>Audits a public page with PageSpeed Insights (Google fetches it, not Pinmeld). Takes up to a minute.</summary>
    Task<PageSpeedResult> AuditAsync(string url, string strategy, CancellationToken ct);
}

internal sealed class PageSpeedClient(IHttpClientFactory http, IOptions<SiteMapOptions> options) : IPageSpeedClient
{
    public const string ClientName = "pagespeed";

    public async Task<PageSpeedResult> AuditAsync(string url, string strategy, CancellationToken ct)
    {
        var query = $"url={Uri.EscapeDataString(url)}&strategy={strategy}"
            + "&category=performance&category=accessibility&category=best-practices&category=seo"
            + (options.Value.PageSpeedApiKey.Length > 0 ? $"&key={Uri.EscapeDataString(options.Value.PageSpeedApiKey)}" : "");
        using var response = await http.CreateClient(ClientName)
            .GetAsync(new Uri($"https://www.googleapis.com/pagespeedonline/v5/runPagespeed?{query}"), ct);
        using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (!response.IsSuccessStatusCode)
        {
            var message = json.RootElement.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var m) ? m.GetString() : null;
            throw new PageSpeedException(message ?? $"PageSpeed Insights answered {(int)response.StatusCode}.");
        }

        return Parse(json.RootElement);
    }

    /// <summary>The scores and metrics in a PageSpeed Insights answer.</summary>
    internal static PageSpeedResult Parse(JsonElement root)
    {
        var lighthouse = root.GetProperty("lighthouseResult");
        int? Score(string category) =>
            lighthouse.TryGetProperty("categories", out var c) && c.TryGetProperty(category, out var cat) && cat.TryGetProperty("score", out var s)
                && s.ValueKind == JsonValueKind.Number
                ? (int)Math.Round(s.GetDouble() * 100)
                : null;
        double? Audit(string id) =>
            lighthouse.TryGetProperty("audits", out var a) && a.TryGetProperty(id, out var audit) && audit.TryGetProperty("numericValue", out var v)
                && v.ValueKind == JsonValueKind.Number
                ? Math.Round(v.GetDouble(), 4)
                : null;

        PageSpeedField? field = null;
        if (root.TryGetProperty("loadingExperience", out var experience) && experience.TryGetProperty("metrics", out var metrics))
        {
            double? Percentile(string id) =>
                metrics.TryGetProperty(id, out var metric) && metric.TryGetProperty("percentile", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null;
            var cls = Percentile("CUMULATIVE_LAYOUT_SHIFT_SCORE");
            field = new PageSpeedField(Percentile("LARGEST_CONTENTFUL_PAINT_MS"), cls is { } c ? c / 100 : null, Percentile("INTERACTION_TO_NEXT_PAINT"),
                experience.TryGetProperty("overall_category", out var overall) ? overall.GetString() : null);
        }

        return new PageSpeedResult(
            new PageSpeedScores(Score("performance"), Score("accessibility"), Score("best-practices"), Score("seo")),
            new PageSpeedLab(Audit("largest-contentful-paint"), Audit("cumulative-layout-shift"), Audit("total-blocking-time"), Audit("first-contentful-paint"),
                Audit("speed-index")),
            field);
    }
}

internal static class SiteMapSetup
{
    public static IServiceCollection AddPinmeldSiteMaps(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.Configure<SiteMapOptions>(configuration.GetSection(SiteMapOptions.SectionName));
        // The crawler's key, when it isn't set: from (or into) the shared file, or one of its own for the development crawler.
        var settings = configuration.GetSection(SiteMapOptions.SectionName).Get<SiteMapOptions>() ?? new SiteMapOptions();
        var startDevCrawler = settings.CrawlerKey.Length == 0 && settings.CrawlerKeyFile.Length == 0 && settings.DevCrawler && environment.IsDevelopment();
        var key = settings.CrawlerKey.Length > 0 ? null
            : settings.CrawlerKeyFile.Length > 0 ? CrawlerKeys.FromFile(settings.CrawlerKeyFile)
            : startDevCrawler ? CrawlerKeys.Make() : null;
        if (key is not null)
        {
            services.PostConfigure<SiteMapOptions>(o => o.CrawlerKey = key);
        }

        if (startDevCrawler)
        {
            services.PostConfigure<SiteMapOptions>(o => o.DevCrawlerRunning = true);
            services.AddHostedService<DevCrawler>();
        }

        // Lighthouse runs take a while: up to a minute is normal.
        services.AddHttpClient(PageSpeedClient.ClientName, c => c.Timeout = TimeSpan.FromSeconds(120));
        services.AddSingleton<IPageSpeedClient, PageSpeedClient>();
        services.AddScoped<Docs.IDocKind, SiteMapKind>();
        services.AddSingleton<SiteMapSecrets>();
        services.AddSingleton<SiteCrawlPass>();
        services.AddSingleton<SiteMapScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<SiteMapScheduler>());
        return services;
    }
}

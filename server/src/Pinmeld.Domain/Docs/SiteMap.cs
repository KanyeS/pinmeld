namespace Pinmeld.Domain.Docs;

/// <summary>
/// What a site map (a doc of kind <see cref="DocKinds.SiteMap"/>) keeps outside the doc: the site it maps. A site map is
/// the pages of a site that can be reached by following its links, found by the extension in the person's own browser
/// (so logged-in areas work and Pinmeld's server never fetches the site), kept as runs so they can be compared.
/// </summary>
public sealed class SiteMap
{
    public const int MaxUrlLength = 2000;

    /// <summary>The most runs kept per map; older ones are deleted when a new one starts.</summary>
    public const int KeepRuns = 10;

    public required Guid DocId { get; init; }

    public required Guid OrganizationId { get; init; }

    /// <summary>Where the latest run started; empty until the first run.</summary>
    public string StartUrl { get; set; } = "";

    /// <summary>The most route rules a map keeps.</summary>
    public const int MaxRouteRules = 100;

    /// <summary>
    /// People's rules for which parts of the site's addresses are slugs, as JSON: a list of <c>{ parent, group }</c>. With
    /// <c>group</c> true the pages under <c>parent</c> (<c>/c</c>) are one route (<c>/c/:slug</c>); with false each is its own,
    /// whatever was learned.
    /// </summary>
    public string RouteRules { get; set; } = "[]";

    /// <summary>
    /// Whether ticks on the map's checklists (see <see cref="SiteMapCheck"/>) are kept per run, so each run starts with
    /// nothing ticked, or kept until someone unticks them.
    /// </summary>
    public bool ChecksResetEachRun { get; set; } = true;

    /// <summary>
    /// Whether runs take a full-page screenshot of each page they read. Off unless someone turns it on: they're kept as
    /// files, and only the latest finished run's are kept (see <see cref="SiteMapPage.ScreenshotKey"/>).
    /// </summary>
    public bool TakeScreenshots { get; set; }

    /// <summary>The most selectors <see cref="ScreenshotHide"/> keeps, and the longest one.</summary>
    public const int MaxHideSelectors = 30;

    public const int MaxHideSelectorLength = 300;

    /// <summary>
    /// CSS selectors of things to hide from the map's screenshots (a site's own pop-ups), as a JSON list of strings,
    /// besides the cookie banners, chat bubbles and dialogs the crawl hides by itself.
    /// </summary>
    public string ScreenshotHide { get; set; } = "[]";

    /// <summary>The most selectors <see cref="DismissSelectors"/> keeps, and the longest one.</summary>
    public const int MaxDismissSelectors = 10;

    public const int MaxDismissSelectorLength = 300;

    /// <summary>
    /// CSS selectors of buttons that close a site's own pop-up (a consent box's Accept, a newsletter box's close), as a JSON
    /// list of strings. Before each page is read, the crawl clicks the first visible one of each it finds there. Most sites
    /// then remember the choice in a cookie, so the pop-up stays away for the rest of the crawl and isn't counted on every page.
    /// </summary>
    public string DismissSelectors { get; set; } = "[]";

    /* Runs on Pinmeld's server: the crawler service crawls in headless Chromium, by hand or on a schedule. */

    public const int MaxLoginFieldLength = 500;

    /// <summary>
    /// What the site must publish at <c>/.well-known/pinmeld.txt</c> before the server crawls it (as the line
    /// <c>pinmeld-site-map: {token}</c>), so Pinmeld can't be pointed at other people's sites. Made the first time it's asked for.
    /// Hosted sites (Pinmeld's own) don't need it.
    /// </summary>
    public string? VerifyToken { get; set; }

    /// <summary>Pinmeld's own address when someone last set up server runs, to tell a hosted site from another site.</summary>
    public string? ServerOrigin { get; set; }

    /// <summary>See <see cref="SiteMapSchedules"/>.</summary>
    public string Schedule { get; set; } = SiteMapSchedules.None;

    /// <summary>For weekly runs: the day, 0 (Sunday) to 6.</summary>
    public int ScheduleDay { get; set; }

    /// <summary>The time of day, in minutes from midnight in <see cref="ScheduleTimeZone"/>.</summary>
    public int ScheduleMinute { get; set; }

    /// <summary>An IANA time zone, like Australia/Sydney.</summary>
    public string ScheduleTimeZone { get; set; } = "UTC";

    public int ScheduleMaxPages { get; set; } = 200;

    /// <summary>Who set the schedule: scheduled runs are started as them.</summary>
    public Guid? ScheduledByUserId { get; set; }

    /// <summary>When the next scheduled run is queued; null without a schedule.</summary>
    public DateTime? NextRunAt { get; set; }

    /// <summary>See <see cref="SiteMapLoginKinds"/>.</summary>
    public string LoginKind { get; set; } = SiteMapLoginKinds.None;

    /// <summary>For a form login: the sign-in page, on the site.</summary>
    public string? LoginUrl { get; set; }

    public string? LoginUsername { get; set; }

    /// <summary>Encrypted with the server's Data Protection keys, like integrations' secrets.</summary>
    public string? LoginPassword { get; set; }

    /// <summary>A TOTP secret (base32) for sites that ask for a one-time code, encrypted.</summary>
    public string? LoginTotp { get; set; }

    /// <summary>For a header login: the header sent with every request to the site, and its value (encrypted).</summary>
    public string? LoginHeaderName { get; set; }

    public string? LoginHeaderValue { get; set; }
}

public static class SiteMapSchedules
{
    public const string None = "none";
    public const string Daily = "daily";
    public const string Weekly = "weekly";

    public static bool IsValid(string? value) => value is None or Daily or Weekly;
}

public static class SiteMapLoginKinds
{
    public const string None = "none";

    /// <summary>A test account: the crawler fills in the site's sign-in form first.</summary>
    public const string Form = "form";

    /// <summary>A header the site accepts as a sign-in (a test token), sent with every request to it.</summary>
    public const string Header = "header";

    public static bool IsValid(string? value) => value is None or Form or Header;
}

/// <summary>
/// One crawl of a site map's site: started, filled in batches of pages as the extension (or the server's crawler) visits
/// them, then finished.
/// </summary>
public sealed class SiteMapRun
{
    /// <summary>The most pages one run can hold: what "until it's done" stops at (about 40 MB of pages).</summary>
    public const int MaxPagesLimit = 2000;

    public const int MaxNoteLength = 500;

    public const int MaxSitemapUrls = 2000;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid DocId { get; init; }

    public required string StartUrl { get; init; }

    /// <summary>The page cap chosen for this run.</summary>
    public required int MaxPages { get; init; }

    /// <summary>See <see cref="SiteMapRunStatuses"/>.</summary>
    public string Status { get; set; } = SiteMapRunStatuses.Running;

    /// <summary>Whether the crawl stopped because it reached <see cref="MaxPages"/> with pages still to visit.</summary>
    public bool Capped { get; set; }

    public int PageCount { get; set; }

    /// <summary>Why it stopped or failed, in the extension's words.</summary>
    public string? Note { get; set; }

    /// <summary>The addresses the site's sitemap.xml lists, as a JSON list of strings, to compare with what links reach.</summary>
    public string SitemapUrls { get; set; } = "[]";

    /// <summary>The most learned groups a run keeps.</summary>
    public const int MaxGroups = 200;

    /// <summary>
    /// The routes whose next part the crawl learned is a slug, as a JSON list (<c>/c</c> for <c>/c/:slug</c>): applied to
    /// all the run's pages when it's read, including those sent before it was learned.
    /// </summary>
    public string Groups { get; set; } = "[]";

    public required Guid StartedByUserId { get; init; }

    public DateTime StartedAt { get; init; }

    public DateTime? FinishedAt { get; set; }

    /// <summary>Crawled by Pinmeld's server (its crawler service), not the extension.</summary>
    public bool OnServer { get; init; }

    /// <summary>When the crawler took it from the queue.</summary>
    public DateTime? ClaimedAt { get; set; }

    /// <summary>Someone asked a server run to stop: the crawler stops when it next sends pages.</summary>
    public bool StopRequested { get; set; }

    /// <summary>Whether it takes screenshots of its pages: the map's <see cref="SiteMap.TakeScreenshots"/> when it started.</summary>
    public bool Screenshots { get; init; }
}

public static class SiteMapRunStatuses
{
    /// <summary>A server run waiting for the crawler.</summary>
    public const string Queued = "queued";

    public const string Running = "running";
    public const string Done = "done";

    /// <summary>Stopped by the person before it ran out of pages.</summary>
    public const string Stopped = "stopped";

    public const string Failed = "failed";

    public static bool IsFinished(string? status) => status is Done or Stopped or Failed;
}

/// <summary>One page a run visited: what it was, how it was reached, and what it links to.</summary>
public sealed class SiteMapPage
{
    public const int MaxTitleLength = 300;
    public const int MaxErrorLength = 500;
    public const int MaxLinks = 500;
    public const int MaxClickables = 20;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid RunId { get; init; }

    public required Guid DocId { get; init; }

    /// <summary>The address visited, without its query or fragment (except a <c>#/</c> route).</summary>
    public required string Url { get; init; }

    /// <summary>The address with ids replaced by placeholders: <c>/docs/:id</c>. Pages with the same route are one node in the map.</summary>
    public required string Route { get; set; }

    /// <summary>Where the page ended up after redirects, when that differs from <see cref="Url"/>.</summary>
    public string? FinalUrl { get; set; }

    /// <summary>The HTTP status, when the browser says; null when it doesn't.</summary>
    public int? Status { get; set; }

    public string Title { get; set; } = "";

    /// <summary>Clicks from the start page: 0 for the start page itself.</summary>
    public int Depth { get; set; }

    /// <summary>Why the page couldn't be read (it didn't load, or it left the site).</summary>
    public string? Error { get; set; }

    /// <summary>The links on the page, as JSON: a list of <c>{ url, route, text }</c> on the same site.</summary>
    public string Links { get; set; } = "[]";

    /// <summary>
    /// Things on the page that look clickable but can't be reached with the keyboard (no link, button or tabindex), as
    /// JSON: a list of <c>{ text, element }</c>.
    /// </summary>
    public string Clickables { get; set; } = "[]";

    /// <summary>The page's skeleton as JSON: its size and the boxes of its regions, headings, text, images, buttons,
    /// forms, fields and links, with the problems found on each. Null when the page couldn't be read.</summary>
    public string? Skeleton { get; set; }

    /// <summary>How long it took to load, as JSON (time to first byte, DOMContentLoaded, load, bytes, requests).</summary>
    public string? Timing { get; set; }

    /// <summary>What axe-core found, as JSON: the accessibility rules the page breaks, with some of the elements.</summary>
    public string? Axe { get; set; }

    /// <summary>Why axe-core couldn't check the page.</summary>
    public string? AxeError { get; set; }

    public DateTime CrawledAt { get; init; }

    /// <summary>
    /// Its full-page screenshot in the media store (a StoredObject of kind site map screenshot), when the run took one. Only
    /// the latest finished run's are kept: when a run finishes, the map's other runs lose theirs.
    /// </summary>
    public string? ScreenshotKey { get; set; }

    public int ScreenshotWidth { get; set; }

    public int ScreenshotHeight { get; set; }
}

/// <summary>
/// A PageSpeed Insights audit of one of a site map's pages: Google runs Lighthouse on the public page and reports scores
/// and loading metrics (and real visitors' Core Web Vitals, when Chrome has enough of them).
/// </summary>
public sealed class SiteMapAudit
{
    /// <summary>The most audits kept per page and strategy.</summary>
    public const int Keep = 5;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid DocId { get; init; }

    public required string Url { get; init; }

    /// <summary>mobile or desktop.</summary>
    public required string Strategy { get; init; }

    /// <summary>Lighthouse's category scores (0 to 100), as JSON.</summary>
    public string Scores { get; init; } = "{}";

    /// <summary>Lighthouse's measurements in its test run, as JSON.</summary>
    public string Lab { get; init; } = "{}";

    /// <summary>Real visitors' Core Web Vitals from Chrome, as JSON; null when Google has too few.</summary>
    public string? Field { get; init; }

    public required Guid RequestedByUserId { get; init; }

    public DateTime CreatedAt { get; init; }
}

/// <summary>
/// One item of a checklist people keep on an element of a site map's pages (a field, a button, a heading…), like "The
/// error is read out when the field is wrong": things a crawl can't check, ticked by hand. The element is found by its
/// page's route and CSS selector, so the checklist carries over to later runs.
/// </summary>
public sealed class SiteMapCheck
{
    public const int MaxTextLength = 300;
    public const int MaxSelectorLength = 500;
    public const int MaxLabelLength = 100;

    /// <summary>The most checks a map keeps.</summary>
    public const int MaxPerMap = 2000;

    /// <summary>The most checks one element keeps.</summary>
    public const int MaxPerElement = 40;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid DocId { get; init; }

    /// <summary>The route of the page it's on, as the map shows it (<c>/c/:slug</c>).</summary>
    public required string Route { get; init; }

    /// <summary>The element's CSS selector, from the page's skeleton.</summary>
    public required string Selector { get; init; }

    /// <summary>What the element is (field, button, heading…), when the checklist was started: shown when it's gone.</summary>
    public string Kind { get; set; } = "";

    /// <summary>The element's short label (a field's label, a button's text), when the checklist was started.</summary>
    public string? Label { get; set; }

    public required string Text { get; set; }

    /// <summary>Its place in the element's list.</summary>
    public int Position { get; set; }

    public required Guid CreatedByUserId { get; init; }

    public DateTime CreatedAt { get; init; }
}

/// <summary>A tick on a <see cref="SiteMapCheck"/>: for one run, or for every run (<see cref="Lasting"/>).</summary>
public sealed class SiteMapCheckMark
{
    /// <summary>The run id of ticks kept until someone unticks them.</summary>
    public static readonly Guid Lasting = Guid.Empty;

    public required Guid CheckId { get; init; }

    public required Guid DocId { get; init; }

    /// <summary>The run it was ticked on, or <see cref="Lasting"/>.</summary>
    public required Guid RunId { get; init; }

    public required Guid ByUserId { get; set; }

    public DateTime At { get; set; }
}

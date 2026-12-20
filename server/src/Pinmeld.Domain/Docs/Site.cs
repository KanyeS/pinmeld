using System.Text.RegularExpressions;

namespace Pinmeld.Domain.Docs;

/// <summary>
/// What a hosted site (a doc of kind <see cref="DocKinds.Site"/>) keeps outside the doc: the address it's served at and
/// which upload is live. A hosted site is a built prototype (static files) uploaded as a zip and served at
/// <c>/sites/{Slug}/</c> in a CSP sandbox, so people can comment on it with the extension like any page.
/// </summary>
public sealed partial class HostedSite
{
    public const int SlugLength = 32;
    public const int MaxDescriptionLength = 2000;

    public required Guid DocId { get; init; }

    public required Guid OrganizationId { get; init; }

    /// <summary>
    /// A random 128-bit id, as 32 lowercase hex characters: the site's address. It stays the same across uploads, so
    /// comments (which are kept by page address) stay on the site when a new version goes live.
    /// </summary>
    public required string Slug { get; init; }

    /// <summary>The <see cref="SiteVersion.Number"/> being served; null until an upload passes its checks.</summary>
    public int? LiveVersion { get; set; }

    /// <summary>The last version number given out.</summary>
    public int LastVersion { get; set; }

    /// <summary>What the site is, in a few sentences, for the list of sites (plain text).</summary>
    public string Description { get; set; } = "";

    /// <summary>Where the site is served, from the server's root.</summary>
    public static string PathOf(string slug) => $"/sites/{slug}/";

    /// <summary>The slug of the hosted site a page address is in; null if it isn't in one. (Comments keep a site's front page as <c>/sites/{slug}</c>, without the slash.)</summary>
    public static string? SlugIn(string pageUrl) => SlugInUrl().Match(pageUrl) is { Success: true } m ? m.Groups[1].Value : null;

    [GeneratedRegex("/sites/([0-9a-f]{32})(?:[/?#]|$)")]
    private static partial Regex SlugInUrl();

    public static string NewSlug() => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
}

/// <summary>One upload of a hosted site: its files are in the media store under <c>sites/{docId:N}/{Number}/</c>.</summary>
public sealed class SiteVersion
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid DocId { get; init; }

    /// <summary>1, 2, 3… within the site.</summary>
    public required int Number { get; init; }

    public required int FileCount { get; init; }

    public required long Bytes { get; init; }

    /// <summary>The file served at the site's root.</summary>
    public string Entry { get; init; } = "index.html";

    /// <summary>What the checks at upload found (<see cref="SiteScanStatuses"/>).</summary>
    public required string ScanStatus { get; init; }

    /// <summary>The checks' findings, as JSON: a list of <c>{ severity, title, detail, link }</c>.</summary>
    public string Findings { get; init; } = "[]";

    /// <summary>Hosts outside Pinmeld the site's files refer to, as JSON: the site may load from these (and only these).</summary>
    public string ExternalHosts { get; init; } = "[]";

    public required Guid UploadedByUserId { get; init; }

    public DateTime CreatedAt { get; init; }
}

public static class SiteScanStatuses
{
    public const string Clean = "clean";
    public const string Warnings = "warnings";

    /// <summary>Kept, but never served: a check found something dangerous (e.g. a known malware address).</summary>
    public const string Blocked = "blocked";
}

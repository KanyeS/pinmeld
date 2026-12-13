using System.Globalization;
using System.Text.RegularExpressions;
using Pinmeld.Api.Auth;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Pinmeld.Api.Demo;

/// <summary>Thrown when a demo user tries something the demo doesn't allow. Answered as 422 with <see cref="Exception.Message"/> as the title.</summary>
public sealed class DemoRefusedException(string message) : Exception(message);

/// <summary>How many blocked words, pictures and links to other websites a piece of text has.</summary>
public readonly record struct TextMeasure(int Words, int Pictures, int Links)
{
    public const string LinksRefused = "Links to other websites are turned off in the demo.";

    /// <summary>Why the demo refuses text measured like this, where it was measured like <paramref name="before"/>; null if it adds nothing refused.</summary>
    /// <param name="word">The blocked word to name, if known.</param>
    public string? RefusalComparedTo(TextMeasure before, string? word = null) =>
        Words > before.Words ? (word is null ? "That has a word the demo doesn't allow." : $"That has a word the demo doesn't allow (\"{word}\").") + " Please keep it friendly."
        : Pictures > before.Pictures ? DemoPolicy.ImagesRefused
        : Links > before.Links ? LinksRefused
        : null;
}

/// <summary>The demo's rules (<see cref="DemoOptions"/>), in one place. A singleton.</summary>
public sealed partial class DemoPolicy
{
    /// <summary>Fixed ids, so the demo organisation and its product keep their ids across resets (the extension remembers them).</summary>
    public static readonly Guid OrganizationId = Guid.Parse("0193d000-0000-7000-8000-00000000de01");

    public static readonly Guid ProductId = Guid.Parse("0193d000-0000-7000-8000-00000000de02");

    public static readonly Guid VisitorsTeamId = Guid.Parse("0193d000-0000-7000-8000-00000000de03");

    /// <summary>The product the feature guide's docs are in, where visitors are Viewers (so the guide stays as written).</summary>
    public static readonly Guid GuideProductId = Guid.Parse("0193d000-0000-7000-8000-00000000de04");

    public const string ImagesRefused = "Pictures are turned off in the demo.";

    public const string UploadsRefused = "Uploads are turned off in the demo.";

    /// <summary>Visitors look round the sample site map; they don't send crawls (theirs or the server's) round other sites.</summary>
    public const string SiteMapsRefused = "Mapping sites is turned off in the demo. Look round the practice shop's site map instead.";

    public const string DataSourcesRefused = "Connecting data sources is turned off in the demo. Chart the sample data instead.";

    public const string DrawingRefused = "Freehand drawing is turned off in the demo.";

    private readonly TimeProvider _clock;
    private readonly string[] _allowedHosts;
    private readonly Lazy<WordFilter> _words;

    public DemoPolicy(IOptions<DemoOptions> options, TimeProvider clock)
    {
        _clock = clock;
        Options = options.Value;
        PracticePages = [.. Options.PracticePages.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        _allowedHosts =
        [
            .. PinmeldAuthOptions.Split(Options.AllowedLinkHosts),
            .. PracticePages.Select(p => Uri.TryCreate(p, UriKind.Absolute, out var u) ? u.Host.ToLowerInvariant() : "").Where(h => h.Length > 0),
        ];
        ResetAt = TimeOnly.TryParseExact(Options.ResetAtUtc, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : TimeOnly.MinValue;
        _words = new Lazy<WordFilter>(() => new WordFilter(
            Options.MinSeverity,
            Options.AllowedWords is { } allowed ? PinmeldAuthOptions.Split(allowed) : null,
            PinmeldAuthOptions.Split(Options.ExtraBlockedWords)));
    }

    public DemoOptions Options { get; }

    public bool Enabled => Options.Enabled;

    public IReadOnlyList<string> PracticePages { get; }

    public TimeOnly ResetAt { get; }

    /// <summary>Built the first time it's needed, so a server that isn't a demo never loads the word list.</summary>
    public WordFilter Words => _words.Value;

    /// <summary>Whether a comment may go on this page: it starts with one of the <see cref="PracticePages"/>.</summary>
    public bool IsPracticePage(string? url) =>
        url is { Length: > 0 } && PracticePages.Any(p => url.StartsWith(p, StringComparison.OrdinalIgnoreCase)
            || url.Equals(p.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

    public string PracticePagesRefused => PracticePages.Count == 0
        ? "Comments are turned off in the demo."
        : $"In the demo, comments can only go on the practice page: {PracticePages[0]}";

    /// <summary>When the last reset ran: the start of today's demo day, which the daily limits count from.</summary>
    public DateTime DayStart(DateTime? now = null)
    {
        var at = now ?? _clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(at).ToDateTime(ResetAt, DateTimeKind.Utc);
        return at >= today ? today : today.AddDays(-1);
    }

    /// <summary>
    /// The name a demo user goes by, such as "Guest 48213": the same every time for the same person, so a thread stays
    /// readable, but nothing about who they are. In the demo nobody sees anyone else's name, picture or email.
    /// </summary>
    /// <summary>
    /// Whether to leave email addresses out of the people lists this caller gets (members, team members, who has access):
    /// in the demo visitors see each other only as guests. Administrators still see them.
    /// </summary>
    public async Task<bool> HidesEmailsAsync(HttpContext http, PinmeldDbContext db, CancellationToken ct) =>
        Enabled && await DemoCaller.LimitedUserAsync(http, db, ct) is not null;

    public const string GuestsOnly = "In the demo everyone appears as a guest, so you can't choose a name.";

    public static string GuestName(Guid userId)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(userId.ToByteArray());
        return $"Guest {BitConverter.ToUInt32(hash, 0) % 90000 + 10000}";
    }

    /// <summary>What the apps are told about the demo; null when this server isn't one.</summary>
    /// <param name="limited">Whether the demo's limits apply to the person asking (everyone but instance administrators).</param>
    public DemoInfo? Info(bool limited) => Enabled
        ? new DemoInfo(PracticePages, Options.CommentsPerDay, Options.RepliesPerDay, Options.DocsPerDay, NextReset(), limited)
        : null;

    /// <summary>When the next reset runs.</summary>
    public DateTime NextReset(DateTime? now = null) => DayStart(now).AddDays(1);

    /// <summary>Throws if <paramref name="text"/> has more blocked words or pictures than <paramref name="before"/>.</summary>
    public void CheckText(string? text, string? before = null)
    {
        if (!string.IsNullOrEmpty(text) && Measure(text).RefusalComparedTo(Measure(before), Words.FirstMatch(text) is var word && word != WordFilter.Unchecked ? word : null) is { } refusal)
        {
            throw new DemoRefusedException(refusal);
        }
    }

    /// <summary>What in a piece of text the demo limits: blocked words, pictures and links to other websites.</summary>
    public TextMeasure Measure(string? text) =>
        string.IsNullOrEmpty(text) ? default : new TextMeasure(Words.Count(text), Pictures(text), Links(text));

    /// <summary>
    /// Links to websites other than the allowed ones (<see cref="DemoOptions.AllowedLinkHosts"/> and the practice pages'):
    /// full addresses (<c>https://…</c>, <c>mailto:</c>), <c>www.…</c>, and bare domains such as <c>example.com</c> or an
    /// email address.
    /// </summary>
    public int Links(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var hosts = SchemeLink().Matches(text).Select(m => m.Groups["host"].Value)
            .Concat(BareDomain().Matches(text).Select(m => m.Groups["host"].Value));
        return hosts.Count(h => !IsAllowedHost(h));
    }

    private bool IsAllowedHost(string host)
    {
        // "user@host:port" in a full address: only the host counts.
        host = host[(host.LastIndexOf('@') + 1)..].Split(':')[0].TrimEnd('.').ToLowerInvariant();
        return host.Length == 0 || _allowedHosts.Any(a => host == a || host.EndsWith("." + a, StringComparison.Ordinal));
    }

    /// <summary>Pictures in markdown or HTML: <c>![alt](url)</c>, <c>&lt;img</c>, or an embedded data: image.</summary>
    public static int Pictures(string? text) => string.IsNullOrEmpty(text) ? 0 : PicturePattern().Count(text);

    [GeneratedRegex(@"!\[[^\]\n]*\]\s*\(|<\s*img\b|data:image/", RegexOptions.IgnoreCase)]
    private static partial Regex PicturePattern();

    /// <summary>An address with a scheme (<c>https://host</c>, <c>ftp://host</c>) or <c>mailto:</c>; the host is captured.</summary>
    [GeneratedRegex(@"\b(?:[a-z][a-z0-9+.\-]*://|mailto:)(?<host>[^\s/?#<>""'()\[\]\\]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SchemeLink();

    /// <summary>
    /// A domain without a scheme: anything starting <c>www.</c>, or one ending in a common top-level domain
    /// (<c>example.io/page</c>, the host of <c>a@b.com</c>), so <c>Node.js</c> and <c>index.html</c> aren't links. Not right after <c>/</c> or <c>.</c>,
    /// so the host of an address with a scheme isn't counted twice.
    /// </summary>
    [GeneratedRegex(
        @"(?<![\w./\-])(?<host>www\.(?:[a-z0-9\-]+\.)*[a-z]{2,}|(?:[a-z0-9](?:[a-z0-9\-]{0,61}[a-z0-9])?\.)+(?:com|net|org|io|co|ai|app|dev|xyz|info|biz|me|tv|gg|ly|to|so|online|site|website|store|shop|club|top|live|link|click|blog|news|page|cloud|tech|space|fun|vip|win|bet|casino|porn|sex|xxx|adult|cam|dating|onion|ru|su|cn|uk|de|fr|au|nz|ca|us|jp|kr|br|mx|ar|nl|es|pl|se|fi|dk|ch|be|cz|gr|pt|ie|il|tr|ua|za|ng|ph|vn|th|my|sg|hk|tw|eu|tk|ml|ga|cf|gq|ws|pw|icu|buzz|rest|lol))(?![\w\-])",
        RegexOptions.IgnoreCase)]
    private static partial Regex BareDomain();
}

/// <summary>Who the current request is, for the demo's rules. Scoped per request; also used inside the docs hub.</summary>
internal static class DemoCaller
{
    private const string ItemKey = "Pinmeld.Demo.Limited";

    /// <summary>
    /// The signed-in user's id if the demo's limits apply to them: signed in, and not an instance administrator. Null for
    /// anonymous requests, background work and administrators.
    /// </summary>
    public static async Task<Guid?> LimitedUserAsync(HttpContext? http, PinmeldDbContext db, CancellationToken ct)
    {
        if (http?.User.FindFirst(PinmeldClaims.Subject)?.Value is not { } sub || !Guid.TryParse(sub, out var userId))
        {
            return null;
        }

        if (http.Items.TryGetValue(ItemKey, out var cached))
        {
            return (bool)cached! ? userId : null;
        }

        var isAdmin = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.IsSystemAdmin).SingleOrDefaultAsync(ct);
        http.Items[ItemKey] = !isAdmin;
        return isAdmin ? null : userId;
    }
}

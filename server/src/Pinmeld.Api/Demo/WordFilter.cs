using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Pinmeld.Api.Demo;

/// <summary>
/// Finds blocked words in text that demo users write, using the open-source list from
/// <see href="https://github.com/dsojevic/profanity-list">dsojevic/profanity-list</see> (MIT; profanity-en.json, with its
/// licence beside it). The list's own rules apply: <c>*</c> lets the letter before it repeat (<c>fu*c*k</c> also finds
/// "fuuuck"), most words are found inside longer ones unless an exception names that longer word (<c>s*horpe</c> lets
/// "Scunthorpe" through), and each word has a severity from 1 (mild) to 4 (severe).
/// <para>
/// Text is compared in a normalised form: lower case, no accents, look-alike digits and symbols read as letters (<c>sh1t</c>,
/// <c>$hit</c>), dots and dashes inside a word dropped (<c>f.u.c.k</c>), and letters spelled out one at a time joined
/// (<c>f u c k</c>). It can't catch everything, which is why the demo also resets every day.
/// </para>
/// </summary>
public sealed partial class WordFilter
{
    /// <summary>The list's entries that are ordinary words for who people are, not insults.</summary>
    public static readonly IReadOnlyList<string> DefaultAllowed = ["enby", "cishet", "transbian", "bicon", "gym-bunny", "switch-hitter"];

    private static readonly Dictionary<char, char> LookAlikes = new()
    {
        ['0'] = 'o', ['1'] = 'i', ['!'] = 'i', ['|'] = 'i', ['3'] = 'e', ['4'] = 'a', ['@'] = 'a', ['5'] = 's', ['$'] = 's',
        ['7'] = 't', ['+'] = 't', ['8'] = 'b', ['9'] = 'g', ['('] = 'c', ['€'] = 'e', ['£'] = 'l',
    };

    /// <summary>
    /// Accented Latin letters and the plain letter each one is read as. The server runs with invariant globalisation, where
    /// <see cref="string.Normalize()"/> doesn't take accents apart, so they're folded with this table instead.
    /// </summary>
    private static readonly Dictionary<char, char> Accents = BuildAccents(
        ("àáâãäåāăąǎȁȃȧạảấầẩẫậắằẳẵặ", 'a'), ("çćĉċč", 'c'), ("ďđ", 'd'), ("èéêëēĕėęěȅȇẹẻẽếềểễệ", 'e'), ("ĝğġģ", 'g'),
        ("ĥħ", 'h'), ("ìíîïĩīĭįıǐȉȋịỉ", 'i'), ("ĵ", 'j'), ("ķ", 'k'), ("ĺļľŀł", 'l'), ("ñńņňŉ", 'n'),
        ("òóôõöøōŏőǒȍȏọỏốồổỗộớờởỡợ", 'o'), ("ŕŗř", 'r'), ("śŝşšș", 's'), ("ţťŧț", 't'), ("ùúûüũūŭůűųǔȕȗụủứừửữự", 'u'),
        ("ŵ", 'w'), ("ýÿŷỳỵỷỹ", 'y'), ("źżž", 'z'), ("ß", 's'));

    /// <summary>
    /// How long one pattern may take over one piece of text. The patterns are plain words (a letter may repeat, nothing
    /// nested), so they take microseconds; this only guards against one that's slow on some text nobody foresaw.
    /// </summary>
    internal static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>What a match that ran out of time counts as: a blocked word, so text that can't be checked isn't let through.</summary>
    internal const string Unchecked = "(couldn't be checked)";

    private static readonly Lazy<IReadOnlyList<ListEntry>> BundledList = new(LoadBundledList);

    private readonly List<Rule> _rules;

    /// <param name="minSeverity">Only words this severe or worse are blocked (1 mild, 2 medium, 3 strong, 4 severe).</param>
    /// <param name="allowed">Entry ids (or words) from the list to let through.</param>
    /// <param name="extra">More words to block, found inside longer words too.</param>
    public WordFilter(int minSeverity = 2, IEnumerable<string>? allowed = null, IEnumerable<string>? extra = null)
    {
        var skip = new HashSet<string>((allowed ?? DefaultAllowed).Select(a => a.Trim().ToLowerInvariant()), StringComparer.Ordinal);
        _rules = [];
        foreach (var entry in BundledList.Value.Where(e => e.Severity >= minSeverity && !skip.Contains(e.Id)))
        {
            var partial = entry.AllowPartial ?? !string.Equals(entry.PartialMatch, "false", StringComparison.OrdinalIgnoreCase);
            foreach (var match in entry.Match.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!skip.Contains(match))
                {
                    _rules.Add(Rule.Create(entry.Id, match, partial, entry.Exceptions ?? []));
                }
            }
        }

        foreach (var word in (extra ?? []).Select(w => w.Trim().ToLowerInvariant()).Where(w => w.Length > 1))
        {
            _rules.Add(Rule.Create(word, word, partial: true, []));
        }
    }

    /// <summary>The first blocked word in <paramref name="text"/>, or null if there's none.</summary>
    public string? FirstMatch(string? text) => Matches(text).FirstOrDefault();

    /// <summary>How many blocked words <paramref name="text"/> has, so an edit can be judged by what it adds.</summary>
    public int Count(string? text) => Matches(text).Count();

    private IEnumerable<string> Matches(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        var normalized = $" {JoinSpelledOut(Normalize(text))} ";
        foreach (var rule in _rules)
        {
            if (Find(rule.Pattern, normalized) is not { } found)
            {
                yield return Unchecked;
                continue;
            }

            foreach (var m in found)
            {
                if (!rule.IsException(normalized, m.Index, m.Value))
                {
                    yield return rule.Id;
                }
            }
        }
    }

    /// <summary>
    /// Lower case, without accents, look-alikes turned into letters, and everything else a space. Digits always count as
    /// letters (<c>a55</c>); symbols only inside a word (<c>$hit</c>, <c>sh!t</c>), so <c>wow!</c> stays <c>wow</c>.
    /// </summary>
    internal static string Normalize(string text)
    {
        var chars = text
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .Select(c => char.ToLowerInvariant(c) is var lower && Accents.TryGetValue(lower, out var plain) ? plain : lower)
            .ToArray();
        var result = new StringBuilder(chars.Length);
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            var next = i + 1 < chars.Length ? chars[i + 1] : ' ';
            var inWord = char.IsLetterOrDigit(next) || LookAlikes.ContainsKey(next);
            if (LookAlikes.TryGetValue(c, out var letter) && (char.IsDigit(c) || inWord))
            {
                c = letter;
            }

            // Dots, dashes, underscores and stars between letters ("f.u.c.k", "s-h-i-t", "sh*t") are dropped, not spaces.
            if (c is '.' or '-' or '_' or '*' or '\'' && result.Length > 0 && char.IsLetter(result[^1]) && char.IsLetterOrDigit(next))
            {
                continue;
            }

            result.Append(c is >= 'a' and <= 'z' ? c : ' ');
        }

        return Spaces().Replace(result.ToString(), " ").Trim();
    }

    /// <summary>Where <paramref name="pattern"/> matches <paramref name="text"/>; null if it ran out of time.</summary>
    private static List<Match>? Find(Regex pattern, string text)
    {
        try
        {
            return pattern.Matches(text).ToList();
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static Dictionary<char, char> BuildAccents(params (string Letters, char Plain)[] groups) =>
        groups.SelectMany(g => g.Letters.Select(c => (c, g.Plain))).ToDictionary(p => p.c, p => p.Plain);

    /// <summary>Joins runs of single letters ("f u c k") into one word; other words are left as they are.</summary>
    private static string JoinSpelledOut(string normalized)
    {
        var words = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var result = new StringBuilder(normalized.Length);
        for (var i = 0; i < words.Length; i++)
        {
            var joinsNext = words[i].Length == 1 && i + 1 < words.Length && words[i + 1].Length == 1;
            result.Append(words[i]);
            if (!joinsNext && i + 1 < words.Length)
            {
                result.Append(' ');
            }
        }

        return result.ToString();
    }

    private static IReadOnlyList<ListEntry> LoadBundledList()
    {
        using var stream = typeof(WordFilter).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The word list {ResourceName} isn't in the build.");
        return JsonSerializer.Deserialize<List<ListEntry>>(stream) ?? [];
    }

    internal const string ResourceName = "Pinmeld.Api.Demo.profanity-en.json";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>One entry of the list, as it's written in profanity-en.json.</summary>
    private sealed record ListEntry(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("match")] string Match,
        [property: JsonPropertyName("severity")] int Severity,
        [property: JsonPropertyName("exceptions")] string[]? Exceptions,
        [property: JsonPropertyName("allow_partial")] bool? AllowPartial,
        [property: JsonPropertyName("partial_match")] string? PartialMatch);

    /// <summary>One spelling of an entry, as a pattern over normalised text.</summary>
    private sealed record Rule(string Id, Regex Pattern, IReadOnlyList<string> Exceptions)
    {
        public static Rule Create(string id, string match, bool partial, IEnumerable<string> exceptions)
        {
            var body = Translate(match);
            // Whole-word entries need a word boundary each side; text is padded with spaces, so a space marks one.
            var pattern = partial ? body : $"(?<= ){body}(?= )";
            // Not RegexOptions.NonBacktracking: it guarantees linear time, but builds tables for each of the ~770 patterns,
            // about 180 MB in all, which is most of a small server's heap (a demo reset once ran out of memory for it).
            // These patterns can't backtrack badly anyway, and MatchTimeout covers one that might.
            return new Rule(id, new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout), [.. exceptions.Select(e => e.ToLowerInvariant())]);
        }

        /// <summary>
        /// The list's notation as a regex over normalised text: a letter followed by <c>*</c> may repeat, a space or dash
        /// is a space, and look-alike digits ("1man1jar") are read as the letters normalised text has.
        /// </summary>
        private static string Translate(string match)
        {
            var pattern = new StringBuilder();
            foreach (var raw in match)
            {
                if (raw == '*')
                {
                    pattern.Append('+');
                    continue;
                }

                var c = LookAlikes.TryGetValue(raw, out var letter) ? letter : char.ToLowerInvariant(raw);
                pattern.Append(c is >= 'a' and <= 'z' ? c.ToString() : " ?");
            }

            return pattern.ToString();
        }

        /// <summary>Whether the text around a match spells one of the entry's exceptions, where <c>*</c> stands for the match.</summary>
        public bool IsException(string text, int index, string matched)
        {
            foreach (var exception in Exceptions)
            {
                var star = exception.IndexOf('*', StringComparison.Ordinal);
                if (star < 0)
                {
                    continue;
                }

                var spelled = string.Concat(exception.AsSpan(0, star), matched, exception.AsSpan(star + 1));
                var start = index - star;
                if (start >= 0 && start + spelled.Length <= text.Length
                    && string.CompareOrdinal(text, start, spelled, 0, spelled.Length) == 0)
                {
                    return true;
                }
            }

            return false;
        }
    }
}

using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Pinmeld.Api.Features.Mcp;

/// <summary>Finding docs as an assistant finds files in a repo: by path pattern, and by searching their text line by line.</summary>
[McpServerToolType]
internal static class DocFileTools
{
    /// <summary>Hidden and refused while docs are turned off.</summary>
    public static readonly HashSet<string> Names = new(StringComparer.Ordinal) { "glob_docs", "grep_docs" };

    private const string OrgIdHelp = "Organisation id (from whoami); needed only if the person is in more than one";
    private const string SpaceHelp = "Only this space: a product's name or id, or general";

    [McpServerTool(Name = "glob_docs", ReadOnly = true), Description(
        "Find docs by path, like a file glob: paths are Folder/Sub/Title (no .md), case-insensitive; * is anything but /, ** anything, ? one " +
        "character, and a path without wildcards finds that doc or everything in that folder. One line per doc: its path, then its " +
        "space, kind (unless it's a doc), when it last changed and its id. read_doc and edit_doc take these paths.")]
    public static async Task<string> GlobDocs(
        DocFiles files, CancellationToken ct,
        [Description("Pattern, e.g. Specs/**, **/*checkout*, Research/Interviews; omit for every doc")] string? pattern = null,
        [Description(SpaceHelp)] string? space = null, [Description(OrgIdHelp)] Guid? orgId = null)
    {
        var org = await files.OrganizationAsync(orgId, ct);
        var match = DocFiles.Glob(pattern);
        var docs = (await files.ListAsync(org, ct)).Where(d => (space is not { Length: > 0 } || DocFiles.InSpace(d, space)) && match(d)).ToList();
        if (docs.Count == 0)
        {
            return "No docs match." + (pattern is { Length: > 0 } ? " Try a wider pattern, such as **/*" + DocFiles.NormalizePath(pattern).Split('/')[^1].Trim('*') + "*." : "");
        }

        const int Max = 500;
        var lines = docs.Take(Max).Select(d =>
            $"{d.Path}\t{d.Space}{(d.Kind == Domain.Docs.DocKinds.Doc ? "" : " · " + d.Kind)} · {d.UpdatedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} · {d.Id}");
        return string.Join('\n', lines) + (docs.Count > Max ? $"\n… and {docs.Count - Max} more: narrow the pattern." : "");
    }

    [McpServerTool(Name = "grep_docs", ReadOnly = true), Description(
        "Search the text of docs line by line, like grep or ripgrep: a regular expression (.NET syntax) or, with literal, exact text. " +
        "Gives each matching doc's path, then its matching lines with their line numbers (\"12:\" for a match, \"13-\" for context), " +
        "so read_doc can read around them (offset) and edit_doc can change them. Includes live edits, and boards' and kanbans' text.")]
    public static async Task<string> GrepDocs(
        [Description("What to find: a regular expression, or exact text with literal")] string pattern,
        DocFiles files, CancellationToken ct,
        [Description("Only docs whose path matches this glob (as glob_docs), e.g. Specs/** or a folder")] string? path = null,
        [Description(SpaceHelp)] string? space = null,
        [Description("Treat pattern as exact text, not a regular expression")] bool literal = false,
        [Description("Ignore case")] bool ignoreCase = false,
        [Description("Lines of context to show before and after each match (0-10)")] int context = 0,
        [Description("lines (default): matching lines; docs: only the paths of docs that match; count: matches per doc")] string output = "lines",
        [Description("At most this many matching lines (default 100, at most 1000)")] int? maxMatches = null,
        [Description(OrgIdHelp)] Guid? orgId = null)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            throw new McpException("pattern is empty.");
        }

        if (output is not ("lines" or "docs" or "count"))
        {
            throw new McpException("output must be lines, docs or count.");
        }

        Regex regex;
        try
        {
            regex = new Regex(literal ? Regex.Escape(pattern) : pattern,
                RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException e)
        {
            throw new McpException($"That isn't a regular expression: {e.Message} Pass literal: true to search for the text as it is.");
        }

        var org = await files.OrganizationAsync(orgId, ct);
        var match = DocFiles.Glob(path);
        var docs = (await files.ListAsync(org, ct)).Where(d => (space is not { Length: > 0 } || DocFiles.InSpace(d, space)) && match(d)).ToList();
        var before = Math.Clamp(context, 0, 10);
        var limit = Math.Clamp(maxMatches ?? 100, 1, 1000);
        var result = new StringBuilder();
        var matches = 0;
        var matchedDocs = 0;
        var cut = false;
        try
        {
            foreach (var (doc, text) in await files.TextsAsync(docs, ct))
            {
                var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
                var hits = new List<int>();
                for (var i = 0; i < lines.Length && (output != "lines" || matches + hits.Count < limit); i++)
                {
                    if (regex.IsMatch(lines[i]))
                    {
                        hits.Add(i);
                    }
                }

                if (hits.Count == 0)
                {
                    continue;
                }

                matchedDocs++;
                var header = doc.Path + (doc.ProjectId is null ? "" : $"  (space: {doc.Space})");
                if (output == "docs")
                {
                    result.Append(header).Append('\n');
                    continue;
                }

                if (output == "count")
                {
                    result.Append(header).Append(": ").Append(hits.Count).Append('\n');
                    matches += hits.Count;
                    continue;
                }

                result.Append(header).Append('\n');
                var shownUpTo = -1;
                foreach (var hit in hits)
                {
                    var from = Math.Max(hit - before, shownUpTo + 1);
                    if (shownUpTo >= 0 && from > shownUpTo + 1 && before > 0)
                    {
                        result.Append("--\n");
                    }

                    for (var i = from; i <= Math.Min(hit + before, lines.Length - 1); i++)
                    {
                        var isMatch = i == hit || (i > hit && hits.Contains(i));
                        result.Append(i + 1).Append(isMatch ? ':' : '-').Append(' ').Append(Shorten(lines[i])).Append('\n');
                        shownUpTo = i;
                    }
                }

                result.Append('\n');
                matches += hits.Count;
                if (matches >= limit)
                {
                    cut = true;
                    break;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            throw new McpException("That regular expression takes too long to run. Make it simpler, or pass literal: true.");
        }

        if (matchedDocs == 0)
        {
            return $"No matches in {docs.Count} docs." + (ignoreCase ? "" : " Try ignoreCase: true.");
        }

        var summary = output == "docs" ? $"{matchedDocs} docs match." : $"{matches} matching lines in {matchedDocs} docs.";
        return result.ToString().TrimEnd() + "\n\n" + summary + (cut ? $" Stopped at {limit}: narrow the search with path, or raise maxMatches." : "");
    }

    /// <summary>A very long line (a table, a data URL), cut so one match doesn't fill the answer.</summary>
    private static string Shorten(string line) => line.Length <= 500 ? line : line[..500] + " …";
}

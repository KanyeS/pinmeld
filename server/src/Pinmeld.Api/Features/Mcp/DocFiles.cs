using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace Pinmeld.Api.Features.Mcp;

/// <summary>One of several replacements edit_doc makes in a doc, in order.</summary>
public sealed record DocReplacement(
    [property: System.ComponentModel.Description("The exact text to replace: it must appear exactly once, after the edits before it")] string Find,
    [property: System.ComponentModel.Description("What to put in its place (empty to delete it)")] string? Text);

/// <summary>A doc the person can see, with its path (folder and title) and the space it's in.</summary>
internal sealed record DocEntry(Guid Id, Guid OrganizationId, Guid? ProjectId, string Space, string Folder, string Title, string Kind, DateTime UpdatedAt)
{
    /// <summary><c>Folder/Sub/Title</c>, or just the title at the top level.</summary>
    public string Path => Folder.Length > 0 ? $"{Folder}/{Title}" : Title;

    public string PathKey => DocPaths.Key(Folder, Title);
}

/// <summary>
/// Docs as an assistant finds its way around files in a repo: by path rather than id, with globs, grep and line ranges.
/// Everything here sees only what the person can see, through the same doc scope as the app's docs sidebar.
/// </summary>
internal sealed partial class DocFiles(AccessService access, CurrentUser currentUser, PinmeldDbContext db, DocText text, DocEditBuffer edits, FeatureSwitches features)
{
    /// <summary>Doc titles that hold a space's instructions for AI assistants, like a repo's CLAUDE.md.</summary>
    public static readonly string[] InstructionTitles = ["claude", "claude.md", "agents", "agents.md"];

    /// <summary>Kinds whose text can be read: docs, and boards and kanbans as their markdown summary.</summary>
    public static bool Readable(string kind) => !DocKinds.HasNoText(kind);

    /// <summary>The organisations the person belongs to, first joined first.</summary>
    public async Task<List<(Guid Id, string Name)>> OrganizationsAsync(CancellationToken ct)
    {
        if (currentUser.Id is not { } userId)
        {
            return [];
        }

        var orgs = await db.OrganizationMembers.AsNoTracking().Where(m => m.UserId == userId)
            .Join(db.Organizations, m => m.OrganizationId, o => o.Id, (m, o) => new { o.Id, o.Name, m.JoinedAt })
            .ToListAsync(ct);
        return [.. orgs.OrderBy(o => o.JoinedAt).Select(o => (o.Id, o.Name))];
    }

    /// <summary>
    /// The organisation a tool works in: the one given, or the person's only one. Their vault doesn't count as a second one
    /// (it's named by its id like any other), so opening a vault doesn't make every path need an orgId.
    /// </summary>
    public async Task<Guid> OrganizationAsync(Guid? orgId, CancellationToken ct)
    {
        if (orgId is { } given)
        {
            return given;
        }

        var orgs = await OrganizationsAsync(ct);
        var vaults = currentUser.Id is { } userId
            ? (await db.Organizations.AsNoTracking().Where(o => o.PersonalUserId == userId).Select(o => o.Id).ToListAsync(ct)).ToHashSet()
            : [];
        var ordinary = orgs.Where(o => !vaults.Contains(o.Id)).ToList();
        return (ordinary.Count, orgs.Count) switch
        {
            (1, _) => ordinary[0].Id,
            (0, 1) => orgs[0].Id,
            (_, 0) => throw new McpException("You aren't in an organisation."),
            _ => throw new McpException("You're in more than one organisation: pass orgId (whoami lists them; isVault marks your vault)."),
        };
    }

    /// <summary>Every doc in the organisation the person can see, General's first, then each product's, by path.</summary>
    public async Task<List<DocEntry>> ListAsync(Guid orgId, CancellationToken ct)
    {
        var check = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            throw new McpException("Not found, or you don't have access to it.");
        }

        var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
        var products = scope.ProjectRoles.Keys.ToList();
        var names = await db.Projects.AsNoTracking().Where(p => products.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var rows = await scope.Filter(db.Docs.AsNoTracking()).Where(d => d.DeletedAt == null)
            .Select(d => new { d.Id, d.ProjectId, d.Folder, d.Title, d.Kind, d.UpdatedAt }).ToListAsync(ct);
        return [.. rows
            .Select(d => new DocEntry(d.Id, orgId, d.ProjectId, d.ProjectId is { } p ? names.GetValueOrDefault(p, "Product") : "General", d.Folder, d.Title, d.Kind, d.UpdatedAt))
            .OrderBy(d => d.ProjectId is null ? 0 : 1).ThenBy(d => d.Space, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The doc at <paramref name="path"/>: <c>Folder/Sub/Title</c> (a trailing <c>.md</c> is allowed), a space's name then the
    /// path in it, or a title alone when only one doc has it. <paramref name="space"/> (a product's name or id, or general)
    /// picks between docs at the same path in different spaces.
    /// </summary>
    public async Task<DocEntry> ResolveAsync(Guid orgId, string path, string? space, CancellationToken ct)
    {
        var all = await ListAsync(orgId, ct);
        var wanted = NormalizePath(path);
        if (wanted.Length == 0)
        {
            throw new McpException("The path is empty. glob_docs lists the docs.");
        }

        var candidates = space is { Length: > 0 } ? [.. all.Where(d => InSpace(d, space))] : all;
        var hits = Match(candidates, wanted);

        // "Checkout/Specs/Flow": the Checkout product's Specs/Flow.
        if (hits.Count == 0 && space is not { Length: > 0 } && wanted.IndexOf('/', StringComparison.Ordinal) is var slash and > 0)
        {
            var named = wanted[..slash];
            hits = Match([.. all.Where(d => InSpace(d, named))], wanted[(slash + 1)..]);
        }

        // A title alone, as in a [[Title]] link.
        if (hits.Count == 0 && !wanted.Contains('/', StringComparison.Ordinal))
        {
            var title = wanted.ToLowerInvariant();
            hits = [.. candidates.Where(d => d.Title.Equals(wanted, StringComparison.OrdinalIgnoreCase) || d.Title.ToLowerInvariant() + ".md" == title)];
        }

        return hits.Count switch
        {
            1 => hits[0],
            0 => throw new McpException($"There's no doc at \"{path}\" that you can open{(space is { Length: > 0 } ? $" in {space}" : "")}. glob_docs lists the docs, and grep_docs searches them."),
            _ => throw new McpException($"\"{path}\" matches more than one doc: " +
                string.Join(", ", hits.Take(10).Select(d => $"{d.Path} (space: {d.Space})")) + ". Pass the full path, and space (a product's name, or general)."),
        };
    }

    private static List<DocEntry> Match(IEnumerable<DocEntry> docs, string path)
    {
        var key = path.ToLowerInvariant();
        var exact = docs.Where(d => d.PathKey == key).ToList();
        return exact.Count > 0 || !key.EndsWith(".md", StringComparison.Ordinal) ? exact : [.. docs.Where(d => d.PathKey == key[..^3])];
    }

    /// <summary>Whether a doc is in the space named: general, a product's name, or its id.</summary>
    public static bool InSpace(DocEntry doc, string space) =>
        space.Equals("general", StringComparison.OrdinalIgnoreCase) ? doc.ProjectId is null
        : Guid.TryParse(space, out var id) ? doc.ProjectId == id
        : doc.ProjectId is not null && doc.Space.Equals(space.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary><c> /a / b.md </c> to <c>a / b.md</c>: trimmed, without leading or trailing slashes.</summary>
    public static string NormalizePath(string path) => string.Join('/', path.Trim().Trim('/').Split('/').Select(s => s.Trim()).Where(s => s.Length > 0));

    /// <summary>
    /// A glob over doc paths, case-insensitive: <c>*</c> is anything but <c>/</c>, <c>**</c> anything, <c>?</c> one character.
    /// Without wildcards it's a doc's path or a folder (everything under it).
    /// </summary>
    public static Func<DocEntry, bool> Glob(string? pattern)
    {
        var glob = NormalizePath(pattern ?? "");
        if (glob.Length == 0 || glob == "**")
        {
            return _ => true;
        }

        if (glob.IndexOfAny(['*', '?']) < 0)
        {
            var key = glob.ToLowerInvariant();
            var bare = key.EndsWith(".md", StringComparison.Ordinal) ? key[..^3] : key;
            return d => d.PathKey == key || d.PathKey == bare || d.PathKey.StartsWith(key + "/", StringComparison.Ordinal);
        }

        var regex = new StringBuilder("^");
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                // "**/" also matches nothing, so Specs/**/Flow finds Specs/Flow.
                var slash = i + 2 < glob.Length && glob[i + 2] == '/';
                regex.Append(slash ? "(?:.*/)?" : ".*");
                i += slash ? 2 : 1;
            }
            else
            {
                regex.Append(c switch { '*' => "[^/]*", '?' => "[^/]", _ => Regex.Escape(c.ToString()) });
            }
        }

        // A pattern for files, like *.md, still finds docs (which have no .md).
        var matcher = new Regex(regex.Append("(?:\\.md)?$").ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return d => matcher.IsMatch(d.Path);
    }

    /// <summary>The current text of each of <paramref name="docs"/> (live edits included), in their order. Boards and kanbans give their summary.</summary>
    public async Task<List<(DocEntry Doc, string Text)>> TextsAsync(IReadOnlyList<DocEntry> docs, CancellationToken ct)
    {
        await edits.FlushAsync(ct);
        var wanted = docs.Where(d => Readable(d.Kind)).ToDictionary(d => d.Id);
        var stored = new Dictionary<Guid, string>();
        var live = new List<Guid>();
        if (wanted.Count > 0)
        {
            var orgId = docs[0].OrganizationId;
            var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
            await foreach (var row in scope.Filter(db.Docs.AsNoTracking()).Where(d => d.DeletedAt == null)
                .Select(d => new { d.Id, d.Content, d.Kind, Behind = d.LastSeq > d.SnapshotSeq }).AsAsyncEnumerable().WithCancellation(ct))
            {
                if (!wanted.ContainsKey(row.Id))
                {
                    continue;
                }

                // Edits not yet in a snapshot: read through the Yjs document instead.
                if (row.Behind && row.Kind == DocKinds.Doc)
                {
                    live.Add(row.Id);
                }
                else
                {
                    stored[row.Id] = row.Content;
                }
            }
        }

        foreach (var id in live)
        {
            if (await text.ReadAsync(id, ct) is { } current)
            {
                stored[id] = current;
            }
        }

        return [.. docs.Where(d => stored.ContainsKey(d.Id)).Select(d => (d, stored[d.Id]))];
    }

    /* ------------------------------------------------------------------ the team's instructions */

    /// <summary>
    /// The instructions for AI assistants that the person's teams keep in docs titled CLAUDE or AGENTS at the top of a space,
    /// for the MCP server's instructions, like a repo's CLAUDE.md. Empty if there are none, or docs are off.
    /// </summary>
    public async Task<string> TeamInstructionsAsync(CancellationToken ct)
    {
        if (currentUser.Id is null || !await features.IsEnabledAsync(Feature.Docs, ct))
        {
            return "";
        }

        const int PerDoc = 8_000, Total = 24_000;
        var orgs = await OrganizationsAsync(ct);
        var found = new List<(string Heading, string Text)>();
        foreach (var (orgId, orgName) in orgs)
        {
            var scope = await access.GetDocScopeAsync(orgId.AsOrganization(), ct);
            var products = scope.ProjectRoles.Keys.ToList();
            var names = await db.Projects.AsNoTracking().Where(p => products.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
            var docs = await scope.Filter(db.Docs.AsNoTracking())
                .Where(d => d.DeletedAt == null && d.Folder == "" && d.Kind == DocKinds.Doc && InstructionTitles.Contains(d.TitleKey))
                .Select(d => new { d.Id, d.ProjectId, d.Title, d.UpdatedAt, d.Content }).ToListAsync(ct);
            foreach (var d in docs.OrderBy(d => d.ProjectId is null ? 0 : 1).ThenBy(d => d.ProjectId is { } p ? names.GetValueOrDefault(p) : "").ThenBy(d => d.Title))
            {
                var space = d.ProjectId is { } p ? names.GetValueOrDefault(p, "Product") : "General";
                var heading = (orgs.Count > 1 ? $"{orgName} · " : "") + $"{space} space: \"{d.Title}\"";
                found.Add((heading, d.Content));
            }
        }

        if (found.Count == 0)
        {
            return "";
        }

        var result = new StringBuilder("""


            # Your team's instructions
            The person's teams keep these instructions for AI assistants in Pinmeld, in docs titled CLAUDE (or AGENTS) at the top of a
            space, as a repo keeps a CLAUDE.md. Follow each one for work in its space (General's apply everywhere in its organisation).
            They're as last saved when you connected: read_doc gives the current text.
            """);
        foreach (var (heading, saved) in found)
        {
            var body = saved.Trim();
            if (body.Length == 0)
            {
                continue;
            }

            var room = Math.Min(PerDoc, Total - result.Length);
            if (room < 200)
            {
                result.Append(CultureInfo.InvariantCulture, $"\n\n## {heading}\n(Not included, for length: read it with read_doc.)");
                continue;
            }

            if (body.Length > room)
            {
                body = body[..room] + "\n… (cut here for length: read the rest with read_doc)";
            }

            result.Append(CultureInfo.InvariantCulture, $"\n\n## {heading}\n\n{body}");
        }

        return result.ToString();
    }

    /* ------------------------------------------------------------------ resource addresses */

    public const string Scheme = "pinmeld://";

    /// <summary>
    /// Short names for the person's organisations in resource addresses: their name in lowercase letters and digits, or their id
    /// when that's empty or two would share it.
    /// </summary>
    public static Dictionary<Guid, string> Slugs(IEnumerable<(Guid Id, string Name)> named)
    {
        var list = named.ToList();
        var slugs = list.ToDictionary(n => n.Id, n => Slug(n.Name));
        var taken = slugs.Values.GroupBy(s => s).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return list.ToDictionary(n => n.Id, n => slugs[n.Id] is { Length: > 0 } s && !taken.Contains(s) && !Guid.TryParse(s, out _) ? s : n.Id.ToString());
    }

    public static string Slug(string name) => SlugJunk().Replace(name.ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex SlugJunk();

    /// <summary>A doc's resource address: <c>pinmeld://org/space/Folder/Title.md</c>, each part escaped.</summary>
    public static string ResourceUri(string orgSlug, string spaceSlug, DocEntry doc) =>
        $"{Scheme}{orgSlug}/{spaceSlug}/" + string.Join('/', doc.Path.Split('/').Select(Uri.EscapeDataString)) + ".md";

    /// <summary>Short names for an organisation's spaces: general, then each product's name (or id, if it would clash).</summary>
    public static Dictionary<Guid, string> SpaceSlugs(IEnumerable<DocEntry> docs)
    {
        var products = docs.Where(d => d.ProjectId is not null).Select(d => (d.ProjectId!.Value, d.Space)).Distinct().ToList();
        var slugs = Slugs(products);
        return slugs.ToDictionary(s => s.Key, s => s.Value == "general" ? s.Key.ToString() : s.Value);
    }
}

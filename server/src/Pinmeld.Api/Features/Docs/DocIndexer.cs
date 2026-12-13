using System.Text.RegularExpressions;
using Pinmeld.Api.Access;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Docs;

/// <summary>
/// Keeps what is derived from docs' text up to date: links (to docs and comments), tags and the full-text index.
/// Call after the doc or comment itself is saved; then save again. Link targets are resolved within the organisation:
/// <c>[[Folder/Title]]</c> by path, <c>[[Title]]</c> by title (a top-level doc wins, then the first by path). Paths repeat
/// across spaces, so a link prefers a doc in its source's own space (a doc's product or General, a comment's product), then
/// General, then any other product. Whether the reader can see the target is checked when links are shown, not here.
/// A vault's links also reach its owner's organisations (<see cref="VaultReach"/>) when nothing in the vault matches.
/// </summary>
public sealed partial class DocIndexer(PinmeldDbContext db)
{
    /// <summary>
    /// Rebuilds a doc's outgoing links, tags and search entry from its <see cref="Doc.Content"/>. Links and tags are only
    /// rewritten when they changed: saving while someone types mostly changes words, and comments show these links.
    /// </summary>
    public async Task IndexDocAsync(Doc doc, CancellationToken ct)
    {
        var id = doc.Id.ToString();
        await db.Database.ExecuteSqlAsync($"DELETE FROM \"DocSearch\" WHERE \"DocId\" = {id}", ct);
        if (doc.DeletedAt is not null)
        {
            await db.DocLinks.Where(l => l.SourceDocId == doc.Id).ExecuteDeleteAsync(ct);
            await db.DocTags.Where(t => t.DocId == doc.Id).ExecuteDeleteAsync(ct);
            return;
        }

        var (links, tags) = DocMarkdown.Extract(doc.Content);
        var wanted = await LinksAsync(doc.OrganizationId, doc.ProjectId, links, l => new DocLink
        {
            OrganizationId = doc.OrganizationId, SourceDocId = doc.Id, TargetAnnotationId = l.CommentId,
            TargetKey = l.TaskKey is { } task ? TaskLinkKey(task) : l.Key ?? "", Text = l.TaskKey is { } shown ? DocMarkdown.TaskPrefix + shown : l.Target ?? "",
        }, ct);
        var stored = await db.DocLinks.AsNoTracking().Where(l => l.SourceDocId == doc.Id).ToListAsync(ct);
        if (!SameLinks(stored, wanted))
        {
            await db.DocLinks.Where(l => l.SourceDocId == doc.Id).ExecuteDeleteAsync(ct);
            db.DocLinks.AddRange(wanted);
        }

        var wantedTags = tags.Where(t => t.Length <= 100).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var storedTags = await db.DocTags.AsNoTracking().Where(t => t.DocId == doc.Id).Select(t => t.Tag).ToListAsync(ct);
        if (!storedTags.Order(StringComparer.Ordinal).SequenceEqual(wantedTags, StringComparer.Ordinal))
        {
            await db.DocTags.Where(t => t.DocId == doc.Id).ExecuteDeleteAsync(ct);
            db.DocTags.AddRange(wantedTags.Select(t => new DocTag { DocId = doc.Id, Tag = t, OrganizationId = doc.OrganizationId }));
        }

        var org = doc.OrganizationId.ToString();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO \"DocSearch\" (\"DocId\", \"OrganizationId\", \"Title\", \"Content\") VALUES ({id}, {org}, {doc.Title}, {doc.Content})", ct);
    }

    private static bool SameLinks(List<DocLink> stored, List<DocLink> wanted)
    {
        static string Key(DocLink l) => $"{l.TargetKey}\n{l.TargetAnnotationId}\n{l.TargetDocId}\n{l.Text}";
        return stored.Select(Key).Order(StringComparer.Ordinal).SequenceEqual(wanted.Select(Key).Order(StringComparer.Ordinal), StringComparer.Ordinal);
    }

    /// <summary>Rebuilds a comment's links to docs from its body and its replies. A deleted comment links nothing.</summary>
    public async Task IndexCommentAsync(Annotation annotation, CancellationToken ct)
    {
        await db.DocLinks.Where(l => l.SourceAnnotationId == annotation.Id).ExecuteDeleteAsync(ct);
        if (annotation.DeletedAt is not null)
        {
            return;
        }

        var replies = await db.AnnotationReplies.Where(r => r.AnnotationId == annotation.Id && r.DeletedAt == null).Select(r => r.Body).ToListAsync(ct);
        var links = DocMarkdown.Links(string.Join('\n', [annotation.Body, .. replies])).Where(l => l.Target is not null).ToList();
        await AddLinksAsync(annotation.OrganizationId, annotation.ProjectId, links, l => new DocLink
        {
            OrganizationId = annotation.OrganizationId, SourceAnnotationId = annotation.Id, TargetKey = l.Key!, Text = l.Target!,
        }, ct);
    }

    /// <summary>
    /// Resolves links again after docs with these keys were created, renamed, moved or deleted: in their organisation, and in
    /// the vaults of its members, whose docs can link to its docs.
    /// </summary>
    public async Task RelinkAsync(Guid organizationId, IEnumerable<string> keys, CancellationToken ct)
    {
        var distinct = keys.Where(k => !k.StartsWith(DocMarkdown.TaskPrefix, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        if (distinct.Count == 0)
        {
            return;
        }

        await RelinkInAsync(organizationId, distinct, ct);
        foreach (var vault in await VaultReach.VaultsReachingAsync(db, organizationId, ct))
        {
            await RelinkInAsync(vault, distinct, ct);
        }
    }

    private async Task RelinkInAsync(Guid organizationId, List<string> distinct, CancellationToken ct)
    {
        var links = await db.DocLinks.Where(l => l.OrganizationId == organizationId && l.TargetAnnotationId == null && distinct.Contains(l.TargetKey)).ToListAsync(ct);
        if (links.Count == 0)
        {
            return;
        }

        var docIds = links.Select(l => l.SourceDocId).OfType<Guid>().Distinct().ToList();
        var commentIds = links.Select(l => l.SourceAnnotationId).OfType<Guid>().Distinct().ToList();
        var docSpaces = await db.Docs.AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.ProjectId, ct);
        var commentSpaces = await db.Annotations.AsNoTracking().Where(a => commentIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => (Guid?)a.ProjectId, ct);
        var candidates = await CandidatesAsync(organizationId, distinct, ct);
        Dictionary<string, Guid>? elsewhere = null;
        foreach (var link in links)
        {
            var space = link.SourceDocId is { } d ? docSpaces.GetValueOrDefault(d) : link.SourceAnnotationId is { } a ? commentSpaces.GetValueOrDefault(a) : null;
            link.TargetDocId = Pick(candidates, link.TargetKey, space);
            if (link.TargetDocId is null)
            {
                elsewhere ??= await ElsewhereAsync(organizationId, distinct, ct);
                link.TargetDocId = elsewhere.TryGetValue(link.TargetKey, out var found) ? found : null;
            }
        }
    }

    /// <summary>
    /// For a vault: the doc each key means among those its owner can see in their organisations, which it falls back on when
    /// nothing in the vault has the key. Organisations are tried by name; within one, its usual rule (<see cref="Pick"/>, from General).
    /// Empty for an ordinary organisation.
    /// </summary>
    private async Task<Dictionary<string, Guid>> ElsewhereAsync(Guid organizationId, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var found = new Dictionary<string, Guid>(StringComparer.Ordinal);
        if (keys.Count == 0)
        {
            return found;
        }

        foreach (var org in await VaultReach.OrganizationsAsync(db, organizationId, ct))
        {
            var wanted = keys.Where(k => !found.ContainsKey(k)).ToList();
            if (wanted.Count == 0)
            {
                break;
            }

            var candidates = await org.Scope.Filter(db.Docs.AsNoTracking())
                .Where(d => d.DeletedAt == null && (wanted.Contains(d.PathKey) || wanted.Contains(d.TitleKey)))
                .Select(d => new Candidate(d.Id, d.ProjectId, d.PathKey, d.TitleKey, d.Folder))
                .ToListAsync(ct);
            foreach (var key in wanted)
            {
                if (Pick(candidates, key, null) is { } id)
                {
                    found[key] = id;
                }
            }
        }

        return found;
    }

    /// <summary>The doc each key refers to, for keys that resolve, seen from a doc or comment in <paramref name="fromProject"/>'s space (null for General).</summary>
    public async Task<Dictionary<string, Guid?>> ResolveAsync(Guid organizationId, IReadOnlyCollection<string> keys, Guid? fromProject, CancellationToken ct)
    {
        var candidates = await CandidatesAsync(organizationId, keys, ct);
        var resolved = keys.ToDictionary(k => k, k => Pick(candidates, k, fromProject), StringComparer.Ordinal);
        var missing = resolved.Where(r => r.Value is null).Select(r => r.Key).ToList();
        if (missing.Count > 0)
        {
            foreach (var (key, id) in await ElsewhereAsync(organizationId, missing, ct))
            {
                resolved[key] = id;
            }
        }

        return resolved;
    }

    private sealed record Candidate(Guid Id, Guid? ProjectId, string PathKey, string TitleKey, string Folder);

    private async Task<List<Candidate>> CandidatesAsync(Guid organizationId, IReadOnlyCollection<string> keys, CancellationToken ct) =>
        await db.Docs.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId && d.DeletedAt == null && (keys.Contains(d.PathKey) || keys.Contains(d.TitleKey)))
            .Select(d => new Candidate(d.Id, d.ProjectId, d.PathKey, d.TitleKey, d.Folder))
            .ToListAsync(ct);

    /// <summary>The doc a key means from <paramref name="space"/>: that space first, then General, then other products.</summary>
    private static Guid? Pick(List<Candidate> candidates, string key, Guid? space)
    {
        int Near(Candidate c) => c.ProjectId == space ? 0 : c.ProjectId is null ? 1 : 2;
        var matches = key.Contains('/', StringComparison.Ordinal)
            ? candidates.Where(c => c.PathKey == key).OrderBy(Near).ThenBy(c => c.ProjectId)
            : candidates.Where(c => c.TitleKey == key).OrderBy(Near).ThenBy(c => c.Folder.Length == 0 ? 0 : 1).ThenBy(c => c.PathKey, StringComparer.Ordinal);
        return matches.FirstOrDefault()?.Id;
    }

    /// <summary>Full-text search within an organisation. Each word matches as a prefix; all words must match.</summary>
    public async Task<List<(Guid DocId, string Snippet)>> SearchAsync(Guid organizationId, string query, int take, CancellationToken ct)
    {
        var words = Words().Matches(query).Select(m => m.Value).Take(8).ToList();
        if (words.Count == 0)
        {
            return [];
        }

        var match = string.Join(' ', words.Select(w => $"\"{w}\"*"));
        var org = organizationId.ToString();

        // \u0002 and \u0003 mark the matched words; the viewer turns them into highlights.
        var rows = await db.Database.SqlQuery<SearchRow>(
            $"SELECT \"DocId\", snippet(\"DocSearch\", 3, char(2), char(3), '…', 16) AS \"Snippet\" FROM \"DocSearch\" WHERE \"DocSearch\" MATCH {match} AND \"OrganizationId\" = {org} ORDER BY rank LIMIT {take}")
            .ToListAsync(ct);
        return [.. rows.Select(r => (Guid.Parse(r.DocId), r.Snippet))];
    }

    private async Task AddLinksAsync(Guid organizationId, Guid? fromProject, IReadOnlyList<WikiLink> links, Func<WikiLink, DocLink> create, CancellationToken ct) =>
        db.DocLinks.AddRange(await LinksAsync(organizationId, fromProject, links, create, ct));

    /// <summary>One link row per distinct target, resolved.</summary>
    private async Task<List<DocLink>> LinksAsync(Guid organizationId, Guid? fromProject, IReadOnlyList<WikiLink> links, Func<WikiLink, DocLink> create, CancellationToken ct)
    {
        var keys = links.Where(l => l.Key is not null).Select(l => l.Key!).Distinct(StringComparer.Ordinal).ToList();
        var targets = keys.Count > 0 ? await ResolveAsync(organizationId, keys, fromProject, ct) : [];
        // A task link points at its kanban (found by the key's prefix), so the kanban lists the doc among its backlinks.
        var prefixes = links.Select(l => l.TaskPrefix).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        var kanbans = prefixes.Count == 0 ? [] : await db.KanbanBoards.AsNoTracking()
            .Where(k => k.OrganizationId == organizationId && prefixes.Contains(k.KeyPrefix) && db.Docs.Any(d => d.Id == k.DocId && d.DeletedAt == null))
            .ToDictionaryAsync(k => k.KeyPrefix, k => k.DocId, StringComparer.Ordinal, ct);
        var unknownPrefixes = prefixes.Where(p => !kanbans.ContainsKey(p)).ToList();
        if (unknownPrefixes.Count > 0)
        {
            foreach (var (prefix, kanban) in await KanbansElsewhereAsync(organizationId, unknownPrefixes, ct))
            {
                kanbans[prefix] = kanban;
            }
        }

        var rows = new List<DocLink>();
        foreach (var link in links.DistinctBy(l => (l.Key, l.CommentId, l.TaskKey)).Take(500))
        {
            var row = create(link);
            row.TargetDocId = link.Key is not null ? targets.GetValueOrDefault(link.Key)
                : link.TaskPrefix is { } prefix && kanbans.TryGetValue(prefix, out var kanban) ? kanban : null;
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>For a vault: the kanbans with these key prefixes that its owner can see in their organisations (by name, first wins).</summary>
    internal async Task<Dictionary<string, Guid>> KanbansElsewhereAsync(Guid organizationId, IReadOnlyCollection<string> prefixes, CancellationToken ct)
    {
        var found = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var org in await VaultReach.OrganizationsAsync(db, organizationId, ct))
        {
            var visible = org.Scope.Filter(db.Docs).Where(d => d.DeletedAt == null).Select(d => d.Id);
            var kanbans = await db.KanbanBoards.AsNoTracking()
                .Where(k => k.OrganizationId == org.Id && prefixes.Contains(k.KeyPrefix) && visible.Contains(k.DocId))
                .Select(k => new { k.KeyPrefix, k.DocId })
                .ToListAsync(ct);
            foreach (var k in kanbans)
            {
                found.TryAdd(k.KeyPrefix, k.DocId);
            }
        }

        return found;
    }

    /// <summary>How a link to a task is stored: <c>task:web-12</c>, pointing at its kanban. <see cref="RelinkAsync"/> leaves these alone.</summary>
    public static string TaskLinkKey(string taskKey) => DocMarkdown.TaskPrefix + taskKey.ToLowerInvariant();

    private sealed record SearchRow(string DocId, string Snippet);

    [GeneratedRegex(@"[\p{L}\p{N}_]+")]
    private static partial Regex Words();
}

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Features.Issues;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Issues;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Kanban;

/// <summary>
/// What a sync changes, worked out from the kanban, the tracker and how both were after the last one (see <see cref="KanbanSync"/>).
/// Nothing here talks to the tracker or the database.
/// </summary>
internal static class KanbanMerge
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The fields synced, as both sides last agreed (stored per task as JSON).</summary>
    internal sealed record Fields(
        string Title, string Description, string Status, string? Assignee, string? Due, IReadOnlyList<string> Labels, string Priority, string Type,
        string? Parent, IReadOnlyList<string> Links)
    {
        public static Fields? Parse(string? json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<Fields>(json, Json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public string ToJson() => JsonSerializer.Serialize(this, Json);
    }

    /// <summary>The tracker's status id → the kanban's column id, from <see cref="KanbanBoard.StatusMap"/>.</summary>
    public static Dictionary<string, string> ParseStatusMap(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string WriteStatusMap(IReadOnlyDictionary<string, string> map) => JsonSerializer.Serialize(map, Json);

    /// <summary>A map from the tracker's statuses to columns: by name, else the first column of the same kind, else the first.</summary>
    public static Dictionary<string, string> DefaultStatusMap(IReadOnlyList<BoardStatus> statuses, IReadOnlyList<KanbanDoc.Column> columns)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var status in statuses)
        {
            var column = columns.FirstOrDefault(c => string.Equals(c.Name.Trim(), status.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? columns.FirstOrDefault(c => c.Category == status.Category) ?? (columns.Count > 0 ? columns[0] : null);
            if (column is not null)
            {
                map[status.Id] = column.Id;
            }
        }

        return map;
    }

    internal sealed class Plan
    {
        /// <summary>Kanban tasks to change: task id → the fields to write (from the tracker).</summary>
        public Dictionary<string, (KanbanDoc.Task Task, HashSet<string> Fields)> Local { get; } = new(StringComparer.Ordinal);

        public List<(KanbanDoc.Task Task, BoardIssue Issue)> NewTasks { get; } = [];

        public List<KanbanDoc.Relation> NewRelations { get; } = [];

        /// <summary>What each task's synced fields become, by task id.</summary>
        public Dictionary<string, Fields> Synced { get; } = new(StringComparer.Ordinal);

        /// <summary>The column each task the tracker moved (or brought in) goes in, by task id.</summary>
        public Dictionary<string, string> Columns { get; } = new(StringComparer.Ordinal);

        /// <summary>People by their tracker account.</summary>
        public Dictionary<string, Guid> PeopleByAccount { get; set; } = new(StringComparer.Ordinal);

        public int Pushed { get; set; }

        public int Created { get; set; }

        public string? Error { get; set; }
    }

    /// <summary>Who's who: each person's tracker account, both ways.</summary>
    internal sealed record People(Dictionary<Guid, string> AccountOf, Dictionary<string, Guid> PersonOf);

    internal sealed record SyncContext(
        KanbanDoc.State State, Dictionary<string, KanbanTask> Rows, IReadOnlyList<BoardStatus> Statuses, Dictionary<string, string> StatusMap, People People)
    {
        public KanbanDoc.Task? TaskOfIssue(BoardIssue issue) =>
            State.Tasks.Values.FirstOrDefault(t => t.ExtId == issue.Id) ?? State.Tasks.Values.FirstOrDefault(t => t.ExtKey == issue.Key);

        public KanbanDoc.Task? TaskOfKey(string? extKey) => extKey is null ? null : State.Tasks.Values.FirstOrDefault(t => t.ExtKey == extKey);

        /// <summary>The column an issue in this status goes in.</summary>
        public string ColumnOf(BoardIssue issue) =>
            StatusMap.TryGetValue(issue.StatusId, out var column) && State.Columns.Any(c => c.Id == column) ? column
            : (State.Columns.FirstOrDefault(c => c.Category == issue.StatusCategory) ?? State.Columns[0]).Id;

        /// <summary>The status a task in this column should be in: one mapped to it, else the first of the same kind.</summary>
        public string StatusOf(KanbanDoc.Task task, string? current)
        {
            var column = State.ColumnOf(task);
            if (column is null)
            {
                return current ?? "";
            }

            // Already in a status that goes in this column: leave it.
            if (current is not null && StatusMap.TryGetValue(current, out var mapped) && mapped == column.Id)
            {
                return current;
            }

            return StatusMap.FirstOrDefault(m => m.Value == column.Id).Key
                ?? Statuses.FirstOrDefault(s => s.Category == column.Category)?.Id ?? current ?? "";
        }

        /// <summary>The task's fields in the tracker's terms. An assignee with no account in the tracker counts as unchanged.</summary>
        public Fields Local(KanbanDoc.Task task, Fields? synced)
        {
            var first = task.AssigneeIds.FirstOrDefault();
            var assignee = first == Guid.Empty ? null
                : People.AccountOf.TryGetValue(first, out var account) ? account
                : synced?.Assignee;
            var parent = task.Parent is { } p && State.Tasks.TryGetValue(p, out var parentTask) ? parentTask.ExtKey : null;
            var links = State.Relations.Where(r => r.From == task.Id)
                .Select(r => State.Tasks.TryGetValue(r.To, out var other) && other.ExtKey is { } key ? $"{r.Type}:{key}" : null)
                .OfType<string>().Order(StringComparer.Ordinal).ToList();
            return new Fields(
                task.Title, task.Description.TrimEnd(), StatusOf(task, synced?.Status), assignee, task.Due, Labels(task.Tags), task.Priority, task.Type,
                parent, links);
        }
    }

    internal static List<string> Labels(IEnumerable<string> labels) =>
        [.. labels.Select(l => DocAppearance.NormalizeTag(l.Replace(' ', '-'), out _)).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    internal static Fields Remote(BoardIssue issue) => new(
        issue.Title, issue.Description.TrimEnd(), issue.StatusId, issue.AssigneeAccountId, issue.Due, Labels(issue.Labels),
        issue.Priority is { } p && KanbanDoc.Priorities.Contains(p) ? p : "medium", issue.Type, issue.ParentKey,
        [.. issue.Links.Where(l => l.Outward || l.Type == "relates").Select(l => $"{l.Type}:{l.OtherKey}").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]);

    internal static readonly string[] FieldNames = ["title", "description", "status", "assignee", "due", "labels", "priority", "type", "parent", "links"];

    internal static object? Get(Fields f, string name) => name switch
    {
        "title" => f.Title,
        "description" => f.Description,
        "status" => f.Status,
        "assignee" => f.Assignee,
        "due" => f.Due,
        "labels" => string.Join(',', f.Labels),
        "priority" => f.Priority,
        "type" => f.Type,
        "parent" => f.Parent,
        "links" => string.Join(',', f.Links),
        _ => null,
    };

    internal static bool Same(Fields? a, Fields b, string name) => a is not null && Equals(Get(a, name), Get(b, name));

    /* ------------------------------------------------------------------ from the tracker */

    internal static void Pull(Plan plan, SyncContext context, IReadOnlyList<BoardIssue> issues, string direction)
    {
        foreach (var issue in issues)
        {
            var remote = Remote(issue);
            var task = context.TaskOfIssue(issue);
            if (task is null)
            {
                if (context.State.Tasks.Count + plan.NewTasks.Count >= KanbanTaskQueries.MaxTasks)
                {
                    plan.Error ??= $"The kanban is full ({KanbanTaskQueries.MaxTasks} tasks): some issues weren't brought in.";
                    continue;
                }

                var created = new KanbanDoc.Task { Id = Guid.NewGuid().ToString() };
                plan.NewTasks.Add((created, issue));
                plan.Synced[created.Id] = remote;
                plan.Columns[created.Id] = context.ColumnOf(issue);
                continue;
            }

            var synced = Fields.Parse(context.Rows.GetValueOrDefault(task.Id)?.SyncedFields);
            var local = context.Local(task, synced);
            var localNewer = DateTime.TryParse(task.UpdatedAt, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var edited)
                && edited > issue.Updated;
            var take = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in FieldNames)
            {
                var remoteChanged = !Same(synced, remote, name);
                var localChanged = !Same(synced, local, name);
                if (Equals(Get(local, name), Get(remote, name)) || !remoteChanged)
                {
                    continue;
                }

                // Changed on both sides: the later edit wins. First sync of a pair (no record of either): the tracker's.
                if (!localChanged || synced is null || !localNewer || direction == KanbanSyncDirections.FromTracker)
                {
                    take.Add(name);
                }
            }

            if (take.Count > 0)
            {
                plan.Local[task.Id] = (task, take);
                if (take.Contains("status"))
                {
                    plan.Columns[task.Id] = context.ColumnOf(issue);
                }
            }

            // Fields taken from the tracker are synced as the tracker has them; the rest stay as last synced, so the push below
            // sees what changed here.
            plan.Synced[task.Id] = Merge(synced ?? local, remote, take);
        }
    }

    internal static Fields Merge(Fields local, Fields remote, HashSet<string> fromRemote) => new(
        fromRemote.Contains("title") ? remote.Title : local.Title,
        fromRemote.Contains("description") ? remote.Description : local.Description,
        fromRemote.Contains("status") ? remote.Status : local.Status,
        fromRemote.Contains("assignee") ? remote.Assignee : local.Assignee,
        fromRemote.Contains("due") ? remote.Due : local.Due,
        fromRemote.Contains("labels") ? remote.Labels : local.Labels,
        fromRemote.Contains("priority") ? remote.Priority : local.Priority,
        fromRemote.Contains("type") ? remote.Type : local.Type,
        fromRemote.Contains("parent") ? remote.Parent : local.Parent,
        fromRemote.Contains("links") ? remote.Links : local.Links);

    /// <summary>Copies the tracker's fields onto a task; returns the Yjs fields to write.</summary>
    internal static HashSet<string> Write(
        KanbanDoc.Task task, KanbanDoc.Task planned, string? column, Fields remote, HashSet<string> fields, KanbanDoc.State state, Dictionary<string, Guid> people)
    {
        var written = new HashSet<string>(StringComparer.Ordinal);
        if (fields.Contains("ext"))
        {
            (task.ExtId, task.ExtKey, task.ExtUrl) = (planned.ExtId, planned.ExtKey, planned.ExtUrl);
            written.UnionWith(["extId", "extKey", "extUrl"]);
        }

        if (fields.Contains("title") && remote.Title.Length > 0)
        {
            task.Title = remote.Title.Length > KanbanTask.MaxTitleLength ? remote.Title[..KanbanTask.MaxTitleLength] : remote.Title;
            written.Add("title");
        }

        if (fields.Contains("description"))
        {
            task.Description = remote.Description;
            written.Add("description");
        }

        if (fields.Contains("status") && column is not null && column != task.Column)
        {
            task.Column = column;
            task.Rank = Ranks.Between(state.Tasks.Values.Where(t => t.Column == task.Column && t.Id != task.Id).Select(t => t.Rank).DefaultIfEmpty("").Max(StringComparer.Ordinal), null);
            written.UnionWith(["column", "rank"]);
        }

        if (fields.Contains("assignee"))
        {
            task.Assignees = remote.Assignee is { } account && people.TryGetValue(account, out var person) ? [person.ToString()] : [];
            written.Add("assignees");
        }

        if (fields.Contains("due"))
        {
            task.Due = remote.Due;
            written.Add("due");
        }

        if (fields.Contains("labels"))
        {
            task.Tags = [.. remote.Labels];
            written.Add("tags");
        }

        if (fields.Contains("priority"))
        {
            task.Priority = remote.Priority;
            written.Add("priority");
        }

        if (fields.Contains("type"))
        {
            task.Type = remote.Type;
            written.Add("type");
        }

        if (fields.Contains("parent"))
        {
            task.Parent = remote.Parent is { } key ? state.Tasks.Values.FirstOrDefault(t => t.ExtKey == key)?.Id : null;
            written.Add("parent");
        }

        return written;
    }

    internal static void ApplyNewTasks(YDotNet.Document.Doc ydoc, KanbanDoc.State state, Plan plan, ReservedKeysResponse? keys, string now)
    {
        var people = plan.PeopleByAccount;
        for (var i = 0; i < plan.NewTasks.Count; i++)
        {
            var (task, issue) = plan.NewTasks[i];
            var remote = plan.Synced[task.Id];
            task.Key = $"{keys!.Prefix}-{keys.First + i}";
            task.Title = issue.Title.Length > 0 ? issue.Title : issue.Key;
            task.Description = remote.Description;
            task.Column = plan.Columns.GetValueOrDefault(task.Id) ?? state.Columns[0].Id;
            task.Rank = Ranks.Between(state.Tasks.Values.Where(t => t.Column == task.Column).Select(t => t.Rank).DefaultIfEmpty("").Max(StringComparer.Ordinal), null);
            task.Type = remote.Type;
            task.Priority = remote.Priority;
            task.Assignees = remote.Assignee is { } account && people.TryGetValue(account, out var person) ? [person.ToString()] : [];
            task.Tags = [.. remote.Labels];
            task.Due = remote.Due;
            task.ExtId = issue.Id;
            task.ExtKey = issue.Key;
            task.ExtUrl = issue.Url;
            task.CreatedAt = now;
            task.UpdatedAt = now;
            KanbanDoc.Insert(ydoc, task);
            state.Tasks[task.Id] = task;
        }

        // Parents and links once every new task is in.
        foreach (var (task, issue) in plan.NewTasks)
        {
            if (issue.ParentKey is { } parentKey && state.Tasks.Values.FirstOrDefault(t => t.ExtKey == parentKey) is { } parent)
            {
                task.Parent = parent.Id;
                KanbanDoc.Update(ydoc, task, ["parent"]);
            }

            AddRelations(ydoc, state, task, plan.Synced[task.Id], plan);
        }
    }

    /// <summary>The tracker's links from this task to others on the kanban that it doesn't have yet.</summary>
    internal static void AddRelations(YDotNet.Document.Doc ydoc, KanbanDoc.State state, KanbanDoc.Task task, Fields remote, Plan plan)
    {
        foreach (var link in remote.Links)
        {
            var (type, key) = (link[..link.IndexOf(':')], link[(link.IndexOf(':') + 1)..]);
            if (state.Tasks.Values.FirstOrDefault(t => t.ExtKey == key) is not { } other || other.Id == task.Id)
            {
                continue;
            }

            var exists = state.Relations.Concat(plan.NewRelations)
                .Any(r => r.Type == type && ((r.From == task.Id && r.To == other.Id) || (type == "relates" && r.From == other.Id && r.To == task.Id)));
            if (!exists)
            {
                plan.NewRelations.Add(new KanbanDoc.Relation(Guid.NewGuid().ToString(), task.Id, other.Id, type));
            }
        }
    }
}

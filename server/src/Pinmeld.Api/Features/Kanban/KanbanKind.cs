using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Kanban;

/// <summary>
/// Kanbans as docs: a new one gets its columns and the prefix of its tasks' keys, and when one changes its tasks are kept for
/// "My tasks", reminders and the tracker sync, and people assigned to them are told.
/// </summary>
internal sealed class KanbanKind(PinmeldDbContext db, NotificationService notifications) : IDocKind
{
    public string Kind => DocKinds.Kanban;

    public async Task StartAsync(Doc doc, CreateDocRequest request, CancellationToken ct)
    {
        doc.State = KanbanDoc.InitialState();
        doc.Content = "## To do\n\n## In progress\n\n## Done\n";
        db.KanbanBoards.Add(new KanbanBoard
        {
            DocId = doc.Id, OrganizationId = doc.OrganizationId,
            KeyPrefix = request.KeyPrefix?.Trim().ToUpperInvariant() is { Length: > 0 } prefix
                ? prefix
                : await FreePrefixAsync(db, doc.OrganizationId, KanbanBoard.PrefixFrom(doc.Title), ct),
        });
    }

    public async Task<Func<Guid, CancellationToken, Task>?> ChangedAsync(Doc doc, byte[] state, DateTime now, CancellationToken ct)
    {
        var assigned = await KanbanIndexer.IndexAsync(db, doc, state, now, ct);
        return assigned.Count == 0 ? null : (changedBy, token) => notifications.TasksAssignedAsync(doc, assigned, changedBy, token);
    }

    /// <summary><paramref name="wanted"/>, or with a number after it (<c>WEB2</c>) if another kanban in the organisation has it.</summary>
    internal static async Task<string> FreePrefixAsync(PinmeldDbContext db, Guid orgId, string wanted, CancellationToken ct)
    {
        var taken = await db.KanbanBoards.AsNoTracking().Where(k => k.OrganizationId == orgId).Select(k => k.KeyPrefix).ToListAsync(ct);
        if (!taken.Contains(wanted))
        {
            return wanted;
        }

        for (var n = 2; ; n++)
        {
            var candidate = wanted[..Math.Min(wanted.Length, KanbanBoard.MaxKeyPrefixLength - n.ToString(System.Globalization.CultureInfo.InvariantCulture).Length)] + n;
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }
}

using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Docs;

/// <summary>A doc's activity over the last <paramref name="Days"/> days: how many times people opened it and edited it.</summary>
/// <param name="Views">Opens, counting each person once a day.</param>
/// <param name="Edits">Edits, counting each person once a day.</param>
public sealed record DocActivityResponse(int Views, int Edits, int Days = DocActivity.WindowDays);

/// <summary>
/// Counts how busy each doc is, anonymously: day totals of the people who opened it and who edited it, with nothing kept
/// about who. Who has already been counted today is remembered only in memory (so a restart may count someone twice).
/// </summary>
internal sealed class DocActivity(TimeProvider clock)
{
    /// <summary>The days shown as a doc's activity, today included.</summary>
    public const int WindowDays = 7;

    private readonly ConcurrentDictionary<(Guid DocId, Guid UserId, bool Edit), DateOnly> _counted = new();
    private DateOnly _countedDay;

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    /// <summary>The first day of the window that ends today.</summary>
    public DateOnly WindowStart => Today.AddDays(1 - WindowDays);

    /// <summary>Counts an open of the doc, unless this person has already been counted for it today.</summary>
    public Task ViewedAsync(PinmeldDbContext db, Guid docId, Guid userId, CancellationToken ct) => CountAsync(db, docId, userId, edit: false, ct);

    /// <summary>Counts an edit of the doc, unless this person has already been counted for editing it today.</summary>
    public Task EditedAsync(PinmeldDbContext db, Guid docId, Guid userId, CancellationToken ct) => CountAsync(db, docId, userId, edit: true, ct);

    /// <summary>One doc's activity over the window.</summary>
    public async Task<DocActivityResponse> OfAsync(PinmeldDbContext db, Guid docId, CancellationToken ct) =>
        (await OfAsync(db, [docId], ct)).GetValueOrDefault(docId) ?? new DocActivityResponse(0, 0);

    /// <summary>Docs' activity over the window; docs with none are left out.</summary>
    public async Task<Dictionary<Guid, DocActivityResponse>> OfAsync(PinmeldDbContext db, IReadOnlyCollection<Guid> docIds, CancellationToken ct)
    {
        var from = WindowStart;
        var rows = await db.DocActivityDays.AsNoTracking().Where(a => a.Day >= from && docIds.Contains(a.DocId))
            .GroupBy(a => a.DocId)
            .Select(g => new { DocId = g.Key, Views = g.Sum(a => a.Views), Edits = g.Sum(a => a.Edits) })
            .ToListAsync(ct);
        return rows.ToDictionary(r => r.DocId, r => new DocActivityResponse(r.Views, r.Edits));
    }

    private async Task CountAsync(PinmeldDbContext db, Guid docId, Guid userId, bool edit, CancellationToken ct)
    {
        var today = Today;
        if (_countedDay != today)
        {
            // A new day: everyone can be counted again.
            _countedDay = today;
            foreach (var (old, day) in _counted)
            {
                if (day != today)
                {
                    _counted.TryRemove(old, out _);
                }
            }
        }

        var key = (docId, userId, edit);
        if (_counted.TryGetValue(key, out var counted) && counted == today)
        {
            return;
        }

        _counted[key] = today;
        try
        {
            await AddAsync(db, docId, today, edit, ct);
        }
        catch
        {
            // Not counted after all, so the next one tries again.
            _counted.TryRemove(key, out _);
            throw;
        }
    }

    private static async Task AddAsync(PinmeldDbContext db, Guid docId, DateOnly day, bool edit, CancellationToken ct)
    {
        if (await IncrementAsync(db, docId, day, edit, ct) > 0)
        {
            return;
        }

        // The doc's first activity today: a new row, and its rows too old to show go.
        await db.DocActivityDays.Where(a => a.DocId == docId && a.Day < day.AddDays(-DocActivityDay.KeepDays)).ExecuteDeleteAsync(ct);
        var row = new DocActivityDay { DocId = docId, Day = day, Views = edit ? 0 : 1, Edits = edit ? 1 : 0 };
        db.DocActivityDays.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Someone else added today's row first (or the doc has just been deleted): add to theirs.
            db.Entry(row).State = EntityState.Detached;
            await IncrementAsync(db, docId, day, edit, ct);
        }
    }

    private static Task<int> IncrementAsync(PinmeldDbContext db, Guid docId, DateOnly day, bool edit, CancellationToken ct) =>
        edit
            ? db.DocActivityDays.Where(a => a.DocId == docId && a.Day == day).ExecuteUpdateAsync(u => u.SetProperty(a => a.Edits, a => a.Edits + 1), ct)
            : db.DocActivityDays.Where(a => a.DocId == docId && a.Day == day).ExecuteUpdateAsync(u => u.SetProperty(a => a.Views, a => a.Views + 1), ct);
}

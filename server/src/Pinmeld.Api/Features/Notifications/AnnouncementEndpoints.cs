using System.ComponentModel.DataAnnotations;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Notifications;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Notifications;

/// <param name="ProjectId">The product it's for; null for the whole organisation.</param>
/// <param name="Read">Whether you've dismissed it (it no longer shows at the top for you). Never for one that can't be dismissed.</param>
/// <param name="Dismissable">Whether people can close it; when not, it shows until it ends and isn't counted as unread.</param>
public sealed record AnnouncementResponse(
    Guid Id, Guid OrganizationId, string OrganizationName, Guid? ProjectId, string? ProjectName, string Title, string Body, string? Link,
    [property: AllowedValues(AnnouncementTones.Info, AnnouncementTones.Warning, AnnouncementTones.Success)] string Tone,
    DateTime StartsAt, DateTime? EndsAt,
    [property: AllowedValues(AnnouncementStatuses.Scheduled, AnnouncementStatuses.Live, AnnouncementStatuses.Ended)] string Status,
    NotificationActor? Author, bool Read, bool Dismissable);

/// <param name="StartsAt">When it starts showing; leave out for now.</param>
/// <param name="EndsAt">When it stops showing; leave out to show it until it's removed.</param>
/// <param name="Dismissable">Whether people can close it (the default).</param>
public sealed record CreateAnnouncementRequest(
    string Title, string? Body, string? Link, string? Tone, Guid? ProjectId, DateTime? StartsAt, DateTime? EndsAt, bool Dismissable = true);

/// <param name="ClearEndsAt">Show it until it's removed.</param>
/// <param name="EndNow">Stop showing it now (keeps it in the list, ended).</param>
public sealed record UpdateAnnouncementRequest(
    string? Title, string? Body, string? Link, string? Tone, DateTime? StartsAt, DateTime? EndsAt, bool ClearEndsAt = false, bool EndNow = false,
    bool? Dismissable = null);

public static class AnnouncementStatuses
{
    public const string Scheduled = "scheduled";
    public const string Live = "live";
    public const string Ended = "ended";
}

/// <summary>
/// Announcements: notices across the top of the web app and under the bell, between a start and an optional end, until each
/// person dismisses them. Organisation Admins announce to everyone in the organisation; product Managers (and Admins) to
/// everyone who can see a product. Dismissing is marking read in the inbox (<c>POST /api/notifications/read</c>).
/// </summary>
internal static class AnnouncementEndpoints
{
    private const int MaxEnded = 50;

    public static IEndpointRouteBuilder MapAnnouncementEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/orgs/{orgId:guid}/announcements").WithTags("Notifications").RequireAuthorization();
        group.MapGet("/", ListAsync).Produces<List<AnnouncementResponse>>()
            .WithSummary("The announcements you can change: the whole organisation's (Admins) and your products' (their Managers); scheduled, live and recently ended");
        group.MapPost("/", CreateAsync).Produces<AnnouncementResponse>(StatusCodes.Status201Created).WithSummary("Announce something, now or later");
        group.MapPatch("/{id:guid}", UpdateAsync).Produces<AnnouncementResponse>().WithSummary("Change, reschedule or end an announcement");
        group.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent);
        return app;
    }

    /* ------------------------------------------------------------------ for the inbox */

    /// <summary>The live announcements <paramref name="userId"/> gets (in their organisations, and products they can see), newest first.</summary>
    public static async Task<List<AnnouncementResponse>> LiveForAsync(PinmeldDbContext db, AccessService access, Guid userId, DateTime now, CancellationToken ct)
    {
        var orgIds = await db.OrganizationMembers.AsNoTracking().Where(m => m.UserId == userId).Select(m => m.OrganizationId).ToListAsync(ct);
        var live = await db.Announcements.AsNoTracking()
            .Where(a => orgIds.Contains(a.OrganizationId) && a.StartsAt <= now && (a.EndsAt == null || a.EndsAt > now))
            .ToListAsync(ct);
        if (live.Count == 0)
        {
            return [];
        }

        var visible = new HashSet<Guid>();
        foreach (var orgId in live.Where(a => a.ProjectId is not null).Select(a => a.OrganizationId).Distinct())
        {
            visible.UnionWith((await access.GetProjectRolesAsync(orgId.AsOrganization(), ct)).Keys);
        }

        live = [.. live.Where(a => a.ProjectId is not { } p || visible.Contains(p)).OrderByDescending(a => a.StartsAt)];
        var ids = live.Select(a => a.Id).ToList();
        var dismissed = await db.AnnouncementDismissals.AsNoTracking().Where(d => d.UserId == userId && ids.Contains(d.AnnouncementId))
            .Select(d => d.AnnouncementId).ToListAsync(ct);
        return await ToResponsesAsync(db, live, [.. dismissed], now, ct);
    }

    /// <summary>Dismisses, for <paramref name="userId"/>, those of <paramref name="ids"/> (or, with null, every live one) that they get.</summary>
    public static async Task DismissAsync(PinmeldDbContext db, AccessService access, Guid userId, IReadOnlyCollection<Guid>? ids, DateTime now, CancellationToken ct)
    {
        var live = await LiveForAsync(db, access, userId, now, ct);
        var dismiss = live.Where(a => a.Dismissable && !a.Read && (ids is null || ids.Contains(a.Id))).Select(a => a.Id).ToList();
        if (dismiss.Count == 0)
        {
            return;
        }

        db.AnnouncementDismissals.AddRange(dismiss.Select(id => new AnnouncementDismissal { AnnouncementId = id, UserId = userId, DismissedAt = now }));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Dismissed twice at once (two tabs): it's dismissed either way.
        }
    }

    /* ------------------------------------------------------------------ managing */

    private static async Task<IResult> ListAsync(Guid orgId, AccessService access, PinmeldDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var role = await access.GetOrganizationRoleAsync(orgId.AsOrganization(), ct);
        if (role is null)
        {
            return TypedResults.NotFound();
        }

        var managed = await ManagedProjectsAsync(orgId, access, ct);
        var wholeOrg = role.Value.Grants(Permission.Announce);
        if (!wholeOrg && managed.Count == 0)
        {
            return AccessResult.Forbidden(role.Value, orgId).Denied!;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var query = db.Announcements.AsNoTracking()
            .Where(a => a.OrganizationId == orgId && (wholeOrg || (a.ProjectId != null && managed.Contains(a.ProjectId.Value))));
        var current = await query.Where(a => a.EndsAt == null || a.EndsAt > now).OrderBy(a => a.StartsAt).ToListAsync(ct);
        var ended = await query.Where(a => a.EndsAt != null && a.EndsAt <= now).OrderByDescending(a => a.EndsAt).Take(MaxEnded).ToListAsync(ct);
        return TypedResults.Ok(await ToResponsesAsync(db, [.. current, .. ended], [], now, ct));
    }

    private static async Task<IResult> CreateAsync(
        Guid orgId, CreateAnnouncementRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, AuditLog audit, TimeProvider clock,
        CancellationToken ct)
    {
        if (await CheckAsync(orgId, request.ProjectId, access, db, ct) is { } denied)
        {
            return denied;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var startsAt = request.StartsAt is { } s ? Utc(s) : now;
        var endsAt = request.EndsAt is { } e ? Utc(e) : (DateTime?)null;
        if (Validate(request.Title, request.Body, request.Link, request.Tone, startsAt, endsAt) is { } invalid)
        {
            return invalid;
        }

        if (endsAt is { } end && end <= now)
        {
            return Invalid("endsAt", "Choose an end that's still to come.");
        }

        var announcement = new Announcement
        {
            OrganizationId = orgId,
            ProjectId = request.ProjectId,
            Title = request.Title.Trim(),
            Body = (request.Body ?? "").Trim(),
            Link = Link(request.Link),
            Tone = request.Tone ?? AnnouncementTones.Info,
            Dismissable = request.Dismissable,
            StartsAt = startsAt,
            EndsAt = endsAt,
            CreatedByUserId = currentUser.Id!.Value,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Announcements.Add(announcement);
        audit.Record(AuditActions.AnnouncementCreated, orgId, "announcement", announcement.Id,
            new { announcement.Title, announcement.ProjectId, announcement.StartsAt, announcement.EndsAt });
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/orgs/{orgId}/announcements/{announcement.Id}", (await ToResponsesAsync(db, [announcement], [], now, ct))[0]);
    }

    private static async Task<IResult> UpdateAsync(
        Guid orgId, Guid id, UpdateAnnouncementRequest request, AccessService access, PinmeldDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var announcement = await db.Announcements.SingleOrDefaultAsync(a => a.Id == id && a.OrganizationId == orgId, ct);
        if (announcement is null)
        {
            return TypedResults.NotFound();
        }

        if (await CheckAsync(orgId, announcement.ProjectId, access, db, ct) is { } denied)
        {
            return denied;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var title = request.Title ?? announcement.Title;
        var body = request.Body ?? announcement.Body;
        var link = request.Link ?? announcement.Link;
        var tone = request.Tone ?? announcement.Tone;
        var startsAt = request.StartsAt is { } s ? Utc(s) : announcement.StartsAt;
        var endsAt = request.EndNow ? now : request.ClearEndsAt ? null : request.EndsAt is { } e ? Utc(e) : announcement.EndsAt;
        if (request.EndNow && startsAt > now)
        {
            startsAt = now; // ending one that hasn't started: it just never shows
        }

        if (Validate(title, body, link, tone, startsAt, endsAt) is { } invalid)
        {
            return invalid;
        }

        announcement.Title = title.Trim();
        announcement.Body = body.Trim();
        announcement.Link = Link(link);
        announcement.Tone = tone;
        announcement.Dismissable = request.Dismissable ?? announcement.Dismissable;
        announcement.StartsAt = startsAt;
        announcement.EndsAt = endsAt;
        announcement.UpdatedAt = now;
        audit.Record(AuditActions.AnnouncementUpdated, orgId, "announcement", announcement.Id,
            new { announcement.Title, announcement.StartsAt, announcement.EndsAt, request.EndNow });
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok((await ToResponsesAsync(db, [announcement], [], now, ct))[0]);
    }

    private static async Task<IResult> DeleteAsync(Guid orgId, Guid id, AccessService access, PinmeldDbContext db, AuditLog audit, CancellationToken ct)
    {
        var announcement = await db.Announcements.SingleOrDefaultAsync(a => a.Id == id && a.OrganizationId == orgId, ct);
        if (announcement is null)
        {
            return TypedResults.NotFound();
        }

        if (await CheckAsync(orgId, announcement.ProjectId, access, db, ct) is { } denied)
        {
            return denied;
        }

        db.Announcements.Remove(announcement);
        audit.Record(AuditActions.AnnouncementDeleted, orgId, "announcement", announcement.Id, new { announcement.Title });
        await db.SaveChangesAsync(ct);
        return TypedResults.NoContent();
    }

    /* ------------------------------------------------------------------ helpers */

    /// <summary>Null if the caller may announce to the whole organisation (no product) or to <paramref name="projectId"/>; else the refusal.</summary>
    private static async Task<IResult?> CheckAsync(Guid orgId, Guid? projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        if (projectId is not { } p)
        {
            var org = await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.Announce, ct);
            return org.Denied;
        }

        // First whether they're in the organisation at all: which products it has is nobody else's business.
        if (await access.CheckOrganizationAsync(orgId.AsOrganization(), Permission.View, ct) is { Denied: { } outsider })
        {
            return outsider;
        }

        if (!await db.Projects.AnyAsync(x => x.Id == p && x.OrganizationId == orgId, ct))
        {
            return Invalid("projectId", "That product isn't in this organisation.");
        }

        return (await access.CheckProjectAsync(p.AsProduct(), Permission.Announce, ct)).Denied;
    }

    private static async Task<List<Guid>> ManagedProjectsAsync(Guid orgId, AccessService access, CancellationToken ct) =>
        [.. (await access.GetProjectRolesAsync(orgId.AsOrganization(), ct)).Where(r => r.Value.Grants(Permission.Announce)).Select(r => r.Key)];

    private static async Task<List<AnnouncementResponse>> ToResponsesAsync(
        PinmeldDbContext db, IReadOnlyList<Announcement> rows, HashSet<Guid> read, DateTime now, CancellationToken ct)
    {
        var orgIds = rows.Select(a => a.OrganizationId).Distinct().ToList();
        var projectIds = rows.Select(a => a.ProjectId).OfType<Guid>().Distinct().ToList();
        var authorIds = rows.Select(a => a.CreatedByUserId).Distinct().ToList();
        var orgs = await db.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name, ct);
        var projects = await db.Projects.AsNoTracking().Where(p => projectIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var authors = await db.Users.AsNoTracking().Where(u => authorIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new NotificationActor(u.Id, u.PreferredName ?? u.DisplayName, u.DisplayName), ct);
        return [.. rows.Select(a => new AnnouncementResponse(
            a.Id, a.OrganizationId, orgs.GetValueOrDefault(a.OrganizationId, ""), a.ProjectId, a.ProjectId is { } p ? projects.GetValueOrDefault(p) : null,
            a.Title, a.Body, a.Link, a.Tone, a.StartsAt, a.EndsAt,
            a.StartsAt > now ? AnnouncementStatuses.Scheduled : a.IsLive(now) ? AnnouncementStatuses.Live : AnnouncementStatuses.Ended,
            authors.GetValueOrDefault(a.CreatedByUserId), a.Dismissable && read.Contains(a.Id), a.Dismissable))];
    }

    private static IResult? Validate(string? title, string? body, string? link, string? tone, DateTime startsAt, DateTime? endsAt)
    {
        var t = (title ?? "").Trim();
        if (t.Length is 0 or > 120)
        {
            return Invalid("title", "Give it a title of up to 120 characters.");
        }

        if ((body ?? "").Trim().Length > 600)
        {
            return Invalid("body", "Keep the text to 600 characters.");
        }

        if (!string.IsNullOrWhiteSpace(link) && Link(link) is null)
        {
            return Invalid("link", "Use an https:// address, or one in Pinmeld starting with /.");
        }

        if (tone is not null && !AnnouncementTones.All.Contains(tone))
        {
            return Invalid("tone", $"Tone must be one of: {string.Join(", ", AnnouncementTones.All)}.");
        }

        if (endsAt is { } end && end <= startsAt)
        {
            return Invalid("endsAt", "The end must come after the start.");
        }

        return null;
    }

    /// <summary>An https:// address, or a path in the app (<c>/orgs/…</c>); null for none or anything else.</summary>
    private static string? Link(string? link)
    {
        var l = (link ?? "").Trim();
        if (l.Length is 0 or > 500)
        {
            return null;
        }

        if (l.StartsWith('/') && !l.StartsWith("//", StringComparison.Ordinal) && !l.Contains('\\'))
        {
            return l;
        }

        return Uri.TryCreate(l, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.UserInfo.Length == 0 ? u.ToString() : null;
    }

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private static IResult Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

/// <summary>
/// The moments announcements start and stop showing. Time passing changes the inbox with no write to flag it, so the inbox's
/// change stamp adds how many of these have passed: a scheduled announcement shows on the next check, not up to
/// <see cref="Hosting.ChangeStamp.Lifetime"/> later. Reloaded only after a write that could change them.
/// </summary>
internal sealed class AnnouncementSchedule(ChangeClock changes)
{
    private sealed record Loaded(long Version, DateTime[] Moments);

    private Loaded _loaded = new(-1, []);

    public async ValueTask<long> PassedAsync(PinmeldDbContext db, DateTime now, CancellationToken ct)
    {
        var loaded = Volatile.Read(ref _loaded);
        var version = changes.Version(ChangeAreas.Notifications);
        if (loaded.Version != version)
        {
            var rows = await db.Announcements.AsNoTracking().Where(a => a.StartsAt > now || a.EndsAt > now)
                .Select(a => new { a.StartsAt, a.EndsAt }).ToListAsync(ct);
            loaded = new Loaded(version, [.. rows.SelectMany(r => new[] { r.StartsAt, r.EndsAt ?? DateTime.MaxValue }).Where(m => m > now)]);
            Volatile.Write(ref _loaded, loaded);
        }

        return loaded.Moments.Count(m => m <= now);
    }
}

using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Api.Features.Kanban;
using Pinmeld.Api.Features.SiteMaps;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Organizations;
using Pinmeld.Domain.Projects;
using Pinmeld.Domain.Settings;
using Pinmeld.Domain.Users;
using Pinmeld.Infrastructure.Persistence;
using YDotNet.Document.Cells;

namespace Pinmeld.Api.Demo;

/// <summary>
/// Builds the demo organisation and its sample data, and wipes it for the daily reset. Everyone who has signed in is put
/// back in it: instance administrators as Owners, everyone else as a Commenter in the "Demo visitors" team, which has
/// Commenter access to the demo product.
/// </summary>
internal sealed partial class DemoSeeder(
    PinmeldDbContext db, DemoPolicy policy, DocIndexer indexer, KanbanEditor kanbans, DocEditBuffer edits, DemoDocGuard guard,
    IHubContext<DocsHub> docsHub, Features.Media.IMediaStore media, SiteMapSecrets siteMapSecrets, TimeProvider clock, ILogger<DemoSeeder> logger)
{
    /// <summary>The people the sample comments and docs are by. They have no sign-in, so nobody can be them.</summary>
    private static readonly (Guid Id, string Name)[] SampleAuthors =
    [
        (Guid.Parse("0193d000-0000-7000-8000-00000000de10"), "Pinmeld team"),
        (Guid.Parse("0193d000-0000-7000-8000-00000000de11"), "Riley (sample)"),
    ];

    /// <summary>One build or reset at a time: the daily one, a retry, and an administrator's could otherwise meet.</summary>
    private static readonly SemaphoreSlim Building = new(1, 1);

    private static Guid Team => SampleAuthors[0].Id;

    private static Guid Riley => SampleAuthors[1].Id;

    /// <summary>Puts a person who just signed in into the demo organisation, if they aren't in it yet.</summary>
    public static async Task JoinAsync(PinmeldDbContext db, User user, List<OrganizationMember> memberships, DateTime now, CancellationToken ct)
    {
        if (memberships.Exists(m => m.OrganizationId == DemoPolicy.OrganizationId)
            || !await db.Organizations.AnyAsync(o => o.Id == DemoPolicy.OrganizationId, ct))
        {
            return;
        }

        var admin = user.IsSystemAdmin;
        db.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = DemoPolicy.OrganizationId, UserId = user.Id, Role = admin ? Role.Owner : Role.Commenter, JoinedAt = now,
        });
        if (!admin && !await db.TeamMembers.AnyAsync(t => t.TeamId == DemoPolicy.VisitorsTeamId && t.UserId == user.Id, ct))
        {
            db.TeamMembers.Add(new TeamMember { TeamId = DemoPolicy.VisitorsTeamId, UserId = user.Id, AddedAt = now });
        }
    }

    /// <summary>
    /// Builds the demo organisation unless it was built, to the end, at <paramref name="since"/> or later. One that's
    /// missing is built; one that's older, or that a failed build left without some of its samples, is wiped and built afresh.
    /// </summary>
    /// <returns>Whether it was built now.</returns>
    public async Task<bool> EnsureAsync(DateTime since, CancellationToken ct)
    {
        await Building.WaitAsync(ct);
        try
        {
            var exists = await db.Organizations.AnyAsync(o => o.Id == DemoPolicy.OrganizationId, ct);
            if (exists && await db.InstanceSettings.AnyAsync(s => s.Key == InstanceSetting.DemoBuilt && s.UpdatedAt >= since, ct))
            {
                return false;
            }

            await (exists ? WipeAndSeedAsync(ct) : SeedAsync(ct));
            return true;
        }
        finally
        {
            Building.Release();
        }
    }

    /// <summary>Wipes the demo organisation (comments, docs, kanbans, boards, files) and builds it afresh.</summary>
    public async Task ResetAsync(CancellationToken ct)
    {
        await Building.WaitAsync(ct);
        try
        {
            await WipeAndSeedAsync(ct);
        }
        finally
        {
            Building.Release();
        }
    }

    private async Task WipeAndSeedAsync(CancellationToken ct)
    {
        await edits.FlushAsync(ct);
        var docIds = await db.Docs.Where(d => d.OrganizationId == DemoPolicy.OrganizationId).Select(d => d.Id).ToListAsync(ct);
        var files = await db.StoredObjects.Where(o => o.OrganizationId == DemoPolicy.OrganizationId).Select(o => o.StorageKey).ToListAsync(ct);

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await ForgetBuiltAsync(ct);
            await db.StoredObjects.Where(o => o.OrganizationId == DemoPolicy.OrganizationId).ExecuteDeleteAsync(ct);
            await db.Organizations.Where(o => o.Id == DemoPolicy.OrganizationId).ExecuteDeleteAsync(ct); // the rest cascades
            await ForgetAsync(ct);
            await tx.CommitAsync(ct);
        }

        db.ChangeTracker.Clear();
        guard.Clear();
        foreach (var key in files)
        {
            try
            {
                await media.DeleteAsync(key, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogFileNotDeleted(e, key);
            }
        }

        // Anyone still editing a doc that's gone: tell them, so their editor stops and offers to reload.
        foreach (var docId in docIds)
        {
            await docsHub.Clients.Group(DocsHub.Group(docId)).SendAsync("closed", docId, "The demo was reset. Reload to see today's copy.", ct);
        }

        await SeedAsync(ct);
    }

    /// <summary>
    /// Deletes visitors who haven't been back for a while (now that the demo organisation is gone, nothing of theirs is
    /// left but the account), and audit entries older than the demo keeps them.
    /// </summary>
    private async Task ForgetAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var options = policy.Options;
        var sampleIds = SampleAuthors.Select(a => a.Id).ToList();
        var cutoff = now.AddDays(-options.ForgetVisitorsAfterDays);
        var stale = db.Users.Where(u => !u.IsSystemAdmin && !sampleIds.Contains(u.Id) && u.LastSignInAt < cutoff
            && !db.OrganizationMembers.Any(m => m.UserId == u.Id));
        await db.Invitations.Where(i => stale.Any(u => u.Id == i.InvitedByUserId)).ExecuteDeleteAsync(ct);
        var forgotten = await stale.ExecuteDeleteAsync(ct);

        var keepFrom = now.AddDays(-options.KeepAuditDays);
        var pruned = await db.AuditEvents.Where(a => a.OccurredAt < keepFrom).ExecuteDeleteAsync(ct);
        LogForgot(forgotten, pruned);
    }

    /// <summary>Visitors are guests to each other: whatever name or picture an account had before the demo, it goes.</summary>
    private async Task MakeGuestsAsync(CancellationToken ct)
    {
        var sampleIds = SampleAuthors.Select(a => a.Id).ToList();
        foreach (var user in await db.Users.Where(u => !u.IsSystemAdmin && !sampleIds.Contains(u.Id)).ToListAsync(ct))
        {
            var guest = DemoPolicy.GuestName(user.Id);
            if (user.DisplayName != guest || user.PreferredName is not null || user.AvatarUrl is not null)
            {
                user.DisplayName = guest;
                user.PreferredName = null;
                user.AvatarUrl = null;
            }
        }
    }

    private Task<int> ForgetBuiltAsync(CancellationToken ct) =>
        db.InstanceSettings.Where(s => s.Key == InstanceSetting.DemoBuilt).ExecuteDeleteAsync(ct);

    private async Task SeedAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await ForgetBuiltAsync(ct);
        var options = policy.Options;
        await MakeGuestsAsync(ct);

        foreach (var (id, name) in SampleAuthors)
        {
            if (!await db.Users.AnyAsync(u => u.Id == id, ct))
            {
                db.Users.Add(new User { Id = id, Email = $"sample-{id:N}@demo.pinmeld.invalid", DisplayName = name, EmailNotifications = false, CreatedAt = now });
            }
        }

        db.Organizations.Add(new Organization { Id = DemoPolicy.OrganizationId, Name = options.OrganizationName, DefaultRole = Role.Commenter, CreatedAt = now });
        db.Projects.Add(new Project { Id = DemoPolicy.ProductId, OrganizationId = DemoPolicy.OrganizationId, Name = options.ProductName, CreatedAt = now });
        db.Teams.Add(new Team { Id = DemoPolicy.VisitorsTeamId, OrganizationId = DemoPolicy.OrganizationId, Name = "Demo visitors" });
        db.AccessGrants.Add(new AccessGrant
        {
            OrganizationId = DemoPolicy.OrganizationId, ResourceType = AccessResourceType.Project, ResourceId = DemoPolicy.ProductId,
            PrincipalType = AccessPrincipalType.Team, PrincipalId = DemoPolicy.VisitorsTeamId, Role = Role.Commenter, CreatedAt = now,
        });
        AddGuideProduct(now);

        var people = await db.Users.Where(u => !u.IsDisabled).Select(u => new { u.Id, u.IsSystemAdmin }).ToListAsync(ct);
        foreach (var person in people)
        {
            var sample = Array.Exists(SampleAuthors, a => a.Id == person.Id);
            var role = person.IsSystemAdmin ? Role.Owner : person.Id == Team ? Role.Admin : Role.Commenter;
            db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = DemoPolicy.OrganizationId, UserId = person.Id, Role = role, JoinedAt = now });
            if (!person.IsSystemAdmin && !sample)
            {
                db.TeamMembers.Add(new TeamMember { TeamId = DemoPolicy.VisitorsTeamId, UserId = person.Id, AddedAt = now });
            }
        }

        db.TeamMembers.Add(new TeamMember { TeamId = DemoPolicy.VisitorsTeamId, UserId = Riley, AddedAt = now });
        SeedNotice(now);

        await db.SaveChangesAsync(ct);
        await SeedCommentsAsync(now, ct);
        await SeedDocsAsync(now, ct);

        // Last: everything above is in. If any of it fails, this is missing, and a retry or the next start builds it again.
        var builtAt = clock.GetUtcNow().UtcDateTime;
        db.InstanceSettings.Add(new InstanceSetting { Key = InstanceSetting.DemoBuilt, Value = "true", UpdatedAt = builtAt });
        await db.SaveChangesAsync(ct);
        var next = policy.NextReset(now);
        LogBuilt(people.Count, next);
    }

    private async Task SeedCommentsAsync(DateTime now, CancellationToken ct)
    {
        if (policy.PracticePages.Count == 0 || LivePageUrl.Normalize(policy.PracticePages[0], false, false) is not { } page)
        {
            return;
        }

        var comments = new (Guid Author, string Selector, string Tag, string Text, AnnotationKind Kind, object Geometry, string Color, string Body, (Guid Author, string Body)[] Replies)[]
        {
            (Team, "#try-title", "h1", "Try Pinmeld on this page", AnnotationKind.Pin, new { kind = "Pin", point = new { x = 0.02, y = 0.5 } }, "#7c3aed",
                "👋 Welcome! This is a real comment, stored on the demo server. Click it to open the thread, then reply below.",
                [(Riley, "Hi! Replies show up live for everyone on the page."), (Team, "You can resolve a thread when it's sorted, too.")]),
            (Riley, "#practice-buy", "button", "Add to basket", AnnotationKind.Element, new { kind = "Element" }, "#ef4444",
                "This button doesn't do anything when I click it. Expected the basket count to go up. The recording, screenshot and console error (under Page details) came with this comment.",
                [(Team, "Confirmed on Chrome and Firefox. Looks like the click handler never fires.")]),
            (Riley, "#practice-price", "p", "$129", AnnotationKind.Rect, new { kind = "Rect", from = new { x = -0.05, y = -0.2 }, to = new { x = 1.05, y = 1.2 } }, "#f59e0b",
                "Shouldn't this show the sale price as well? The banner says 25% off.", []),
            (Team, "#practice-copy", "p", "", AnnotationKind.Arrow, new { kind = "Arrow", from = new { x = 1.1, y = -0.6 }, to = new { x = 0.9, y = 0.3 } }, "#2563eb",
                "Typo here: \"recieve\" should be \"receive\". Try pinning your own comment on another typo!", []),
        };

        var at = now.AddMinutes(-comments.Length * 10);
        var created = new List<Annotation>();
        foreach (var c in comments)
        {
            at = at.AddMinutes(5);
            var annotation = new Annotation
            {
                PageUrl = page, ProjectId = DemoPolicy.ProductId, OrganizationId = DemoPolicy.OrganizationId, AuthorUserId = c.Author,
                Kind = c.Kind, Body = c.Body, Color = c.Color, ViewportWidth = 1280, CreatedAt = at, UpdatedAt = at,
                Anchor = JsonSerializer.Serialize(new
                {
                    element = new { path = new[] { c.Selector }, xpath = (string?)null, tag = c.Tag, text = c.Text, box = new { x = 0, y = 0, width = 320, height = 48 } },
                }),
                Geometry = JsonSerializer.Serialize(c.Geometry),
            };
            db.Annotations.Add(annotation);
            created.Add(annotation);
            db.AnnotationRevisions.Add(AnnotationRevision.Of(annotation, AnnotationActions.Created, c.Author, at));
            foreach (var (author, body) in c.Replies)
            {
                at = at.AddMinutes(1);
                db.AnnotationReplies.Add(new AnnotationReply { AnnotationId = annotation.Id, AuthorUserId = author, Body = body, CreatedAt = at, UpdatedAt = at });
            }

            await db.SaveChangesAsync(ct);
            await indexer.IndexCommentAsync(annotation, ct);
        }

        // The basket button and the price: in the order above.
        await AddCapturesAsync(created[1], created[2], ct);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Demo reset: deleted {Visitors} inactive visitors and {AuditEntries} old audit entries")]
    private partial void LogForgot(int visitors, int auditEntries);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the demo's file {Key}")]
    private partial void LogFileNotDeleted(Exception exception, string key);

    [LoggerMessage(Level = LogLevel.Information, Message = "Demo organisation built: {People} people, next reset {Next:u}")]
    private partial void LogBuilt(int people, DateTime next);
}

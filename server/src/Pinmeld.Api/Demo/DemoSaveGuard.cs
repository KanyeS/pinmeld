using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Docs;
using Pinmeld.Domain.Storage;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Pinmeld.Api.Demo;

/// <summary>
/// The demo's rules at the one place every change passes through: saving. Whatever endpoint, hub or tool a demo user goes
/// through, what they write is checked here before it's stored:
/// <list type="bullet">
/// <item>text they wrote or changed (comments, replies, titles, names, a doc's saved text) mustn't add blocked words,
/// pictures or links to other websites;</item>
/// <item>comments only on the practice pages, and no freehand drawing;</item>
/// <item>no stored files (pictures, screenshots, recordings, sites);</item>
/// <item>so many new comments, replies and docs a day.</item>
/// </list>
/// Anonymous requests, background work and instance administrators aren't limited (see <see cref="DemoCaller"/>).
/// </summary>
internal sealed class DemoSaveGuard(DemoPolicy policy, IHttpContextAccessor http) : SaveChangesInterceptor
{
    /// <summary>Copies of what was already checked, or text that's derived from what people wrote rather than written by them.</summary>
    private static readonly HashSet<Type> Unchecked =
    [
        typeof(AuditEvent), typeof(ErrorEvent), typeof(DocUpdate), typeof(DocRevision), typeof(AnnotationRevision), typeof(DocLink), typeof(DocTag),
        typeof(Domain.Notifications.Notification), typeof(Domain.Notifications.OutboundMessage), typeof(KanbanTask), typeof(KanbanTaskTag),
        typeof(KanbanTaskAssignee),
    ];

    /// <summary>Properties that hold page data, ids or secrets rather than words someone wrote.</summary>
    private static readonly HashSet<string> UncheckedProperties =
    [
        nameof(Annotation.Anchor), nameof(Annotation.Geometry), nameof(Annotation.PageUrl), nameof(Doc.PathKey), nameof(Doc.TitleKey), nameof(Doc.State),
        "SecurityStamp", "Email", "AvatarUrl", "Via", "Color", "Icon", "StorageKey", "ContentType", "Kind",
    ];

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (policy.Enabled && eventData.Context is PinmeldDbContext db
            && await DemoCaller.LimitedUserAsync(http.HttpContext, db, cancellationToken) is { } userId)
        {
            await CheckAsync(db, userId, cancellationToken);
        }

        return result;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result) =>
        SavingChangesAsync(eventData, result).AsTask().GetAwaiter().GetResult();

    private async Task CheckAsync(PinmeldDbContext db, Guid userId, CancellationToken ct)
    {
        var entries = db.ChangeTracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified).ToList();
        foreach (var entry in entries)
        {
            switch (entry.Entity)
            {
                case StoredObject or AnnotationMedia or AnnotationScreenshot when entry.State == EntityState.Added:
                    throw new DemoRefusedException(DemoPolicy.UploadsRefused);
                case Doc { Kind: DocKinds.SiteMap } or SiteMapRun or SiteMapAudit when entry.State == EntityState.Added:
                    throw new DemoRefusedException(DemoPolicy.SiteMapsRefused);
                case Annotation { Kind: AnnotationKind.Ink } when entry.State == EntityState.Added:
                    throw new DemoRefusedException(DemoPolicy.DrawingRefused);
                case Annotation a when entry.State == EntityState.Added && !policy.IsPracticePage(a.PageUrl):
                    throw new DemoRefusedException(policy.PracticePagesRefused);
                case Domain.Users.User { PreferredName: { Length: > 0 } } when entry.Property(nameof(Domain.Users.User.PreferredName)).IsModified:
                    throw new DemoRefusedException(DemoPolicy.GuestsOnly);
            }

            // Only Pinmeld's own records: OpenIddict's sign-in records hold redirect addresses and tokens, not words.
            if (entry.Entity.GetType().Namespace?.StartsWith("Pinmeld.Domain", StringComparison.Ordinal) == true
                && !Unchecked.Contains(entry.Entity.GetType()))
            {
                CheckWords(entry);
            }
        }

        await CheckLimitsAsync(db, userId, entries, ct);
    }

    /// <summary>Every text property that's new or changed may not add blocked words or pictures to what was there.</summary>
    private void CheckWords(EntityEntry entry)
    {
        foreach (var property in entry.Properties)
        {
            if (property.Metadata.ClrType != typeof(string) || UncheckedProperties.Contains(property.Metadata.Name)
                || (entry.State == EntityState.Modified && !property.IsModified))
            {
                continue;
            }

            var before = entry.State == EntityState.Added ? null : property.OriginalValue as string;
            policy.CheckText(property.CurrentValue as string, before);
        }
    }

    private async Task CheckLimitsAsync(PinmeldDbContext db, Guid userId, List<EntityEntry> entries, CancellationToken ct)
    {
        var since = policy.DayStart();
        var options = policy.Options;
        var comments = entries.Count(e => e.State == EntityState.Added && e.Entity is Annotation);
        if (comments > 0)
        {
            if (comments + await db.Annotations.CountAsync(a => a.AuthorUserId == userId && a.CreatedAt >= since, ct) > options.CommentsPerDay)
            {
                throw Limit($"{options.CommentsPerDay} comments");
            }

            if (comments + await db.Annotations.CountAsync(a => a.OrganizationId == DemoPolicy.OrganizationId && a.CreatedAt >= since, ct)
                > options.TotalCommentsPerDay)
            {
                throw Full("comments");
            }
        }

        var replies = entries.Count(e => e.State == EntityState.Added && e.Entity is AnnotationReply);
        if (replies > 0)
        {
            if (replies + await db.AnnotationReplies.CountAsync(r => r.AuthorUserId == userId && r.CreatedAt >= since, ct) > options.RepliesPerDay)
            {
                throw Limit($"{options.RepliesPerDay} replies");
            }

            if (replies + await db.AnnotationReplies.CountAsync(r => r.CreatedAt >= since, ct) > options.TotalRepliesPerDay)
            {
                throw Full("replies");
            }
        }

        var docs = entries.Count(e => e.State == EntityState.Added && e.Entity is Doc);
        if (docs > 0)
        {
            if (docs + await db.Docs.CountAsync(d => d.CreatedByUserId == userId && d.CreatedAt >= since, ct) > options.DocsPerDay)
            {
                throw Limit($"{options.DocsPerDay} new docs");
            }

            if (docs + await db.Docs.CountAsync(d => d.OrganizationId == DemoPolicy.OrganizationId && d.CreatedAt >= since, ct)
                > options.TotalDocsPerDay)
            {
                throw Full("docs");
            }
        }
    }

    private DemoRefusedException Limit(string what) =>
        new($"You've reached today's demo limit of {what}. It starts again when the demo resets at {policy.ResetAt:HH:mm} UTC.");

    private DemoRefusedException Full(string what) =>
        new($"The demo has had all the new {what} it takes today. Try again after it resets at {policy.ResetAt:HH:mm} UTC.");
}

/// <summary>Answers a <see cref="DemoRefusedException"/> as 422, with the reason as the title people see.</summary>
internal sealed class DemoRefusalHandler(IProblemDetailsService problems) : Microsoft.AspNetCore.Diagnostics.IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not DemoRefusedException refused)
        {
            return false;
        }

        httpContext.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = { Status = StatusCodes.Status422UnprocessableEntity, Title = refused.Message, Type = "https://pinmeld.online/demo" },
        });
    }
}

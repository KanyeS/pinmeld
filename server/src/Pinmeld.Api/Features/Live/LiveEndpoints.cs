using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Features.Annotations;
using Pinmeld.Api.Hosting;
using Pinmeld.Domain.Annotations;
using Pinmeld.Domain.Auditing;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Issues;
using Pinmeld.Domain.Projects;
using Pinmeld.Domain.Users;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Pinmeld.Api.Features.Live;

/// <summary>A project the caller can use on live pages. Viewers see comments; Commenters and above can add them.</summary>
/// <param name="InVault">Whether it's a product in the person's own vault: comments there are only ever theirs.</param>
public sealed record LiveProjectResponse(Guid Id, string Name, Guid OrganizationId, string OrganizationName, Role MyRole, bool CanComment, bool InVault = false);

/// <summary>One project's annotations on a live page stored under one key (<see cref="PageUrl"/>), e.g. <c>/watch</c> or <c>/watch?v=…</c>.</summary>
public sealed record LivePageAnnotationsResponse(Guid ProjectId, string PageUrl, IReadOnlyList<AnnotationResponse> Annotations);

/// <summary>A page with comments in one project: how many are open and resolved, and the issues made from them.</summary>
public sealed record LivePageSummaryResponse(
    string PageUrl, int OpenCount, int ResolvedCount, DateTime LastActivityAt,
    Guid ProjectId, string? ProjectName, string? OrganizationName, int IssueCount, int OpenIssueCount, Guid OrganizationId);

/// <summary>
/// Live mode: annotations on real pages, on any site, shown by the browser extension.
/// <list type="bullet">
/// <item><c>/api/live/origins</c>: the sites (origins only) that have comments the caller can see. The extension checks this
/// list locally, so it only sends the server a page's full address on sites that have comments, or when the user opens the panel.</item>
/// <item><c>/api/live/annotations?url=</c>: a page's comments across every project the caller can view.</item>
/// <item>A comment's key is the page URL with or without its query and #hash, as the commenter chose (see <see cref="LivePageUrl"/>).
/// A page shows the comments stored under any of its keys.</item>
/// </list>
/// Editing, resolving, deleting and history use the shared <c>/api/annotations/{id}</c> endpoints.
/// </summary>
internal static class LiveEndpoints
{
    public static IEndpointRouteBuilder MapLiveEndpoints(this IEndpointRouteBuilder app)
    {
        var live = app.MapGroup("/api/live").WithTags("Live").RequireAuthorization();
        live.MapGet("/origins", OriginsAsync).Produces<List<string>>().WithSummary("Sites (scheme://host[:port]) with live comments the caller can see");
        live.MapGet("/projects", ProjectsAsync).Produces<List<LiveProjectResponse>>().WithSummary("Projects the caller can use on live pages, with their role");
        live.MapPost("/vault", VaultProjectAsync).Produces<LiveProjectResponse>()
            .WithSummary("A product in your vault for live comments only you see: opens the vault and makes the product the first time");
        live.MapGet("/pages", AllPagesAsync).Produces<List<LivePageSummaryResponse>>().WithSummary("Every page with comments in every project the caller can view, most recently active first");
        LivePullRequests.Map(live);
        live.MapGet("/annotations", ListAsync).WithChangeStamp(ChangeAreas.Comments).Produces<List<LivePageAnnotationsResponse>>().WithSummary("Comments on one live page across the caller's projects: ?url=<the page's address>");

        var byProject = app.MapGroup("/api/projects/{projectId:guid}/live").WithTags("Live").RequireAuthorization();
        byProject.MapPost("/annotations", CreateAsync).Produces<AnnotationResponse>(StatusCodes.Status201Created);
        byProject.MapGet("/pages", PagesAsync).Produces<List<LivePageSummaryResponse>>().WithSummary("Live pages with comments, most recently active first");

        return app;
    }

    /// <summary>Every non-archived project the caller can view, with their effective role. Null if the caller is signed out or disabled.</summary>
    internal static async Task<List<(Project Project, Role Role, string OrganizationName)>?> VisibleProjectsAsync(CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        var user = await currentUser.GetAsync(ct);
        return user is null || user.IsDisabled ? null : await VisibleProjectsAsync(user, db, ct);
    }

    /// <summary>Every non-archived project <paramref name="user"/> can view, with their effective role.</summary>
    internal static Task<List<(Project Project, Role Role, string OrganizationName)>> VisibleProjectsAsync(User user, PinmeldDbContext db, CancellationToken ct) =>
        AccessService.VisibleProjectsAsync(user, db, ct);

    /// <summary>The features, in the organisations of <paramref name="visible"/>, whose comments the caller can't see.</summary>
    internal static Task<HashSet<Guid>> HiddenFeaturesAsync(
        CurrentUser currentUser, PinmeldDbContext db, IEnumerable<(Project Project, Role Role, string OrganizationName)> visible, CancellationToken ct) =>
        FeatureAccess.HiddenAsync(db, currentUser.Id!.Value, [.. visible.Select(v => v.Project.OrganizationId).Distinct()], ct);

    private static async Task<IResult> OriginsAsync(CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (await VisibleProjectsAsync(currentUser, db, ct) is not { } visible)
        {
            return TypedResults.Unauthorized();
        }

        var ids = visible.Select(v => v.Project.Id).ToList();
        var pages = await db.Annotations.AsNoTracking().WithoutHidden(await HiddenFeaturesAsync(currentUser, db, visible, ct))
            .Where(a => ids.Contains(a.ProjectId) && a.DeletedAt == null)
            .Select(a => a.PageUrl)
            .Distinct()
            .ToListAsync(ct);
        return TypedResults.Ok(pages.Select(LivePageUrl.OriginOf).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
    }

    private static async Task<IResult> ProjectsAsync(CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (await VisibleProjectsAsync(currentUser, db, ct) is not { } visible)
        {
            return TypedResults.Unauthorized();
        }

        var orgIds = visible.Select(v => v.Project.OrganizationId).Distinct().ToList();
        var vaults = (await db.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id) && o.PersonalUserId != null).Select(o => o.Id).ToListAsync(ct)).ToHashSet();
        return TypedResults.Ok(visible.Select(v => new LiveProjectResponse(
            v.Project.Id, v.Project.Name, v.Project.OrganizationId, v.OrganizationName, v.Role, v.Role.Grants(Permission.Comment),
            vaults.Contains(v.Project.OrganizationId))).ToList());
    }

    /// <summary>Where new comments go to be only yours: the oldest product in the caller's vault, made (with the vault) if there's none.</summary>
    private static async Task<IResult> VaultProjectAsync(CurrentUser currentUser, PinmeldDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var user = await currentUser.GetAsync(ct);
        if (user is null || user.IsDisabled)
        {
            return TypedResults.Unauthorized();
        }

        if (await Vaults.IdOfAsync(db, user.Id, ct) is null)
        {
            await Me.MeEndpoints.OpenVaultAsync(currentUser, db, audit, clock, ct);
        }

        var vault = await db.Organizations.AsNoTracking().Where(o => o.PersonalUserId == user.Id).Select(o => new { o.Id, o.Name }).SingleAsync(ct);
        var project = await db.Projects.AsNoTracking().Where(p => p.OrganizationId == vault.Id && !p.IsArchived).OrderBy(p => p.CreatedAt).FirstOrDefaultAsync(ct);
        if (project is null)
        {
            project = new Project { OrganizationId = vault.Id, Name = VaultProductName, CreatedAt = clock.GetUtcNow().UtcDateTime };
            db.Projects.Add(project);
            audit.Record(AuditActions.ProjectCreated, vault.Id, "project", project.Id, new { project.Name });
            await db.SaveChangesAsync(ct);
        }

        return TypedResults.Ok(new LiveProjectResponse(project.Id, project.Name, vault.Id, vault.Name, Role.Owner, true, true));
    }

    /// <summary>The product made in a vault for comments on live pages, when the vault has none.</summary>
    internal const string VaultProductName = "My comments";

    internal static async Task<IResult> ListAsync(string? url, CurrentUser currentUser, PinmeldDbContext db, Issues.IssueSyncService sync, CancellationToken ct)
    {
        if (await VisibleProjectsAsync(currentUser, db, ct) is not { } visible)
        {
            return TypedResults.Unauthorized();
        }

        // The page with and without its query and #hash: at most four keys.
        var keys = LivePageUrl.Candidates(url);
        if (keys.Count == 0)
        {
            return InvalidUrl();
        }

        var ids = visible.Select(v => v.Project.Id).ToList();
        var annotations = await db.Annotations.AsNoTracking().WithoutHidden(await HiddenFeaturesAsync(currentUser, db, visible, ct))
            .Where(a => ids.Contains(a.ProjectId) && keys.Contains(a.PageUrl) && a.DeletedAt == null)
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(ct);
        if (annotations.Count == 0)
        {
            return TypedResults.Ok(Array.Empty<LivePageAnnotationsResponse>());
        }

        // The page is open: its comments' issues are checked soon, so what's shown keeps up.
        await sync.WantForCommentsAsync(db, [.. annotations.Select(a => a.Id)], ct);
        var authors = await AnnotationEndpoints.AuthorsAsync(db, annotations.Select(a => a.AuthorUserId), ct);
        var userId = currentUser.Id!.Value;
        var roles = visible.ToDictionary(v => v.Project.Id, v => v.Role);
        var responses = (await AnnotationEndpoints.EnrichAsync(
                db, [.. annotations.Select(a => AnnotationEndpoints.ToResponse(a, authors, roles[a.ProjectId], userId))], p => roles[p], userId, ct))
            .ToDictionary(r => r.Id);
        return TypedResults.Ok(annotations
            .GroupBy(a => (a.ProjectId, a.PageUrl))
            .Select(g => new LivePageAnnotationsResponse(g.Key.ProjectId, g.Key.PageUrl, g.Select(a => responses[a.Id]).ToList()))
            .ToList());
    }

    private static async Task<IResult> CreateAsync(
        Guid projectId, CreateLiveAnnotationRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, Docs.DocIndexer indexer,
        Notifications.NotificationService notifications, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == projectId, ct);
        if (project.IsArchived)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "This project is archived.");
        }

        if (LivePageUrl.Normalize(request.Url, request.IncludeQuery, request.IncludeHash) is not { } key)
        {
            return InvalidUrl();
        }

        var hidden = await access.GetHiddenFeaturesAsync(project.OrganizationId.AsOrganization(), ct);
        if (request.FeatureId is { } featureId && hidden.Contains(featureId))
        {
            return TypedResults.NotFound();
        }

        var target = new AnnotationEndpoints.AnnotationTarget(projectId, project.OrganizationId, key, request.FeatureId, hidden);
        return await AnnotationEndpoints.CreateCoreAsync(
            target, request.Kind!.Value, request.Body, request.Color, request.Anchor, request.Geometry, request.ViewportWidth, check.Role, currentUser, db, indexer, notifications, clock, ct);
    }

    internal static async Task<IResult> PagesAsync(Guid projectId, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.View, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var info = await db.Projects.Where(p => p.Id == projectId).Select(p => new { p.Name, p.OrganizationId }).SingleAsync(ct);
        return TypedResults.Ok(await SummariesAsync(
            db, new() { [projectId] = (info.Name, "", info.OrganizationId) }, await access.GetHiddenFeaturesAsync(info.OrganizationId.AsOrganization(), ct), ct));
    }

    internal static async Task<IResult> AllPagesAsync(CurrentUser currentUser, PinmeldDbContext db, CancellationToken ct)
    {
        if (await VisibleProjectsAsync(currentUser, db, ct) is not { } visible)
        {
            return TypedResults.Unauthorized();
        }

        return TypedResults.Ok(await SummariesAsync(
            db, visible.ToDictionary(v => v.Project.Id, v => (v.Project.Name, v.OrganizationName, v.Project.OrganizationId)),
            await HiddenFeaturesAsync(currentUser, db, visible, ct), ct));
    }

    /// <summary>Pages with comments in <paramref name="projects"/> (id → project and organisation names, organisation id), most recently active first.</summary>
    private static async Task<List<LivePageSummaryResponse>> SummariesAsync(
        PinmeldDbContext db, Dictionary<Guid, (string Project, string Organization, Guid OrganizationId)> projects, IReadOnlySet<Guid> hidden, CancellationToken ct)
    {
        var ids = projects.Keys.ToList();
        var pages = await db.Annotations.AsNoTracking().WithoutHidden(hidden)
            .Where(a => ids.Contains(a.ProjectId) && a.DeletedAt == null)
            .GroupBy(a => new { a.ProjectId, a.PageUrl })
            .Select(g => new
            {
                g.Key.ProjectId, g.Key.PageUrl,
                Open = g.Count(a => a.Status == AnnotationStatus.Open),
                Resolved = g.Count(a => a.Status == AnnotationStatus.Resolved),
                Last = g.Max(a => a.UpdatedAt),
            })
            .ToListAsync(ct);
        var issues = (await (from i in db.AnnotationIssues.AsNoTracking()
                             join a in db.Annotations.AsNoTracking().WithoutHidden(hidden) on i.AnnotationId equals a.Id
                             where ids.Contains(a.ProjectId) && a.DeletedAt == null
                             group i by new { a.ProjectId, a.PageUrl } into g
                             select new { g.Key.ProjectId, g.Key.PageUrl, All = g.Count(), Open = g.Count(i => i.State == IssueStates.Open) })
                .ToListAsync(ct))
            .ToDictionary(x => (x.ProjectId, x.PageUrl));
        return [.. pages
            .Select(p =>
            {
                var linked = issues.GetValueOrDefault((p.ProjectId, p.PageUrl));
                var (project, organization, organizationId) = projects[p.ProjectId];
                return new LivePageSummaryResponse(
                    p.PageUrl, p.Open, p.Resolved, p.Last, p.ProjectId, project, organization, linked?.All ?? 0, linked?.Open ?? 0, organizationId);
            })
            .OrderByDescending(p => p.LastActivityAt)];
    }

    private static IResult InvalidUrl() => TypedResults.ValidationProblem(
        new Dictionary<string, string[]> { ["url"] = ["Must be the address of a web page (http or https)."] });
}

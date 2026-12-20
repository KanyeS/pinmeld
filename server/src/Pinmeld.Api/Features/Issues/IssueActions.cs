using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Issues;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Issues;

/// <summary>
/// Making issues from comments, and finding and linking ones that exist.
/// </summary>
internal static class IssueActions
{
    internal static async Task<IResult> ChoicesAsync(
        Guid projectId, AccessService access, CurrentUser currentUser, PinmeldDbContext db, TrackerAccounts accounts, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var userId = currentUser.Id!.Value;
        // The project's trackers, then the places of your own you've created issues in before.
        var connections = await db.IssueTrackerConnections.AsNoTracking()
            .Where(c => c.ProjectId == projectId && (c.PersonalForUserId == null || c.PersonalForUserId == userId))
            .OrderBy(c => c.PersonalForUserId != null).ThenBy(c => c.CreatedAt).ToListAsync(ct);
        var mine = await db.TrackerAccounts.AsNoTracking().Where(a => a.UserId == userId).ToDictionaryAsync(a => a.Kind, a => a.Login, ct);
        return TypedResults.Ok(connections.Select(c =>
        {
            var login = accounts.PersonalFor(c) ? mine.GetValueOrDefault(c.Kind) : null;
            var postsAs = login is not null ? "you" : c.ProtectedToken is not null ? "shared" : "connect";
            return new TrackerChoiceResponse(c.Id, c.Kind, c.Name, postsAs, login, IssueService.KindHasPullRequests(c.Kind), c.PersonalForUserId is not null);
        }).ToList());
    }

    internal static async Task<IResult> CreateIssueAsync(
        Guid annotationId, CreateIssueRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct)
    {
        var comment = await db.Annotations.SingleOrDefaultAsync(a => a.Id == annotationId && a.DeletedAt == null, ct);
        if (comment is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckCommentAsync(comment.ProjectId.AsProduct(), comment.FeatureId.AsFeature(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var connection = await db.IssueTrackerConnections.SingleOrDefaultAsync(c => c.Id == request.ConnectionId && c.ProjectId == comment.ProjectId
            && (c.PersonalForUserId == null || c.PersonalForUserId == currentUser.Id), ct);
        if (connection is null)
        {
            return IssueTrackers.Invalid("connectionId", "That tracker isn't connected to this comment's project.");
        }

        try
        {
            var issue = await issues.CreateAsync(comment, connection, request.Title, currentUser.Id!.Value, ct, request.Parent, request.Type);
            return TypedResults.Created(issue.Url, new IssueResponse(issue.Id, connection.Kind, issue.Key, issue.Url, issue.State, Notice: issues.LeftOutNotice(connection.Kind)));
        }
        catch (TrackerAccountNeededException ex)
        {
            return AccountNeeded(ex);
        }
        catch (IssueParentException ex)
        {
            return IssueTrackers.Invalid("parent", ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: $"{TrackerKinds.Name(connection.Kind)} didn't create the issue.", detail: ex.Message);
        }
    }

    internal static async Task<IResult> CreatePersonalIssueAsync(
        Guid annotationId, CreatePersonalIssueRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues,
        TrackerAccounts accounts, Trackers trackers, TimeProvider clock, CancellationToken ct)
    {
        var comment = await db.Annotations.SingleOrDefaultAsync(a => a.Id == annotationId && a.DeletedAt == null, ct);
        if (comment is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckCommentAsync(comment.ProjectId.AsProduct(), comment.FeatureId.AsFeature(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (!TrackerAccounts.Kinds.Contains(request.Kind))
        {
            return IssueTrackers.Invalid("kind", $"Choose one of {string.Join(", ", TrackerAccounts.Kinds)}.");
        }

        var kind = request.Kind;
        var settings = PlaceSettings(kind, request.Settings);
        if (IssueTrackers.Validate(kind, settings, sharedToken: false) is { } invalid)
        {
            return invalid;
        }

        if (!accounts.PersonalFor(kind, settings))
        {
            return IssueTrackers.Invalid("settings", $"Pinmeld can't act as your own {TrackerKinds.Name(kind)} account there: it's on another instance, or {TrackerKinds.Name(kind)} accounts aren't set up on this server.");
        }

        var userId = currentUser.Id!.Value;
        if (await accounts.AccountAsync(userId, kind, ct) is not { } account)
        {
            return AccountNeeded(new TrackerAccountNeededException($"Connect your {TrackerKinds.Name(kind)} account first, under Settings → Connected accounts."));
        }

        // Your issues in one place share one personal connection, so they're checked together.
        var json = IssueService.SettingsJson(settings);
        var connection = await db.IssueTrackerConnections.SingleOrDefaultAsync(
            c => c.ProjectId == comment.ProjectId && c.PersonalForUserId == userId && c.Kind == kind && c.Settings == json, ct);
        try
        {
            if (connection is null)
            {
                // Checked as you before anything's kept: the place exists and your account can see it.
                var token = await accounts.TokenAsync(account, settings, ct)
                    ?? throw new TrackerAccountNeededException($"Your {TrackerKinds.Name(kind)} account needs connecting again, under Settings → Connected accounts.");
                await trackers.For(kind).TestAsync(settings, token.Auth, ct);
                connection = new IssueTrackerConnection
                {
                    ProjectId = comment.ProjectId,
                    OrganizationId = comment.OrganizationId,
                    Kind = kind,
                    Name = IssueTrackers.Name(request.Name, kind, settings),
                    Settings = json,
                    CloseIssueOnResolve = true,
                    PostRepliesToIssue = true,
                    CreatedByUserId = userId,
                    PersonalForUserId = userId,
                    CreatedAt = clock.GetUtcNow().UtcDateTime,
                };
                db.IssueTrackerConnections.Add(connection);
            }

            var type = request.Type?.Trim() is { Length: > 0 } wanted ? wanted
                : trackers.For(kind) is IIssueTypes ? (await issues.IssueTypesAsync(connection, userId, ct)).Suggested
                : null;
            var issue = await issues.CreateAsync(comment, connection, request.Title, userId, ct, request.Parent, type);
            return TypedResults.Created(issue.Url, new IssueResponse(issue.Id, connection.Kind, issue.Key, issue.Url, issue.State, Notice: issues.LeftOutNotice(connection.Kind)));
        }
        catch (TrackerAccountNeededException ex)
        {
            return AccountNeeded(ex);
        }
        catch (IssueParentException ex)
        {
            return IssueTrackers.Invalid("parent", ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: $"{TrackerKinds.Name(kind)} didn't create the issue.", detail: ex.Message);
        }
    }

    /// <summary>
    /// Only what says where a place is, tidied, so the same place is always written the same way (and its personal
    /// connection found again): never a token's email, nor an issue type, which is chosen per issue.
    /// </summary>
    internal static TrackerSettings PlaceSettings(string kind, TrackerSettings s)
    {
        static string? T(string? v) => v?.Trim() is { Length: > 0 } t ? t : null;
        static string? Url(string? v) => T(v)?.TrimEnd('/');
        return kind switch
        {
            TrackerKinds.GitHub => new TrackerSettings(Owner: T(s.Owner), Repo: T(s.Repo), ApiUrl: Url(s.ApiUrl)),
            TrackerKinds.GitLab => new TrackerSettings(Site: Url(s.Site), ProjectKey: T(s.ProjectKey)),
            TrackerKinds.Forgejo => new TrackerSettings(Site: Url(s.Site), Owner: T(s.Owner), Repo: T(s.Repo)),
            TrackerKinds.Jira or TrackerKinds.AzureDevOps => new TrackerSettings(Site: Url(s.Site), ProjectKey: T(s.ProjectKey)),
            TrackerKinds.Linear => new TrackerSettings(TeamId: T(s.TeamId)),
            _ => s,
        };
    }

    internal static async Task<IResult> TrackerIssueTypesAsync(
        Guid projectId, Guid id, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var connection = await db.IssueTrackerConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.ProjectId == projectId && (c.PersonalForUserId == null || c.PersonalForUserId == currentUser.Id), ct);
        if (connection is null)
        {
            return TypedResults.NotFound();
        }

        try
        {
            var (types, suggested) = await issues.IssueTypesAsync(connection, currentUser.Id!.Value, ct);
            return TypedResults.Ok(new IssueTypesResponse([.. types], suggested));
        }
        catch (TrackerAccountNeededException ex)
        {
            return AccountNeeded(ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: $"Couldn't read the types from {TrackerKinds.Name(connection.Kind)}.", detail: ex.Message);
        }
    }

    /// <param name="pullRequests">Search pull requests (GitLab: merge requests) instead of issues.</param>
    internal static async Task<IResult> SearchIssuesAsync(
        Guid projectId, Guid id, string? q, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct,
        bool? pullRequests = null)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var connection = await db.IssueTrackerConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.ProjectId == projectId && (c.PersonalForUserId == null || c.PersonalForUserId == currentUser.Id), ct);
        if (connection is null)
        {
            return TypedResults.NotFound();
        }

        var query = (q ?? "").Trim();
        var userId = currentUser.Id!.Value;
        try
        {
            if (query.Length == 0)
            {
                // Before anything's typed: what was linked lately, then the tracker's open ones.
                var recent = await RecentAsync(db, connection.Id, userId, pullRequests == true, ct);
                var open = await issues.SearchAsync(connection, "", userId, ct, pullRequests == true);
                // Older links didn't keep their title: take it from the tracker's list where it's there.
                recent = [.. recent.Select(r => r.Title.Length > 0 ? r : r with { Title = open.FirstOrDefault(o => o.ExternalId == r.ExternalId)?.Title ?? "" })];
                return TypedResults.Ok(recent.Concat(open.Where(o => !recent.Any(r => r.ExternalId == o.ExternalId))).ToList());
            }

            if (!LooksLikeReference(query))
            {
                return TypedResults.Ok((await issues.SearchAsync(connection, query.Length > 200 ? query[..200] : query, userId, ct, pullRequests == true)).ToList());
            }

            try
            {
                return TypedResults.Ok(new List<FoundIssue> { await issues.FindAsync(connection, query, userId, ct, pullRequests == true) });
            }
            catch (HttpRequestException ex) when (ex.Message.StartsWith("Not found", StringComparison.Ordinal))
            {
                return TypedResults.Ok(new List<FoundIssue>());
            }
        }
        catch (TrackerAccountNeededException ex)
        {
            return AccountNeeded(ex);
        }
        catch (InvalidOperationException ex)
        {
            return IssueTrackers.Invalid("q", ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: $"{TrackerKinds.Name(connection.Kind)} didn't answer the search.", detail: ex.Message);
        }
    }

    /// <summary>An address, a number (<c>12</c>, <c>#12</c>) or a key (<c>ABC-12</c>), rather than words to search titles for.</summary>
    private const int RecentCount = 5;

    /// <summary>
    /// Open issues (or pull requests) linked to comments in this tracker lately: the person's own first, then anyone's in
    /// the project, newest first.
    /// </summary>
    private static async Task<List<FoundIssue>> RecentAsync(PinmeldDbContext db, Guid connectionId, Guid userId, bool pullRequests, CancellationToken ct)
    {
        var links = await db.AnnotationIssues.AsNoTracking()
            .Where(i => i.ConnectionId == connectionId && i.PullRequest == pullRequests && i.State == IssueStates.Open)
            .OrderByDescending(i => i.CreatedAt)
            .Take(200)
            .Select(i => new { i.ExternalId, i.Key, i.Url, i.Title, i.CreatedByUserId, i.CreatedAt })
            .ToListAsync(ct);
        return [.. links
            .OrderByDescending(i => i.CreatedByUserId == userId).ThenByDescending(i => i.CreatedAt)
            .DistinctBy(i => i.ExternalId)
            .Take(RecentCount)
            .Select(i => new FoundIssue(i.ExternalId, i.Key, i.Title ?? "", i.Url, IssueStates.Open, Recent: true))];
    }

    private static bool LooksLikeReference(string query) =>
        query.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || query.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || System.Text.RegularExpressions.Regex.IsMatch(query, @"^([#!]?\d{1,12}|[A-Za-z][A-Za-z0-9_]*-\d{1,12})$");

    internal static async Task<IResult> LinkIssueAsync(
        Guid annotationId, LinkIssueRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IssueService issues, CancellationToken ct)
    {
        var comment = await db.Annotations.SingleOrDefaultAsync(a => a.Id == annotationId && a.DeletedAt == null, ct);
        if (comment is null)
        {
            return TypedResults.NotFound();
        }

        var check = await access.CheckCommentAsync(comment.ProjectId.AsProduct(), comment.FeatureId.AsFeature(), Permission.Comment, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var connection = await db.IssueTrackerConnections.SingleOrDefaultAsync(c => c.Id == request.ConnectionId && c.ProjectId == comment.ProjectId
            && (c.PersonalForUserId == null || c.PersonalForUserId == currentUser.Id), ct);
        if (connection is null)
        {
            return IssueTrackers.Invalid("connectionId", "That tracker isn't connected to this comment's project.");
        }

        if (request.Reference?.Trim() is not { Length: > 0 } reference)
        {
            return IssueTrackers.Invalid("reference", "Give the issue's address or number.");
        }

        FoundIssue found;
        try
        {
            found = await issues.FindAsync(connection, reference, currentUser.Id!.Value, ct, request.PullRequest);
        }
        catch (TrackerAccountNeededException ex)
        {
            return AccountNeeded(ex);
        }
        catch (InvalidOperationException ex)
        {
            return IssueTrackers.Invalid("reference", ex.Message);
        }
        catch (HttpRequestException ex)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: $"{TrackerKinds.Name(connection.Kind)} didn't find the issue.", detail: ex.Message);
        }

        if (await db.AnnotationIssues.AnyAsync(i => i.AnnotationId == comment.Id && i.ConnectionId == connection.Id && i.ExternalId == found.ExternalId, ct))
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: $"{found.Key} is already linked to this comment.");
        }

        try
        {
            var issue = await issues.LinkAsync(comment, connection, found, request.AddComment, currentUser.Id!.Value, ct);
            return TypedResults.Created(issue.Url, new IssueResponse(issue.Id, connection.Kind, issue.Key, issue.Url, issue.State, issue.PullRequest,
                issues.LeftOutNotice(connection.Kind)));
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: $"{TrackerKinds.Name(connection.Kind)} didn't take the comment.", detail: ex.Message);
        }
    }

    /// <summary>The person needs to connect their own account (and there's no shared one): 409, saying how.</summary>
    private static IResult AccountNeeded(TrackerAccountNeededException ex) =>
        TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: ex.Message, type: "tracker-account-needed");
}

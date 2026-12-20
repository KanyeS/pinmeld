using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Issues;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Api.Features.Issues;

/// <summary>
/// The issue trackers an organisation or person has connected.
/// </summary>
internal static class IssueTrackers
{
    internal static async Task<IResult> ListAsync(Guid projectId, AccessService access, PinmeldDbContext db, IntegrationSecrets secrets, TrackerAccounts accounts, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var rows = await db.IssueTrackerConnections.AsNoTracking().Where(c => c.ProjectId == projectId && c.PersonalForUserId == null).OrderBy(c => c.CreatedAt).ToListAsync(ct);
        return TypedResults.Ok(rows.Select(c => ToResponse(c, secrets, accounts)).ToList());
    }

    internal static async Task<IResult> CreateAsync(
        Guid projectId, CreateTrackerRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IntegrationSecrets secrets,
        Trackers trackers, TrackerAccounts accounts, TimeProvider clock, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (!TrackerKinds.All.Contains(request.Kind))
        {
            return Invalid("kind", $"Choose one of {string.Join(", ", TrackerKinds.All)}.");
        }

        // Where people connect their own accounts, the shared token is optional; the admin's own account checks the settings.
        var shared = request.Token?.Trim() is { Length: > 0 } t ? t : null;
        if (Validate(request.Kind, request.Settings, shared is not null) is { } invalid)
        {
            return invalid;
        }

        var personal = accounts.PersonalFor(request.Kind, request.Settings);
        if (shared is null && !personal)
        {
            return Invalid("token", "A token is required.");
        }

        try
        {
            var token = shared is not null ? shared : await OwnAsync(accounts, currentUser, request.Kind, request.Settings, ct);
            if (token is null)
            {
                return Invalid("token", OwnNeeded(request.Kind));
            }

            await trackers.For(request.Kind).TestAsync(request.Settings, token, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: $"Couldn't connect to {TrackerKinds.Name(request.Kind)}.", detail: ex.Message);
        }

        var connection = new IssueTrackerConnection
        {
            ProjectId = projectId,
            OrganizationId = check.OrganizationId,
            Kind = request.Kind,
            Name = Name(request.Name, request.Kind, request.Settings),
            Settings = IssueService.SettingsJson(request.Settings),
            ProtectedToken = shared is null ? null : secrets.Protect(shared),
            CloseIssueOnResolve = request.CloseIssueOnResolve,
            PostRepliesToIssue = request.PostRepliesToIssue,
            CreatedByUserId = currentUser.Id!.Value,
            CreatedAt = clock.GetUtcNow().UtcDateTime,
        };
        db.IssueTrackerConnections.Add(connection);
        await db.SaveChangesAsync(ct);
        return TypedResults.Created($"/api/projects/{projectId}/issue-trackers/{connection.Id}", ToResponse(connection, secrets, accounts));
    }

    internal static async Task<IResult> UpdateAsync(
        Guid projectId, Guid id, UpdateTrackerRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IntegrationSecrets secrets,
        Trackers trackers, TrackerAccounts accounts, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var connection = await db.IssueTrackerConnections.SingleOrDefaultAsync(c => c.Id == id && c.ProjectId == projectId && c.PersonalForUserId == null, ct);
        if (connection is null)
        {
            return TypedResults.NotFound();
        }

        var settings = request.Settings ?? IssueService.SettingsOf(connection);
        var personal = accounts.PersonalFor(connection.Kind, settings);
        var shared = request.Token?.Trim() is { Length: > 0 } newToken ? newToken
            : request.RemoveToken == true ? null
            : connection.ProtectedToken is { } old ? secrets.Unprotect(old) : null;
        if (Validate(connection.Kind, settings, shared is not null) is { } invalid)
        {
            return invalid;
        }

        if (shared is null && !personal)
        {
            return Invalid("token", $"{TrackerKinds.Name(connection.Kind)} needs a shared token here: people can't connect their own accounts to it.");
        }

        if (request.Settings is not null || request.Token is { Length: > 0 })
        {
            try
            {
                var token = shared is not null ? shared : await OwnAsync(accounts, currentUser, connection.Kind, settings, ct);
                if (token is null)
                {
                    return Invalid("token", OwnNeeded(connection.Kind));
                }

                await trackers.For(connection.Kind).TestAsync(settings, token, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: $"Couldn't connect to {TrackerKinds.Name(connection.Kind)}.", detail: ex.Message);
            }
        }

        connection.Settings = IssueService.SettingsJson(settings);
        connection.ProtectedToken = shared is null ? null : secrets.Protect(shared);
        connection.Name = request.Name is null ? connection.Name : Name(request.Name, connection.Kind, settings);
        connection.CloseIssueOnResolve = request.CloseIssueOnResolve ?? connection.CloseIssueOnResolve;
        connection.PostRepliesToIssue = request.PostRepliesToIssue ?? connection.PostRepliesToIssue;
        connection.LastError = null;
        await db.SaveChangesAsync(ct);
        return TypedResults.Ok(ToResponse(connection, secrets, accounts));
    }

    internal static async Task<IResult> IssueTypesAsync(
        Guid projectId, IssueTypesRequest request, AccessService access, CurrentUser currentUser, PinmeldDbContext db, IntegrationSecrets secrets,
        Trackers trackers, TrackerAccounts accounts, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        if (!TrackerKinds.All.Contains(request.Kind))
        {
            return Invalid("kind", $"Choose one of {string.Join(", ", TrackerKinds.All)}.");
        }

        if (trackers.For(request.Kind) is not IIssueTypes typed)
        {
            return TypedResults.Ok(new IssueTypesResponse([], null));
        }

        var saved = request.ConnectionId is { } id
            ? await db.IssueTrackerConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.ProjectId == projectId && c.Kind == request.Kind && c.PersonalForUserId == null, ct)
            : null;
        var shared = request.Token?.Trim() is { Length: > 0 } t ? t : saved?.ProtectedToken is { } p ? secrets.Unprotect(p) : null;
        if (Validate(request.Kind, request.Settings, shared is not null) is { } invalid)
        {
            return invalid;
        }

        try
        {
            var token = shared is not null ? shared
                : accounts.PersonalFor(request.Kind, request.Settings) ? await OwnAsync(accounts, currentUser, request.Kind, request.Settings, ct)
                : null;
            if (token is null)
            {
                return Invalid("token", accounts.PersonalFor(request.Kind, request.Settings) ? OwnNeeded(request.Kind) : "A token is required.");
            }

            var types = (await typed.IssueTypesAsync(request.Settings, token, ct)).ToList();
            return TypedResults.Ok(new IssueTypesResponse(types, IssueService.SuggestedType(types, request.Settings.IssueType)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, title: $"Couldn't read the types from {TrackerKinds.Name(request.Kind)}.", detail: ex.Message);
        }
    }

    internal static async Task<IResult> DeleteAsync(Guid projectId, Guid id, AccessService access, PinmeldDbContext db, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        return await db.IssueTrackerConnections.Where(c => c.Id == id && c.ProjectId == projectId && c.PersonalForUserId == null).ExecuteDeleteAsync(ct) == 0 ? TypedResults.NotFound() : TypedResults.NoContent();
    }

    internal static async Task<IResult> TestAsync(
        Guid projectId, Guid id, AccessService access, CurrentUser currentUser, PinmeldDbContext db, Trackers trackers, TrackerAccounts accounts, CancellationToken ct)
    {
        var check = await access.CheckProjectAsync(projectId.AsProduct(), Permission.ManageAccess, ct);
        if (!check.IsAllowed)
        {
            return check.Denied!;
        }

        var connection = await db.IssueTrackerConnections.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id && c.ProjectId == projectId && c.PersonalForUserId == null, ct);
        if (connection is null)
        {
            return TypedResults.NotFound();
        }

        // The shared account if there is one, else the admin's own.
        if (await accounts.ForUserAsync(connection, currentUser.Id!.Value, ct) is not { } token)
        {
            return TypedResults.Ok(new TestResultResponse(false, TrackerAccounts.NeededMessage(connection.Kind)));
        }

        try
        {
            await trackers.For(connection.Kind).TestAsync(IssueService.SettingsOf(connection), (accounts.Shared(connection) ?? token).Auth, ct);
            return TypedResults.Ok(new TestResultResponse(true, null));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return TypedResults.Ok(new TestResultResponse(false, ex.Message));
        }
    }

    /// <summary>The admin's own account, to check a connection's settings without a shared token; null if they haven't connected one.</summary>
    private static async Task<TrackerAuth?> OwnAsync(TrackerAccounts accounts, CurrentUser currentUser, string kind, TrackerSettings settings, CancellationToken ct) =>
        await accounts.AccountAsync(currentUser.Id!.Value, kind, ct) is { } own && await accounts.TokenAsync(own, settings, ct) is { } token ? token.Auth : null;

    private static string OwnNeeded(string kind) =>
        $"Connect your own {TrackerKinds.Name(kind)} account first (under Settings → Connected accounts), so Pinmeld can check the settings; or add a shared token.";

    /// <param name="sharedToken">Whether the connection has a shared token: Jira's needs the account email that goes with it.</param>
    internal static IResult? Validate(string kind, TrackerSettings s, bool sharedToken)
    {
        bool Blank(string? v) => string.IsNullOrWhiteSpace(v);
        return kind switch
        {
            TrackerKinds.GitHub when Blank(s.Owner) || Blank(s.Repo) => Invalid("settings", "GitHub needs the repository owner and name."),
            TrackerKinds.GitHub when s.ApiUrl is { Length: > 0 } api && !IsHttps(api) => Invalid("settings", "The GitHub API address must use https."),
            TrackerKinds.Jira when Blank(s.Site) || !IsHttps(s.Site!) || Blank(s.ProjectKey) || (sharedToken && Blank(s.Email)) =>
                Invalid("settings", "Jira needs the site (https://…atlassian.net), project key, and the account email for the token."),
            TrackerKinds.Linear when Blank(s.TeamId) => Invalid("settings", "Linear needs the team id."),
            TrackerKinds.AzureDevOps when Blank(s.Site) || !IsHttps(s.Site!) || Blank(s.ProjectKey) =>
                Invalid("settings", "Azure DevOps needs the organisation address (https://dev.azure.com/…) and the project."),
            TrackerKinds.GitLab when Blank(s.ProjectKey) => Invalid("settings", "GitLab needs the project's path, such as group/project."),
            TrackerKinds.Forgejo when Blank(s.Owner) || Blank(s.Repo) => Invalid("settings", "Forgejo and Gitea need the repository owner and name."),
            TrackerKinds.GitLab or TrackerKinds.Forgejo when s.Site is { Length: > 0 } site && !IsHttps(site) => Invalid("settings", "The instance address must use https."),
            _ => null,
        };
    }

    private static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;

    internal static string Name(string? name, string kind, TrackerSettings s)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
        {
            trimmed = kind switch
            {
                TrackerKinds.GitHub => $"{s.Owner}/{s.Repo}",
                TrackerKinds.Jira => $"Jira {s.ProjectKey}",
                TrackerKinds.AzureDevOps => $"Azure DevOps {s.ProjectKey}",
                TrackerKinds.GitLab => s.ProjectKey!.Trim(),
                TrackerKinds.Forgejo => $"{s.Owner}/{s.Repo}",
                _ => "Linear",
            };
        }

        return trimmed.Length > 100 ? trimmed[..100] : trimmed;
    }

    private static TrackerConnectionResponse ToResponse(IssueTrackerConnection c, IntegrationSecrets secrets, TrackerAccounts accounts)
    {
        var token = c.ProtectedToken is { } t ? secrets.Unprotect(t) : null;
        return new TrackerConnectionResponse(c.Id, c.Kind, c.Name, IssueService.SettingsOf(c), c.CloseIssueOnResolve,
            token is null ? null : token.Length > 4 ? $"…{token[^4..]}" : "…", c.LastErrorAt, c.LastError, c.PostRepliesToIssue, accounts.PersonalFor(c));
    }

    internal static IResult Invalid(string field, string message) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });
}

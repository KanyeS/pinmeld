using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Pinmeld.Domain.Issues;

namespace Pinmeld.Api.Features.Issues;

/// <summary>Somewhere a person's own account can create issues: a repository, project or team.</summary>
/// <param name="Name">How it's shown: <c>acme/website</c>, <c>Web shop (WEB)</c>.</param>
/// <param name="Detail">Where it is, where that helps tell places apart: a Jira site, an Azure DevOps organisation.</param>
/// <param name="Settings">What creating an issue there takes.</param>
public sealed record TrackerPlaceResponse(string Name, string? Detail, TrackerSettings Settings);

/// <param name="Login">The account the places are listed for, and issues would be created as.</param>
/// <param name="Note">Why the list is short or empty, and what to do: type an Azure DevOps organisation, say.</param>
public sealed record TrackerPlacesResponse(string Login, List<TrackerPlaceResponse> Places, string? Note = null);

/// <summary>
/// The places a person's own connected account can create issues in, asked of the tracker as them: their repositories
/// (GitHub, GitLab, Forgejo), the projects on the Jira sites they allowed, their Linear teams, and the projects in their
/// Azure DevOps organisations. Recently used first where the tracker says; filtered by what they type.
/// </summary>
internal sealed class TrackerPlaces(TrackerAccounts accounts, TrackerOAuth oauth, IHttpClientFactory http)
{
    /// <summary>How many places are listed; typing narrows them.</summary>
    private const int Most = 100;

    /// <param name="query">Narrows the list. <c>owner/repo</c> (a project path in GitLab) also finds one beyond the first page.</param>
    /// <param name="site">Azure DevOps: the organisation to list projects in, when its organisations can't be found by themselves.</param>
    /// <exception cref="TrackerAccountNeededException">The person hasn't connected an account for this tracker.</exception>
    public async Task<TrackerPlacesResponse> ListAsync(string kind, Guid userId, string? query, string? site, CancellationToken ct)
    {
        var account = await accounts.AccountAsync(userId, kind, ct)
            ?? throw new TrackerAccountNeededException($"Connect your {TrackerKinds.Name(kind)} account first, under Settings → Connected accounts.");
        var q = (query ?? "").Trim();
        var (places, note) = kind switch
        {
            TrackerKinds.GitHub => (await GitHubAsync(account, q, ct), null),
            TrackerKinds.GitLab => (await GitLabAsync(account, q, ct), null),
            TrackerKinds.Forgejo => (await ForgejoAsync(account, q, ct), null),
            TrackerKinds.Linear => (await LinearAsync(account, ct), null),
            TrackerKinds.Jira => await JiraAsync(account, ct),
            TrackerKinds.AzureDevOps => await AzureDevOpsAsync(account, site, ct),
            _ => throw new InvalidOperationException($"Unknown tracker {kind}."),
        };

        var matching = q.Length == 0 ? places : [.. places.Where(p => Matches(p, q))];
        return new TrackerPlacesResponse(account.Login, [.. matching.DistinctBy(p => (p.Name, p.Detail)).Take(Most)], note);
    }

    private static bool Matches(TrackerPlaceResponse place, string q) =>
        place.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || (place.Detail?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);

    private async Task<TrackerAuth> AuthAsync(TrackerAccount account, TrackerSettings settings, CancellationToken ct) =>
        (await accounts.TokenAsync(account, settings, ct)
            ?? throw new TrackerAccountNeededException($"Your {TrackerKinds.Name(account.Kind)} account needs connecting again, under Settings → Connected accounts.")).Auth;

    private async Task<JsonNode?> GetAsync(string url, TrackerAuth auth, CancellationToken ct, string accept = "application/json")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Token);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.UserAgent.ParseAdd("Pinmeld");
        return await Trackers.SendAsync(http, request, ct);
    }

    /// <summary>A single place looked up by its path, when the person typed one: null when there's no such place, or they can't see it.</summary>
    private async Task<JsonNode?> TryGetAsync(string url, TrackerAuth auth, CancellationToken ct, string accept = "application/json")
    {
        try
        {
            return await GetAsync(url, auth, ct, accept);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden)
        {
            return null;
        }
    }

    private static bool LooksLikePath(string q) => q.Contains('/', StringComparison.Ordinal) && !q.Contains(' ', StringComparison.Ordinal) && !q.EndsWith('/');

    private static string? S(JsonNode? node, string name) => node?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool B(JsonNode? node, string name, bool fallback) => node?[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    private static string E(string value) => Uri.EscapeDataString(value);

    private async Task<List<TrackerPlaceResponse>> GitHubAsync(TrackerAccount account, string q, CancellationToken ct)
    {
        var auth = await AuthAsync(account, new TrackerSettings(), ct);
        var api = oauth.GitHubApi;
        // The settings say which GitHub only when it isn't github.com, as a project's connection would.
        var apiUrl = TrackerOAuth.Same(api, "https://api.github.com") ? null : api;
        const string Accept = "application/vnd.github+json";
        var repos = (await GetAsync($"{api}/user/repos?per_page={Most}&sort=pushed&affiliation=owner,collaborator,organization_member", auth, ct, Accept))?.AsArray().ToList() ?? [];
        if (LooksLikePath(q) && await TryGetAsync($"{api}/repos/{string.Join('/', q.Split('/', 2).Select(E))}", auth, ct, Accept) is { } typed)
        {
            repos.Insert(0, typed);
        }

        return [.. repos.Where(r => B(r, "has_issues", true) && !B(r, "archived", false))
            .Select(r => (Owner: S(r?["owner"], "login"), Name: S(r, "name")))
            .Where(r => r.Owner is not null && r.Name is not null)
            .Select(r => new TrackerPlaceResponse($"{r.Owner}/{r.Name}", null, new TrackerSettings(Owner: r.Owner, Repo: r.Name, ApiUrl: apiUrl)))];
    }

    private async Task<List<TrackerPlaceResponse>> GitLabAsync(TrackerAccount account, string q, CancellationToken ct)
    {
        var auth = await AuthAsync(account, new TrackerSettings(), ct);
        var instance = oauth.Instance(TrackerKinds.GitLab)!;
        var siteSetting = TrackerOAuth.Same(instance, "https://gitlab.com") ? null : instance;
        var search = q.Length > 0 && !LooksLikePath(q) ? $"&search={E(q)}" : "";
        var projects = (await GetAsync($"{instance}/api/v4/projects?membership=true&archived=false&order_by=last_activity_at&per_page={Most}{search}", auth, ct))?.AsArray().ToList() ?? [];
        if (LooksLikePath(q) && await TryGetAsync($"{instance}/api/v4/projects/{E(q)}", auth, ct) is { } typed)
        {
            projects.Insert(0, typed);
        }

        return [.. projects.Where(p => B(p, "issues_enabled", true))
            .Select(p => S(p, "path_with_namespace"))
            .OfType<string>()
            .Select(path => new TrackerPlaceResponse(path, null, new TrackerSettings(Site: siteSetting, ProjectKey: path)))];
    }

    private async Task<List<TrackerPlaceResponse>> ForgejoAsync(TrackerAccount account, string q, CancellationToken ct)
    {
        var auth = await AuthAsync(account, new TrackerSettings(), ct);
        var instance = oauth.Instance(TrackerKinds.Forgejo)!;
        var siteSetting = TrackerOAuth.Same(instance, "https://codeberg.org") ? null : instance;
        var repos = (await GetAsync($"{instance}/api/v1/user/repos?limit=50", auth, ct))?.AsArray().ToList() ?? [];
        if (LooksLikePath(q) && await TryGetAsync($"{instance}/api/v1/repos/{string.Join('/', q.Split('/', 2).Select(E))}", auth, ct) is { } typed)
        {
            repos.Insert(0, typed);
        }

        return [.. repos.Where(r => B(r, "has_issues", true) && !B(r, "archived", false))
            .OrderByDescending(r => S(r, "updated_at"), StringComparer.Ordinal)
            .Select(r => (Owner: S(r?["owner"], "login"), Name: S(r, "name")))
            .Where(r => r.Owner is not null && r.Name is not null)
            .Select(r => new TrackerPlaceResponse($"{r.Owner}/{r.Name}", null, new TrackerSettings(Site: siteSetting, Owner: r.Owner, Repo: r.Name)))];
    }

    private async Task<List<TrackerPlaceResponse>> LinearAsync(TrackerAccount account, CancellationToken ct)
    {
        var auth = await AuthAsync(account, new TrackerSettings(), ct);
        var data = await new LinearTracker(http).QueryAsync(auth, "query { teams(first: 100) { nodes { id name key } } }", new { }, ct);
        return [.. (data["teams"]?["nodes"]?.AsArray() ?? [])
            .Where(t => S(t, "id") is not null)
            .Select(t => new TrackerPlaceResponse(S(t, "key") is { } key ? $"{S(t, "name")} ({key})" : S(t, "name") ?? "Team", null, new TrackerSettings(TeamId: S(t, "id"))))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>The projects the person can create issues in, on each Jira site they allowed Pinmeld on.</summary>
    private async Task<(List<TrackerPlaceResponse>, string?)> JiraAsync(TrackerAccount account, CancellationToken ct)
    {
        var sites = TrackerAccounts.DataOf(account).Sites ?? [];
        if (sites.Count == 0)
        {
            return ([], "Your Atlassian account hasn't allowed Pinmeld on any Jira site. Connect Jira again and choose a site.");
        }

        var places = new List<TrackerPlaceResponse>();
        string? note = null;
        foreach (var site in sites.Take(10))
        {
            var settings = new TrackerSettings(Site: site.Url);
            try
            {
                var auth = await AuthAsync(account, settings, ct);
                var found = await GetAsync($"{auth.ApiBase}/rest/api/3/project/search?action=create&maxResults={Most}&orderBy=name", auth, ct);
                var host = Uri.TryCreate(site.Url, UriKind.Absolute, out var u) ? u.Host : site.Url;
                places.AddRange((found?["values"]?.AsArray() ?? [])
                    .Where(p => S(p, "key") is not null)
                    .Select(p => new TrackerPlaceResponse($"{S(p, "name")} ({S(p, "key")})", host, settings with { ProjectKey = S(p, "key") })));
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
            {
                note = $"Couldn't list the projects on {site.Url}: {ex.Message}";
            }
        }

        return (places, note);
    }

    /// <summary>
    /// The projects in the person's Azure DevOps organisations: found through their profile where Azure DevOps has one,
    /// else in the organisation they type (<paramref name="site"/>, a name or https://dev.azure.com/name).
    /// </summary>
    private async Task<(List<TrackerPlaceResponse>, string?)> AzureDevOpsAsync(TrackerAccount account, string? site, CancellationToken ct)
    {
        var auth = await AuthAsync(account, new TrackerSettings(), ct);
        var organisations = new List<string>();
        if (site?.Trim() is { Length: > 0 } typed)
        {
            var name = Uri.TryCreate(typed, UriKind.Absolute, out var u) && u.Host.Equals("dev.azure.com", StringComparison.OrdinalIgnoreCase)
                ? u.AbsolutePath.Trim('/').Split('/')[0]
                : typed.Trim('/');
            if (name.Length == 0 || name.Contains('/', StringComparison.Ordinal) || name.Contains(' ', StringComparison.Ordinal))
            {
                return ([], "Give the organisation's name, or its address like https://dev.azure.com/acme.");
            }

            organisations.Add(name);
        }
        else
        {
            try
            {
                var me = await GetAsync("https://app.vssps.visualstudio.com/_apis/profile/profiles/me?api-version=7.1", auth, ct);
                var found = await GetAsync($"https://app.vssps.visualstudio.com/_apis/accounts?memberId={E(S(me, "id") ?? "")}&api-version=7.1", auth, ct);
                organisations.AddRange((found?["value"]?.AsArray() ?? []).Select(o => S(o, "accountName")).OfType<string>());
            }
            catch (HttpRequestException)
            {
                // Some Entra accounts have no Azure DevOps profile (VSS011031): they type the organisation instead.
            }

            if (organisations.Count == 0)
            {
                return ([], "Type your Azure DevOps organisation (its name, or https://dev.azure.com/…) to see its projects.");
            }
        }

        var places = new List<TrackerPlaceResponse>();
        string? note = null;
        foreach (var organisation in organisations.Take(10))
        {
            var orgUrl = $"https://dev.azure.com/{E(organisation)}";
            try
            {
                var found = await GetAsync($"{orgUrl}/_apis/projects?$top={Most}&api-version=7.1", auth, ct);
                places.AddRange((found?["value"]?.AsArray() ?? [])
                    .Select(p => S(p, "name"))
                    .OfType<string>()
                    .Select(name => new TrackerPlaceResponse(name, organisation, new TrackerSettings(Site: orgUrl, ProjectKey: name))));
            }
            catch (HttpRequestException ex)
            {
                note = $"Couldn't list the projects in {organisation}: {ex.Message}";
            }
        }

        return ([.. places.OrderBy(p => p.Detail, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)], note);
    }
}

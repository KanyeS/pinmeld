using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Tests.Features;

public sealed record PersonalChoiceDto(Guid Id, string Kind, string Name, string PostsAs, string? Login, bool Personal);

/// <summary>
/// Someone with their own tracker account creates issues where the project has no tracker: in a repository of their
/// choosing, kept for them alone.
/// </summary>
public sealed partial class IssueTrackerTests
{
    /// <summary>A fake GitHub repository <paramref name="owner"/>/<paramref name="repo"/> that takes issues: #7 is created, then stays open.</summary>
    private void InstallPersonalRepo(string owner, string repo, string state = "open")
    {
        var api = $"{PinmeldApiFactory.GitHubApi}/repos/{owner}/{repo}";
        factory.Outbound.Responders[api] = (request, _) => request.Method == HttpMethod.Post
            ? Json(new { number = 7, html_url = $"{PinmeldApiFactory.GitHubWeb}/{owner}/{repo}/issues/7" }, HttpStatusCode.Created)
            : request.RequestUri!.AbsolutePath.EndsWith("/issues/7", StringComparison.Ordinal) ? Json(new { number = 7, state })
            : request.RequestUri.AbsolutePath.EndsWith("/comments", StringComparison.Ordinal) ? Json(Array.Empty<object>())
            : Json(new { name = repo, owner = new { login = owner }, has_issues = true });
    }

    private static async Task<HttpResponseMessage> CreatePersonalAsync(HttpClient client, Guid commentId, string owner, string repo) =>
        await client.PostAsJsonAsync($"/api/annotations/{commentId}/issues/personal",
            new { kind = "github", name = $"{owner}/{repo}", settings = new { owner, repo, apiUrl = PinmeldApiFactory.GitHubApi } });

    [Fact]
    public async Task People_list_the_repositories_their_own_account_can_create_issues_in()
    {
        InstallGitHubOAuth();
        var (admin, _, ana, _, _) = await ProjectAsync();
        using var _a = admin;
        using var _b = ana;
        await ConnectAccountAsync(ana, "ana-places");
        factory.Outbound.Responders[$"{PinmeldApiFactory.GitHubApi}/user/repos"] = (_, _) => Json(new object[]
        {
            new { name = "website", owner = new { login = "acme" }, has_issues = true, archived = false },
            new { name = "no-issues", owner = new { login = "acme" }, has_issues = false, archived = false },
            new { name = "old", owner = new { login = "acme" }, has_issues = true, archived = true },
            new { name = "notes", owner = new { login = "ana-places" }, has_issues = true, archived = false },
        });

        var all = await ana.GetFromJsonAsync<JsonElement>(new Uri("/api/me/tracker-accounts/github/places", UriKind.Relative));
        var narrowed = await ana.GetFromJsonAsync<JsonElement>(new Uri("/api/me/tracker-accounts/github/places?q=web", UriKind.Relative));

        Assert.Equal("ana-places", all.GetProperty("login").GetString());
        Assert.Equal(["acme/website", "ana-places/notes"], all.GetProperty("places").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        var website = narrowed.GetProperty("places").EnumerateArray().Single();
        Assert.Equal(("acme", "website"), (website.GetProperty("settings").GetProperty("owner").GetString(), website.GetProperty("settings").GetProperty("repo").GetString()));
        Assert.Equal("gho_ana-places", TokenOf(factory.Outbound.To($"{PinmeldApiFactory.GitHubApi}/user/repos").Last().Request));

        // Without an account of their own there's nothing to list.
        using var notConnected = await admin.GetAsync(new Uri("/api/me/tracker-accounts/github/places", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Conflict, notConnected.StatusCode);
    }

    [Fact]
    public async Task An_issue_in_a_repository_the_project_hasnt_connected_is_made_as_you_and_kept_for_you_alone()
    {
        InstallGitHubOAuth();
        InstallPersonalRepo("ana-personal", "side-project");
        var (admin, projectId, ana, anaMe, _) = await ProjectAsync();
        var (bob, _) = await Scenario.AddProjectMemberAsync(factory, admin, (await Scenario.CreateOrganizationAsync(admin)).Id, "Commenter");
        using var _a = admin;
        using var _b = ana;
        using var _c = bob;
        await ConnectAccountAsync(ana, "ana-personal");
        Assert.Empty(await ChoicesAsync(ana, projectId));

        var commentId = await CommentAsync(ana, projectId, "Footer overlaps the cart");
        using var created = await CreatePersonalAsync(ana, commentId, "ana-personal", "side-project");
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var issue = (await created.Content.ReadFromJsonAsync<IssueDto>())!;
        Assert.Equal(("github", "#7"), (issue.Kind, issue.Key));

        // Created as Ana, in her repository.
        var post = factory.Outbound.To($"{PinmeldApiFactory.GitHubApi}/repos/ana-personal/side-project/issues").Single(r => r.Request.Method == HttpMethod.Post);
        Assert.Equal("gho_ana-personal", TokenOf(post.Request));
        Assert.Contains("Footer overlaps the cart", post.Body, StringComparison.Ordinal);

        // Hers alone: offered to her again, not listed for the project's Admins.
        var mine = await ana.GetFromJsonAsync<List<PersonalChoiceDto>>(new Uri($"/api/projects/{projectId}/issue-trackers/choices", UriKind.Relative));
        var personal = Assert.Single(mine!);
        Assert.Equal(("ana-personal/side-project", "you", true), (personal.Name, personal.PostsAs, personal.Personal));
        var listed = await admin.GetFromJsonAsync<JsonElement>(new Uri($"/api/projects/{projectId}/issue-trackers", UriKind.Relative));
        Assert.Equal(0, listed.GetArrayLength());
        using var adminDelete = await admin.DeleteAsync(new Uri($"/api/projects/{projectId}/issue-trackers/{personal.Id}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, adminDelete.StatusCode);

        // Someone else can't create issues through it, even knowing its id.
        using var others = await admin.PostAsJsonAsync($"/api/annotations/{commentId}/issues", new { connectionId = personal.Id });
        Assert.Equal(HttpStatusCode.BadRequest, others.StatusCode);

        // A second issue there goes through the same personal connection.
        var second = await CommentAsync(ana, projectId, "Logo is blurry");
        using var again = await CreatePersonalAsync(ana, second, "ana-personal", "side-project");
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var connections = await db.IssueTrackerConnections.Where(c => c.ProjectId == projectId).ToListAsync();
        Assert.Equal(anaMe.Id, Assert.Single(connections).PersonalForUserId);

        // Kept in sync as hers: the issue closing in GitHub resolves the comment.
        InstallPersonalRepo("ana-personal", "side-project", state: "closed");
        await SyncAsync(issue.Id);
        Assert.Equal("Resolved", (await CommentJsonAsync(ana, commentId)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Creating_in_your_own_repository_needs_your_account_and_a_repository_it_can_see()
    {
        InstallGitHubOAuth();
        var (admin, projectId, ana, _, viewer) = await ProjectAsync();
        using var _a = admin;
        using var _b = ana;
        using var _c = viewer;
        var commentId = await CommentAsync(ana, projectId, "Typo in the heading");

        using var notConnected = await CreatePersonalAsync(ana, commentId, "ana-missing", "nowhere");
        Assert.Equal(HttpStatusCode.Conflict, notConnected.StatusCode);

        await ConnectAccountAsync(ana, "ana-missing");
        factory.Outbound.Responders[$"{PinmeldApiFactory.GitHubApi}/repos/ana-missing/nowhere"] = (_, _) => Json(new { message = "Not Found" }, HttpStatusCode.NotFound);
        using var noRepo = await CreatePersonalAsync(ana, commentId, "ana-missing", "nowhere");
        Assert.Equal(HttpStatusCode.BadGateway, noRepo.StatusCode);

        // Nothing is kept for a repository that couldn't be reached.
        Assert.Empty(await ChoicesAsync(ana, projectId));

        // Viewers can't create issues at all.
        using var asViewer = await CreatePersonalAsync(viewer, commentId, "ana-missing", "nowhere");
        Assert.Equal(HttpStatusCode.Forbidden, asViewer.StatusCode);
    }
}

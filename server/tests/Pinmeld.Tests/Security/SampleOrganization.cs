using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pinmeld.Api.Features.Notifications;
using Pinmeld.Domain.Docs;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Security;

/// <summary>An organisation with one of most things in it, and an Admin of it who isn't an administrator of the server.</summary>
internal sealed class SampleOrganization(HttpClient admin, Dictionary<string, string> ids) : IDisposable
{
    public HttpClient Admin => admin;

    /// <summary>The id of this organisation's thing a route's parameter names. Many routes just say <c>id</c>: the path says what of.</summary>
    public string? Id(Route route, string parameter) => parameter switch
    {
        "id" when route.Pattern.Contains("/data-sources/", StringComparison.Ordinal) => ids["dataSource"],
        "id" when route.Pattern.Contains("/integrations/", StringComparison.Ordinal) => ids["integration"],
        "id" when route.Pattern.Contains("/metrics/", StringComparison.Ordinal) => ids["metric"],
        "id" when route.Pattern.Contains("/shares/", StringComparison.Ordinal) => ids["share"],
        "id" when route.Pattern.Contains("/issue-trackers/", StringComparison.Ordinal) => ids["tracker"],
        "docId" when route.Pattern.Contains("/sitemap", StringComparison.Ordinal) => ids["siteMap"],
        "docId" when route.Pattern.Contains("/site", StringComparison.Ordinal) => ids["site"],
        "resourceType" => "project",
        "resourceId" => ids["projectId"],
        "principalType" => "user",
        "principalId" => ids["userId"],
        "kind" => "screenshot",
        _ => ids.GetValueOrDefault(parameter),
    };

    public static async Task<SampleOrganization> CreateAsync(PinmeldApiFactory factory)
    {
        using var root = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(root);
        var (admin, me) = await Scenario.AddMemberAsync(factory, root, org.Id, "Admin");
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        var team = await Scenario.CreateTeamAsync(admin, org.Id);
        var ids = new Dictionary<string, string>
        {
            ["orgId"] = org.Id.ToString(), ["projectId"] = project.Id.ToString(), ["teamId"] = team.Id.ToString(), ["userId"] = me.Id.ToString(),
        };

        async Task<string> Create(string name, string url, object body, string? inside = null)
        {
            using var response = await admin.PostJsonAsync(url, body);
            var created = await response.ReadAsync<JsonElement>(HttpStatusCode.Created);
            return ids[name] = (inside is null ? created : created.GetProperty(inside)).GetProperty("id").ToString();
        }

        var anchor = new { v = 1, css = "main > h1" };
        var geometry = new { x = 0.5, y = 0.5 };
        await Create("docId", $"/api/orgs/{org.Id}/docs", new { title = "Plan", projectId = project.Id });
        await Create("boardId", $"/api/orgs/{org.Id}/docs", new { title = "Board", kind = "board", projectId = project.Id });
        await Create("kanbanId", $"/api/orgs/{org.Id}/docs", new { title = "Kanban", kind = "kanban", projectId = project.Id });
        await Create("site", $"/api/orgs/{org.Id}/docs", new { title = "Prototype", kind = "site", projectId = project.Id });
        var siteMap = await Create("siteMap", $"/api/orgs/{org.Id}/docs", new { title = "Site map", kind = "sitemap", projectId = project.Id });
        await Create("runId", $"/api/docs/{siteMap}/sitemap/runs", new { startUrl = "https://acme.test/" });
        await Create("featureId", $"/api/projects/{project.Id}/features", new { name = "Checkout" });
        var comment = await Create("annotationId", $"/api/projects/{project.Id}/live/annotations",
            new { url = "https://acme.test/", kind = "Pin", body = "Look", anchor, geometry, viewportWidth = 1440 });
        await Create("replyId", $"/api/annotations/{comment}/replies", new { body = "Looking" });
        await Create("share", "/api/shares", new { kind = "project", projectId = project.Id });
        await Create("integration", $"/api/orgs/{org.Id}/integrations", new { kind = "webhook", url = "https://hooks.acme.test/x", events = new[] { "comment.created" } }, inside: "integration");
        await Create("invitationId", $"/api/orgs/{org.Id}/invitations", new { email = Identities.UniqueEmail(), role = "Viewer" });
        var source = await Create("dataSource", $"/api/orgs/{org.Id}/data-sources", new { kind = "sample", name = "Sample", spaces = new { general = true, projectIds = new[] { project.Id } } });
        await Create("metric", $"/api/orgs/{org.Id}/metrics", new { projectId = project.Id, dataSourceId = source, name = "Visits", query = new { series = "visits" } });
        var repo = $"web-{Guid.NewGuid():N}";
        factory.Outbound.Responders[$"https://api.github.com/repos/acme/{repo}"] = (_, _) =>
            new HttpResponseMessage { Content = JsonContent.Create(new { has_issues = true, permissions = new { push = true } }) };
        await Create("tracker", $"/api/projects/{project.Id}/issue-trackers", new { kind = "github", token = "ghp", settings = new { owner = "acme", repo } });
        return new SampleOrganization(admin, ids);
    }

    /// <summary>Adds <paramref name="count"/> more of most things, in the organisation and in the things it has.</summary>
    public async Task GrowAsync(PinmeldApiFactory factory, int count)
    {
        var (org, project) = (ids["orgId"], ids["projectId"]);
        var anchor = new { v = 1, css = "main > h1" };
        var geometry = new { x = 0.5, y = 0.5 };

        async Task<Guid> Create(string url, object body)
        {
            using var response = await admin.PostJsonAsync(url, body);
            var created = await response.ReadAsync<JsonElement>(HttpStatusCode.Created);
            return created.TryGetProperty("id", out var id) ? id.GetGuid() : Guid.Empty;
        }

        for (var i = 0; i < count; i++)
        {
            var name = Guid.NewGuid().ToString("N")[..12];
            var (member, me) = await Scenario.AddProjectMemberAsync(factory, admin, Guid.Parse(org), "Commenter");
            using var client = member;
            var team = await Scenario.CreateTeamAsync(admin, Guid.Parse(org));
            foreach (var (teamId, userId) in new[] { (team.Id.ToString(), me.Id.ToString()), (team.Id.ToString(), ids["userId"]), (ids["teamId"], me.Id.ToString()) })
            {
                await admin.PutJsonAsync($"/api/teams/{teamId}/members/{userId}", new { }).ExpectAsync(HttpStatusCode.NoContent);
            }

            await Scenario.GrantAsync(admin, Guid.Parse(project), team.Id, "Viewer", "team");
            var product = await Scenario.CreateProjectAsync(admin, Guid.Parse(org));
            await Create($"/api/projects/{project}/features", new { name = $"Feature {name}" });
            await Create($"/api/orgs/{org}/invitations", new { email = Identities.UniqueEmail(), role = "Viewer" });
            await Create($"/api/orgs/{org}/announcements", new { title = $"News {name}" });
            await Create($"/api/orgs/{org}/integrations", new { kind = "webhook", url = $"https://hooks.acme.test/{name}", events = new[] { "comment.created" } });
            await Create($"/api/orgs/{org}/metrics", new { projectId = project, dataSourceId = ids["dataSource"], name = $"Visits {name}", query = new { series = "visits" } });

            foreach (var space in new Guid?[] { null, Guid.Parse(project), product.Id })
            {
                await Create($"/api/orgs/{org}/docs", new { title = $"Doc {name}", folder = $"Folder {name}", projectId = space });
            }

            await Create($"/api/orgs/{org}/docs", new { title = $"Kanban {name}", kind = "kanban", projectId = project });
            await Create($"/api/orgs/{org}/docs", new { title = $"Map {name}", kind = "sitemap", projectId = project });
            await Create($"/api/docs/{ids["siteMap"]}/sitemap/runs", new { startUrl = $"https://acme.test/{name}" });
            var site = await Create($"/api/orgs/{org}/docs", new { title = $"Site {name}", kind = "site", projectId = project });

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            var slug = await db.HostedSites.Where(s => s.DocId == site).Select(s => s.Slug).SingleAsync();
            foreach (var url in new[] { "https://acme.test/", $"https://acme.test/{name}", $"https://{name}.test/", $"https://pinmeld.test/sites/{slug}/" })
            {
                var comment = await Create($"/api/projects/{project}/live/annotations",
                    new { url, kind = "Pin", body = $"See [[Doc {name}]]", anchor, geometry, viewportWidth = 1440 });
                using var reply = await client.PostJsonAsync($"/api/annotations/{comment}/replies", new { body = "Looking" });
                await reply.ReadAsync<JsonElement>(HttpStatusCode.Created);
            }

            using var answer = await client.PostJsonAsync($"/api/annotations/{ids["annotationId"]}/replies", new { body = $"Me too {name}" });
            await answer.ReadAsync<JsonElement>(HttpStatusCode.Created);

            // Tasks reach the database through live editing: these rows are what it saves.
            db.KanbanTasks.Add(new KanbanTask
            {
                DocId = Guid.Parse(ids["kanbanId"]), TaskId = name, OrganizationId = Guid.Parse(org), Key = $"KAN-{name}", Title = $"Task {name}", UpdatedAt = DateTime.UtcNow,
            });
            db.KanbanTaskAssignees.Add(new KanbanTaskAssignee { DocId = Guid.Parse(ids["kanbanId"]), TaskId = name, UserId = Guid.Parse(ids["userId"]) });
            await db.SaveChangesAsync();
        }

        // Send what all that queued: tests share one queue, and a full one makes the next test's messages wait.
        var dispatcher = factory.Services.GetRequiredService<NotificationDispatcher>();
        while (await dispatcher.RunOnceAsync(CancellationToken.None) > 0)
        {
        }
    }

    public void Dispose() => admin.Dispose();
}

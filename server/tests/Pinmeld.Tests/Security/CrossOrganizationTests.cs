using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Security;

/// <summary>
/// Someone from one organisation calls every endpoint there is with the ids of another organisation's things, and must get
/// nowhere. The routes come from the running app, so a new endpoint is tried without anyone remembering to.
/// <para>
/// What it can't tell is whether the right people <em>can</em> use an endpoint, or which role it needs: that's for each
/// feature's own tests.
/// </para>
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed partial class CrossOrganizationTests(PinmeldApiFactory factory)
{
    /// <summary>Not about one organisation's things: instance administration, the caller's own account, and what needs no sign-in.</summary>
    private static bool IsAboutAnOrganization(Route route) =>
        route.Method != "ANY" && !route.IsAnonymous && route.Parameters.Count > 0
        && route.Pattern.StartsWith("/api/", StringComparison.Ordinal)
        && !route.Pattern.StartsWith("/api/admin/", StringComparison.Ordinal)
        && !route.Pattern.StartsWith("/api/me/", StringComparison.Ordinal)
        && !route.Pattern.StartsWith("/api/mcp", StringComparison.Ordinal);

    [Fact]
    public async Task Nobody_reaches_another_organisations_things()
    {
        using var theirs = await Organization.CreateAsync(factory);
        using var ours = await Organization.CreateAsync(factory);
        var outsider = ours.Admin;
        var bodies = await RequestBodies.LoadAsync(outsider);
        var routes = Route.All(factory).Where(IsAboutAnOrganization).ToList();
        var problems = new List<string>();

        foreach (var route in routes)
        {
            var (status, body) = await CallAsync(outsider, route, theirs, bodies);
            // 404 (it doesn't exist, as far as they can tell) or 403. Anything else got past the door, or didn't reach it.
            if (status is not (HttpStatusCode.NotFound or HttpStatusCode.Forbidden))
            {
                problems.Add($"{route.Name}: {(int)status} {body}");
            }
        }

        Assert.True(problems.Count == 0,
            $"Of {routes.Count} endpoints, someone from another organisation should get 404 or 403 from each, but:\n" + string.Join('\n', problems));

        // The same calls do work for the organisation's own Admin (so the ids were right), after all of that (so nothing changed).
        var worked = new List<string>();
        foreach (var route in routes.Where(r => r.Method == "GET"))
        {
            if ((await CallAsync(theirs.Admin, route, theirs, bodies)).Status == HttpStatusCode.OK)
            {
                worked.Add(route.Name);
            }
        }

        Assert.True(worked.Count >= 40, $"Only {worked.Count} reads worked for the organisation's own Admin:\n" + string.Join('\n', worked));
    }

    private static async Task<(HttpStatusCode Status, string Body)> CallAsync(HttpClient client, Route route, Organization organization, RequestBodies bodies)
    {
        using var request = new HttpRequestMessage(new HttpMethod(route.Method), route.Path(name => organization.Id(route, name)) + bodies.QueryFor(route));
        if (route.Method is not ("GET" or "HEAD" or "DELETE"))
        {
            request.Content = bodies.For(route);
        }

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, body.Length > 300 ? body[..300] : body);
    }

    /// <summary>An organisation with one of most things in it, and an Admin of it who isn't an administrator of the server.</summary>
    private sealed class Organization(HttpClient admin, Dictionary<string, string> ids) : IDisposable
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

        public static async Task<Organization> CreateAsync(PinmeldApiFactory factory)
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
            return new Organization(admin, ids);
        }

        public void Dispose() => admin.Dispose();
    }

    /// <summary>
    /// A body and query each endpoint accepts, made from the API's own description: without them a request is refused as
    /// invalid before anyone asks whose thing it is.
    /// </summary>
    private sealed partial class RequestBodies(JsonNode document)
    {
        public static async Task<RequestBodies> LoadAsync(HttpClient client) =>
            new(JsonNode.Parse(await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative)))!);

        public HttpContent For(Route route)
        {
            var content = Operation(route)?["requestBody"]?["content"]?.AsObject().FirstOrDefault();
            return content is { Key: not null, Value: { } described } && content.Value.Key.Contains("json", StringComparison.Ordinal)
                ? JsonContent.Create(Example(described["schema"]))
                : JsonContent.Create(new { });
        }

        /// <summary>The query string with what the endpoint can't do without.</summary>
        public string QueryFor(Route route)
        {
            var required = (Operation(route)?["parameters"]?.AsArray() ?? [])
                .Where(p => p!["in"]!.GetValue<string>() == "query" && p["required"]?.GetValue<bool>() == true)
                .Select(p => $"{p!["name"]}={Uri.EscapeDataString(Example(p["schema"])!.ToString())}");
            return string.Join('&', required) is { Length: > 0 } query ? $"?{query}" : "";
        }

        private JsonNode? Operation(Route route) => document["paths"]!.AsObject()
            .FirstOrDefault(p => p.Key == Constraint().Replace(route.Pattern, "}").TrimEnd('/')).Value?[route.Method.ToLowerInvariant()];

        [GeneratedRegex(@":[^}/]+\}")]
        private static partial Regex Constraint();

        private JsonNode? Example(JsonNode? schema)
        {
            if (schema?["$ref"]?.GetValue<string>() is { } reference)
            {
                return Example(document["components"]!["schemas"]![reference.Split('/')[^1]]);
            }

            if (schema?["enum"]?.AsArray() is { Count: > 0 } values)
            {
                return values.First(v => v is not null)!.DeepClone();
            }

            if (schema?["oneOf"]?.AsArray() is { Count: > 0 } options)
            {
                return Example(options[^1]);
            }

            var type = schema?["type"] is JsonArray types ? types.Select(t => t!.GetValue<string>()).First(t => t != "null") : schema?["type"]?.GetValue<string>();
            return type switch
            {
                "string" when schema!["format"]?.GetValue<string>() == "uuid" => Guid.NewGuid().ToString(),
                "string" when schema!["format"]?.GetValue<string>() == "date-time" => "2027-01-31T00:00:00Z",
                "string" => "x",
                "integer" or "number" => schema!["minimum"]?.DeepClone() ?? 1,
                "boolean" => true,
                "array" => new JsonArray(),
                _ => new JsonObject((schema?["properties"]?.AsObject() ?? []).Select(p =>
                    KeyValuePair.Create(p.Key, p.Key == "email" ? "someone@example.test" : Example(p.Value)))),
            };
        }
    }
}

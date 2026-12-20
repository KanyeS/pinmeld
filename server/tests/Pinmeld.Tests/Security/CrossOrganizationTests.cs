using System.Net;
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
public sealed class CrossOrganizationTests(PinmeldApiFactory factory)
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
        using var theirs = await SampleOrganization.CreateAsync(factory);
        using var ours = await SampleOrganization.CreateAsync(factory);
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

    private static async Task<(HttpStatusCode Status, string Body)> CallAsync(HttpClient client, Route route, SampleOrganization organization, RequestBodies bodies)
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
}

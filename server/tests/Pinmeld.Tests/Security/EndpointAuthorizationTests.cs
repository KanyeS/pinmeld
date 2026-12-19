using System.Net;
using System.Net.Http.Json;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Security;

/// <summary>
/// Every route the server has, found by asking the running app, so a new endpoint is checked without anyone remembering to:
/// it must say who can call it, and only the routes in <see cref="Public"/> may be open to people who aren't signed in.
/// Who may see what once signed in is up to <see cref="CrossOrganizationTests"/> and each feature's own tests.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class EndpointAuthorizationTests(PinmeldApiFactory factory)
{
    /// <summary>
    /// The routes anyone can call, and why that's safe. Adding one here is a security decision: say what protects it instead
    /// of sign-in.
    /// </summary>
    private static readonly Dictionary<string, string> Public = new(StringComparer.Ordinal)
    {
        ["GET /auth/login"] = "signing in",
        ["GET /auth/providers"] = "signing in",
        ["GET /auth/denied"] = "signing in",
        ["POST /auth/logout"] = "only ends the caller's own session",
        ["GET /connect/authorize"] = "OAuth: sends people to sign in first",
        ["POST /connect/authorize"] = "OAuth: sends people to sign in first",
        ["POST /connect/token"] = "OAuth: needs a code or refresh token",
        ["POST /connect/register"] = "OAuth: apps register themselves (RFC 7591), rate limited",
        ["ANY /health/live"] = "says only that the server is up",
        ["ANY /health/ready"] = "says only that the server is up",
        ["GET /openapi/{documentName}.json"] = "the API's description, the same on every server",
        ["GET /api/system/version"] = "the server's version",
        ["GET /api/appearance"] = "the colours of the sign-in and share pages",
        ["ANY /{*path:nonfile}"] = "the web app's own page",
        ["GET /api/public/shares/{token}"] = "a share link's token",
        ["GET /api/public/shares/{token}/screenshots/{commentId:guid}"] = "a share link's token",
        ["GET /api/public/shares/{token}/pictures/{pictureId}"] = "a share link's token",
        ["GET /api/public/shares/{token}/videos/{videoId}"] = "a share link's token",
        ["GET /media/{file}"] = "a long random name, made when a comment's picture goes in an issue",
        ["GET /sites/{slug}/{**path}"] = "a hosted site's unguessable address",
        ["HEAD /sites/{slug}/{**path}"] = "a hosted site's unguessable address",
        ["POST /sites/{slug}/__pinmeld-accept"] = "only remembers a choice in the caller's own browser",
        ["POST /api/sites/uploads"] = "a single-use upload token",
        ["POST /api/docs/videos/uploads"] = "a single-use upload token",
        ["POST /api/figma/webhook"] = "the webhook's passcode",
        ["GET /api/demo/guide/{name}"] = "the feature guide's pictures, public on GitHub too",
        ["POST /api/crawler/claim"] = "the crawler's key",
        ["POST /api/crawler/runs/{runId:guid}/pages"] = "the crawler's key",
        ["POST /api/crawler/runs/{runId:guid}/finish"] = "the crawler's key",
        ["PUT /api/crawler/runs/{runId:guid}/screenshot"] = "the crawler's key",
        ["POST /api/updater/plan"] = "the updater's key",
        ["POST /api/updater/backup"] = "the updater's key",
        ["POST /api/updater/result"] = "the updater's key",
    };

    [Fact]
    public void Every_endpoint_requires_sign_in_or_is_on_the_public_list()
    {
        var routes = Route.All(factory);
        Assert.True(routes.Count > 200, $"Only {routes.Count} routes found: is this still looking in the right place?");

        var undeclared = routes.Where(r => !r.IsAnonymous && !r.RequiresSignIn).Select(r => r.Name).ToList();
        Assert.True(undeclared.Count == 0,
            "These endpoints don't say who can call them. Add .RequireAuthorization(), or .AllowAnonymous() and a line in "
            + $"{nameof(EndpointAuthorizationTests)}.{nameof(Public)} if anyone may:\n" + string.Join('\n', undeclared));

        var open = routes.Where(r => r.IsAnonymous).Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
        var unlisted = open.Except(Public.Keys).ToList();
        Assert.True(unlisted.Count == 0,
            $"These endpoints are open to everyone but aren't in {nameof(EndpointAuthorizationTests)}.{nameof(Public)}. Require sign-in, or add "
            + "each with what protects it:\n" + string.Join('\n', unlisted));

        var gone = Public.Keys.Except(open).ToList();
        Assert.True(gone.Count == 0, $"Take these out of {nameof(Public)}: they're gone, or need sign-in now:\n" + string.Join('\n', gone));
    }

    [Fact]
    public async Task Nothing_else_answers_someone_who_is_not_signed_in()
    {
        using var stranger = factory.CreateBrowserClient();
        var let = new List<string>();
        foreach (var route in Route.All(factory).Where(r => !r.IsAnonymous && r.Method != "ANY"))
        {
            using var request = new HttpRequestMessage(new HttpMethod(route.Method), route.Path(_ => null));
            if (route.Method is not ("GET" or "HEAD" or "DELETE"))
            {
                request.Content = JsonContent.Create(new { });
            }

            using var response = await stranger.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.Unauthorized)
            {
                let.Add($"{route.Name}: {(int)response.StatusCode}");
            }
        }

        Assert.True(let.Count == 0, "Without signing in, these should answer 401:\n" + string.Join('\n', let));
    }

    [Fact]
    public async Task A_missing_file_is_not_found_rather_than_a_reason_to_sign_in()
    {
        using var stranger = factory.CreateBrowserClient();
        using var response = await stranger.GetAsync(new Uri("/no-such-file.png", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}

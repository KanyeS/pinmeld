using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Web;
using Pinmeld.Api.Auth;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Auth;

/// <summary>
/// Administrators see whether a tracker app or sign-in provider is really set up: the server sends its token endpoint a
/// made-up code with the real credentials and reads whether the client or only the code was refused.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class OAuthClientCheckTests(PinmeldApiFactory factory)
{
    private const string GitHubToken = $"{PinmeldApiFactory.GitHubWeb}/login/oauth/access_token";

    /// <summary>Answers each provider really gives to a made-up code.</summary>
    [Theory]
    // Right credentials: only the code is refused.
    [InlineData(200, """{"error":"bad_verification_code","error_description":"The code passed is incorrect or expired."}""", OAuthClientCheck.Working)]
    [InlineData(400, """{"error":"invalid_grant","error_description":"Malformed auth code."}""", OAuthClientCheck.Working)]
    [InlineData(400, """{"error":"invalid_grant","error_description":"The provided authorization grant is invalid, expired, revoked, does not match the redirection URI used in the authorization request, or was issued to another client."}""", OAuthClientCheck.Working)]
    [InlineData(400, """{"error":"unauthorized_client","error_description":"client is not authorized"}""", OAuthClientCheck.Working)]
    [InlineData(200, "error=bad_verification_code&error_description=The+code+passed+is+incorrect", OAuthClientCheck.Working)]
    // Wrong credentials.
    [InlineData(200, """{"error":"incorrect_client_credentials","error_description":"The client_id and/or client_secret passed are incorrect."}""", OAuthClientCheck.Failed)]
    [InlineData(401, """{"error":"invalid_client","error_description":"Unauthorized"}""", OAuthClientCheck.Failed)]
    [InlineData(400, """{"error":"unauthorized_client","error_description":"invalid client secret"}""", OAuthClientCheck.Failed)]
    [InlineData(401, """{"error":"access_denied","error_description":"Unauthorized"}""", OAuthClientCheck.Failed)]
    [InlineData(400, """{"error":"unauthorized_client","error_description":"AADSTS700016: Application with identifier 'x' was not found in the directory."}""", OAuthClientCheck.Failed)]
    // Callback URL not registered.
    [InlineData(200, """{"error":"redirect_uri_mismatch","error_description":"The redirect_uri MUST match the registered callback URL for this application."}""", OAuthClientCheck.Failed)]
    [InlineData(400, """{"error":"unauthorized_client","error_description":"unexpected redirect URI"}""", OAuthClientCheck.Failed)]
    // Can't tell.
    [InlineData(500, "<html>Bad gateway</html>", OAuthClientCheck.Unknown)]
    [InlineData(400, """{"error":"temporarily_unavailable"}""", OAuthClientCheck.Unknown)]
    [InlineData(404, "", OAuthClientCheck.Failed)]
    public void Answers_to_a_made_up_code_say_whether_the_client_was_accepted(int status, string body, string expected)
    {
        var (result, message) = OAuthClientCheck.Classify("Tracker", status, body, new Uri("https://tracker.test/token"));

        Assert.Equal(expected, result);
        Assert.NotEmpty(message);
    }

    [Fact]
    public void A_callback_problem_says_so()
    {
        var (_, message) = OAuthClientCheck.Classify("GitHub", 200, """{"error":"redirect_uri_mismatch"}""", null);

        Assert.Contains("callback URL", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_tracker_app_is_checked_with_its_real_credentials_and_callback_and_a_made_up_code()
    {
        using var admin = await factory.SignInAsAdminAsync();
        factory.Outbound.Responders.TryGetValue(GitHubToken, out var before);
        try
        {
            factory.Outbound.Responders[GitHubToken] = (_, _) => Json("""{"error":"bad_verification_code"}""");
            var working = await CheckAsync(admin, "/api/admin/tracker-apps/github/check");

            factory.Outbound.Responders[GitHubToken] = (_, _) => Json("""{"error":"incorrect_client_credentials","error_description":"The client_id and/or client_secret passed are incorrect."}""");
            var failed = await CheckAsync(admin, "/api/admin/tracker-apps/github/check");

            Assert.Equal(OAuthClientCheck.Working, working.GetProperty("status").GetString());
            Assert.Equal(OAuthClientCheck.Failed, failed.GetProperty("status").GetString());
            Assert.Contains("client_secret passed are incorrect", failed.GetProperty("message").GetString(), StringComparison.Ordinal);

            var form = HttpUtility.ParseQueryString(factory.Outbound.To(GitHubToken).Last().Body);
            Assert.Equal(("gh-client", "gh-secret", OAuthClientCheck.Code), (form["client_id"], form["client_secret"], form["code"]));
            Assert.Equal("http://localhost/api/me/tracker-accounts/github/callback", form["redirect_uri"]);
        }
        finally
        {
            if (before is null)
            {
                factory.Outbound.Responders.TryRemove(GitHubToken, out _);
            }
            else
            {
                factory.Outbound.Responders[GitHubToken] = before;
            }
        }
    }

    [Fact]
    public async Task Only_set_up_trackers_and_known_providers_can_be_checked_and_only_by_administrators()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var (person, _) = await Scenario.AddMemberAsync(factory, admin, (await Scenario.CreateOrganizationAsync(admin)).Id, "Owner");

        using var unknown = await admin.PostAsync(new Uri("/api/admin/tracker-apps/trello/check", UriKind.Relative), null);
        using var unknownProvider = await admin.PostAsync(new Uri("/api/admin/sign-in-providers/nobody/check", UriKind.Relative), null);
        using var notAdmin = await person.PostAsync(new Uri("/api/admin/tracker-apps/github/check", UriKind.Relative), null);

        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownProvider.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, notAdmin.StatusCode);
    }

    [Fact]
    public async Task A_sign_in_provider_is_checked_at_its_token_endpoint()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var list = await admin.GetFromJsonAsync<JsonElement>(new Uri("/api/admin/sign-in-providers", UriKind.Relative));
        var oidc = list.GetProperty("providers").EnumerateArray().First(p => p.GetProperty("kind").GetString() == "oidc").GetProperty("id").GetString();

        // The fake provider refuses the made-up code with invalid_grant, as a real one does once it has accepted the client.
        var result = await CheckAsync(admin, $"/api/admin/sign-in-providers/{oidc}/check");

        Assert.Equal(OAuthClientCheck.Working, result.GetProperty("status").GetString());
    }

    private static async Task<JsonElement> CheckAsync(HttpClient client, string path)
    {
        using var response = await client.PostAsync(new Uri(path, UriKind.Relative), null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

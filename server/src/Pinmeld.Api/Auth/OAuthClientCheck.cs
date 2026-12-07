using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace Pinmeld.Api.Auth;

/// <param name="Status">
/// <c>working</c>: the provider accepted the client ID and secret (and the callback URL, where it checks that first).
/// <c>failed</c>: it refused them, or couldn't be reached. <c>unknown</c>: it answered something this check doesn't recognise.
/// </param>
/// <param name="Message">What the provider said, in words for the administrator.</param>
public sealed record OAuthCheckResponse(
    [property: AllowedValues(OAuthClientCheck.Working, OAuthClientCheck.Failed, OAuthClientCheck.Unknown)] string Status,
    string Message,
    DateTime CheckedAt);

/// <summary>
/// Checks an OAuth app's credentials without anyone signing in: its token endpoint is sent a made-up authorization code
/// with the real client ID, secret and callback URL. Providers check the client before the code, so "that code is no good"
/// means the credentials were accepted, and "unknown client" or "wrong secret" means they weren't. Nothing is granted.
/// </summary>
internal static class OAuthClientCheck
{
    public const string Working = "working";
    public const string Failed = "failed";
    public const string Unknown = "unknown";

    /// <summary>The made-up authorization code sent; no provider has issued it.</summary>
    public const string Code = "pinmeld-setup-check";

    /// <summary>A PKCE verifier to go with it (43+ characters), for providers that want one before they look at the code.</summary>
    public const string Verifier = "pinmeld-setup-check-pinmeld-setup-check-0000";

    /// <summary>Errors that mean the client was accepted and only the made-up code was refused.</summary>
    private static readonly HashSet<string> CodeRefused = new(StringComparer.Ordinal) { "invalid_grant", "bad_verification_code" };

    /// <summary>Errors that mean the client ID or secret was refused.</summary>
    private static readonly HashSet<string> ClientRefused = new(StringComparer.Ordinal)
    {
        "invalid_client", "unauthorized_client", "incorrect_client_credentials", "access_denied",
    };

    /// <summary>Sends <paramref name="request"/> (a token request with <see cref="Code"/>) and says what the answer means.</summary>
    /// <param name="provider">The provider's name, for the message.</param>
    public static async Task<OAuthCheckResponse> RunAsync(HttpClient client, HttpRequestMessage request, string provider, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        int status;
        string text;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await client.SendAsync(request, timeout.Token);
            status = (int)response.StatusCode;
            text = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new(Failed, $"Couldn't reach {provider} at {request.RequestUri?.GetLeftPart(UriPartial.Path)}. Check the address, and that the server can reach it.", now);
        }

        var (result, message) = Classify(provider, status, text, request.RequestUri);
        return new(result, message, now);
    }

    /// <summary>What a token endpoint's answer to the made-up code means: a status and a message.</summary>
    internal static (string Status, string Message) Classify(string provider, int httpStatus, string body, Uri? url)
    {
        if (httpStatus == 404)
        {
            return (Failed, $"There's no token endpoint at {url?.GetLeftPart(UriPartial.Path)}. Check the address.");
        }

        var (error, description) = Error(body);
        var said = description is { Length: > 0 } ? $" {provider} said: \"{Shorten(description)}\"" : error is { Length: > 0 } ? $" {provider} said: {error}" : "";

        // A real token can't come back for a made-up code, but if one does the client was certainly accepted.
        if (httpStatus is >= 200 and < 300 && error is null)
        {
            return body.Contains("access_token", StringComparison.Ordinal)
                ? (Working, $"{provider} accepted the client ID and secret.")
                : (Unknown, $"{provider} answered without saying whether the client ID and secret are right.{said}");
        }

        if (error is null)
        {
            return (Unknown, $"{provider} answered {httpStatus} without an OAuth error, so this couldn't tell whether the app is set up right.{said}");
        }

        if (IsRedirectProblem(error, description))
        {
            return (Failed, $"{provider} accepted the client ID and secret but not the callback URL. Register the callback URL shown here in the app.{said}");
        }

        // Gitea and Forgejo say unauthorized_client for an unknown code too, after checking the secret and callback URL.
        if (CodeRefused.Contains(error) || (error == "unauthorized_client" && description?.Contains("client is not authorized", StringComparison.OrdinalIgnoreCase) == true))
        {
            return (Working, $"{provider} accepted the client ID and secret.");
        }

        if (ClientRefused.Contains(error))
        {
            return (Failed, $"{provider} refused the client ID or secret. Check both are copied from the same app, with nothing missing.{said}");
        }

        return (Unknown, $"{provider} refused the check in a way it doesn't recognise, so the app may or may not be set up right.{said}");
    }

    /// <summary>
    /// The callback URL isn't registered: GitHub and Google say redirect_uri_mismatch, Gitea and Forgejo "unexpected redirect
    /// URI", Entra AADSTS50011. A refused code whose description mentions redirects (GitLab's does) isn't one.
    /// </summary>
    private static bool IsRedirectProblem(string error, string? description) =>
        error == "redirect_uri_mismatch"
        || (!CodeRefused.Contains(error) && description is { } d
            && !d.Contains("client is not authorized", StringComparison.OrdinalIgnoreCase)
            && (d.Contains("redirect uri", StringComparison.OrdinalIgnoreCase) || d.Contains("redirect_uri", StringComparison.OrdinalIgnoreCase)
                || d.Contains("AADSTS50011", StringComparison.Ordinal)));

    /// <summary>The OAuth <c>error</c> and <c>error_description</c> in a JSON (or form-encoded, as older GitHub sends) answer.</summary>
    private static (string? Error, string? Description) Error(string body)
    {
        var text = body.Trim();
        if (text.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                string? Get(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                return (Get("error"), Get("error_description") ?? Get("message"));
            }
            catch (JsonException)
            {
                return (null, null);
            }
        }

        if (text.Contains("error=", StringComparison.Ordinal))
        {
            var form = System.Web.HttpUtility.ParseQueryString(text);
            return (form["error"], form["error_description"]);
        }

        return (null, null);
    }

    private static string Shorten(string text)
    {
        var line = text.ReplaceLineEndings(" ");
        return line.Length > 300 ? line[..300] + "…" : line;
    }
}

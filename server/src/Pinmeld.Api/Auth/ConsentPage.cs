using Microsoft.AspNetCore.Antiforgery;
using OpenIddict.Abstractions;
using Pinmeld.Api.Auth.Pages;
using Pinmeld.Api.Html;

namespace Pinmeld.Api.Auth;

/// <summary>
/// "Allow this app to use Pinmeld as you?" Shown once per app and person, after sign-in. The form posts the original
/// authorization request back with the answer, protected by an antiforgery token.
/// </summary>
internal static class ConsentPage
{
    /// <summary>
    /// The page's own CSP. Above all, no other site may frame it: a framed "Allow" button can be clickjacked.
    /// Its only style is inline, and its only form posts back here, which then sends the browser on to the app.
    /// </summary>
    internal const string Policy =
        "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";

    /// <summary>
    /// <see cref="Policy"/> with the app's own origin allowed as a form target too. Browsers apply form-action to the
    /// redirects that follow a form, so with 'self' alone, Chrome blocks the answer's redirect to the app (a localhost
    /// callback, say) and "Allow" does nothing. The redirect address was already checked against the app's registration.
    /// </summary>
    internal static string PolicyFor(string? redirectUri) =>
        Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? Policy.Replace("form-action 'self'", $"form-action 'self' {uri.GetLeftPart(UriPartial.Authority)}", StringComparison.Ordinal)
            : Policy;

    public static Task<IResult> RenderAsync(HttpContext context, IAntiforgery antiforgery, OpenIddictRequest request, string appName, string userName, bool expired)
    {
        context.Response.Headers.ContentSecurityPolicy = PolicyFor(request.RedirectUri);
        context.Response.Headers.XFrameOptions = "DENY";

        var tokens = antiforgery.GetAndStoreTokens(context);
        var redirectHost = Uri.TryCreate(request.RedirectUri, UriKind.Absolute, out var redirect) ? redirect.Authority : request.RedirectUri ?? "";
        return HtmlPages.RenderAsync<Consent>(context, new()
        {
            [nameof(Consent.AppName)] = appName,
            [nameof(Consent.UserName)] = userName,
            [nameof(Consent.RedirectHost)] = redirectHost,
            // Apps that registered themselves chose their own name, so anyone could call theirs "Claude". The page says so, and
            // points at the one thing they can't fake: where the app sends you back to.
            [nameof(Consent.Unverified)] = request.ClientId?.StartsWith(McpResource.DynamicClientPrefix, StringComparison.Ordinal) == true,
            [nameof(Consent.Expired)] = expired,
            [nameof(Consent.FormAction)] = $"{context.Request.PathBase}{context.Request.Path}",
            [nameof(Consent.HiddenFields)] = request.GetParameters()
                .Where(p => p.Key is not ("consent" or "__RequestVerificationToken"))
                .Select(p => KeyValuePair.Create(p.Key, (string?)p.Value ?? ""))
                .Append(KeyValuePair.Create(tokens.FormFieldName, tokens.RequestToken ?? ""))
                .ToList(),
        });
    }
}

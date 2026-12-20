using Microsoft.AspNetCore;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Api.Auth.Pages;
using Pinmeld.Api.Html;
using Microsoft.AspNetCore.Antiforgery;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Pinmeld.Api.Auth;

internal static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapPinmeldAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/auth").WithTags("Auth").AllowAnonymous().RequireRateLimiting(AuthenticationSetup.AuthRateLimitPolicy);

        // Browser navigation: starts sign-in with the chosen provider, then returns to returnUrl (local paths only).
        // Without a provider, the only configured one is used, or a page lets the user choose.
        auth.MapGet("/login", async (string? provider, string? returnUrl, SignInProviders signIn, HttpContext context) =>
        {
            var providers = signIn.All;
            var safeReturnUrl = SafeReturnUrl(returnUrl);
            var chosen = provider is { Length: > 0 }
                ? providers.FirstOrDefault(p => p.Id == provider)
                : providers.Count == 1 ? providers[0] : null;

            if (chosen is not null)
            {
                return Results.Challenge(new AuthenticationProperties { RedirectUri = safeReturnUrl }, [AuthSchemes.ForProvider(chosen.Id)]);
            }

            if (provider is { Length: > 0 })
            {
                return Results.NotFound();
            }

            return providers.Count == 0
                ? await HtmlPages.RenderAsync<NoSignInProviders>(context, statusCode: StatusCodes.Status503ServiceUnavailable)
                : await HtmlPages.RenderAsync<SignInChooser>(context, new()
                {
                    [nameof(SignInChooser.Providers)] = providers,
                    [nameof(SignInChooser.ReturnUrl)] = safeReturnUrl,
                });
        }).ExcludeFromDescription();

        auth.MapGet("/providers", (SignInProviders signIn) => signIn.All)
            .WithSummary("The sign-in providers configured on this server");

        auth.MapPost("/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(AuthSchemes.Cookie);
            return Results.NoContent();
        }).Produces(StatusCodes.Status204NoContent).WithSummary("End the browser session");

        auth.MapGet("/denied", (string? reason, HttpContext context) =>
                HtmlPages.RenderAsync<SignInDenied>(context, new() { [nameof(SignInDenied.Reason)] = reason }))
            .ExcludeFromDescription();

        var connect = app.MapGroup("/connect").AllowAnonymous().ExcludeFromDescription().RequireRateLimiting(AuthenticationSetup.AuthRateLimitPolicy);
        connect.MapMethods("/authorize", [HttpMethods.Get, HttpMethods.Post], AuthorizeAsync);
        connect.MapPost("/token", TokenAsync);
        app.MapClientRegistrationEndpoints();

        return app;
    }

    /// <summary>
    /// OAuth authorization endpoint. If there's no session cookie yet, the user is sent to sign in (choosing a provider if
    /// there are several) and returned here.
    /// <list type="bullet">
    /// <item>The browser extension is first-party: consent is implicit.</item>
    /// <item>Apps that registered themselves (MCP clients such as Claude) need the person to allow them, once: a consent
    /// page, then a permanent authorization that later sign-ins reuse and the person can revoke under "Connected apps".</item>
    /// </list>
    /// Tokens carry the <c>resource</c> the client asked for (RFC 8707) as their audience; the MCP endpoint requires its own.
    /// </summary>
    private static async Task<IResult> AuthorizeAsync(
        HttpContext context, PinmeldDbContext db, IOpenIddictApplicationManager applications, IOpenIddictAuthorizationManager authorizations,
        IAntiforgery antiforgery, AuditLog audit)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

        var session = await context.AuthenticateAsync(AuthSchemes.Cookie);
        if (!session.Succeeded)
        {
            var parameters = context.Request.HasFormContentType ? [.. context.Request.Form] : context.Request.Query.ToList();
            return Results.Challenge(
                new AuthenticationProperties { RedirectUri = context.Request.PathBase + context.Request.Path + QueryString.Create(parameters) },
                [AuthSchemes.Cookie]);
        }

        var userId = Guid.Parse(session.Principal!.FindFirst(PinmeldClaims.Subject)!.Value);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, context.RequestAborted);
        if (user is null || user.IsDisabled)
        {
            return Forbid(Errors.AccessDenied, "The account is disabled.");
        }

        // The only resource a token can be for is this server's MCP endpoint.
        var resources = request.GetResources();
        if (resources.Any(r => !string.Equals(r, McpResource.Uri(context.Request), StringComparison.Ordinal)))
        {
            return Forbid(Errors.InvalidTarget, $"The only resource this server issues tokens for is {McpResource.Uri(context.Request)}.");
        }

        // Apps that register themselves (MCP clients) are for the MCP endpoint only. Without the resource their tokens would
        // have no audience, like the extension's, and work on the whole API: they have to ask for the MCP endpoint.
        if (request.ClientId?.StartsWith(McpResource.DynamicClientPrefix, StringComparison.Ordinal) == true && resources.IsDefaultOrEmpty)
        {
            return Forbid(Errors.InvalidTarget, $"Ask for a token for {McpResource.Uri(context.Request)} (the resource parameter): it's what apps that register themselves can use.");
        }

        var principal = PrincipalFactory.CreateTokenPrincipal(user, request.GetScopes());
        principal.SetResources(resources);
        var signIn = Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

        var application = await applications.FindByClientIdAsync(request.ClientId!, context.RequestAborted)
            ?? throw new InvalidOperationException("The client application can't be found.");
        if (await applications.GetConsentTypeAsync(application, context.RequestAborted) != ConsentTypes.Explicit)
        {
            return signIn;
        }

        // Allowed before, for these scopes: carry on.
        var applicationId = await applications.GetIdAsync(application, context.RequestAborted);
        var subject = user.Id.ToString();
        await foreach (var existing in authorizations.FindAsync(subject, applicationId, Statuses.Valid, AuthorizationTypes.Permanent, principal.GetScopes(), context.RequestAborted))
        {
            principal.SetAuthorizationId(await authorizations.GetIdAsync(existing, context.RequestAborted));
            return signIn;
        }

        var name = await applications.GetDisplayNameAsync(application, context.RequestAborted) ?? request.ClientId!;
        var decision = context.Request.HasFormContentType ? context.Request.Form["consent"].ToString() : "";
        if (decision is "allow" or "deny")
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return await ConsentPage.RenderAsync(context, antiforgery, request, name, user.DisplayName, expired: true);
            }

            if (decision == "deny")
            {
                return Forbid(Errors.AccessDenied, "You didn't allow this app to use Pinmeld.");
            }

            var authorization = await authorizations.CreateAsync(principal, subject, applicationId!, AuthorizationTypes.Permanent, principal.GetScopes(), context.RequestAborted);
            principal.SetAuthorizationId(await authorizations.GetIdAsync(authorization, context.RequestAborted));
            audit.Record("app_authorized", null, "application", request.ClientId, new { name, redirect = request.RedirectUri }, user.Id);
            await db.SaveChangesAsync(context.RequestAborted);
            return signIn;
        }

        return await ConsentPage.RenderAsync(context, antiforgery, request, name, user.DisplayName, expired: false);
    }

    /// <summary>Exchanges an authorization code or refresh token. The user is re-checked every time, so disabling them or "sign out everywhere" stops refreshes.</summary>
    private static async Task<IResult> TokenAsync(HttpContext context, PinmeldDbContext db)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");
        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
        {
            return Forbid(Errors.UnsupportedGrantType, "Only authorization_code and refresh_token are supported.");
        }

        var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = result.Principal;
        var subject = principal?.GetClaim(Claims.Subject);
        var user = Guid.TryParse(subject, out var userId)
            ? await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, context.RequestAborted)
            : null;

        if (user is null || user.IsDisabled || user.SecurityStamp != principal!.GetClaim(PinmeldClaims.SecurityStamp))
        {
            return Forbid(Errors.InvalidGrant, "The token is no longer valid. Sign in again.");
        }

        // Keep what the code or refresh token was for: its resources (audience) and the person's authorization of the app.
        var refreshed = PrincipalFactory.CreateTokenPrincipal(user, principal!.GetScopes());
        refreshed.SetResources(principal!.GetResources());
        refreshed.SetAuthorizationId(principal!.GetAuthorizationId());
        return Results.SignIn(refreshed, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static IResult Forbid(string error, string description) => Results.Forbid(
        new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        }),
        [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);

    internal static string SafeReturnUrl(string? returnUrl) =>
        returnUrl is { Length: > 0 } url && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'))
            ? url
            : "/";
}

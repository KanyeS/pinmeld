using System.Threading.RateLimiting;
using Pinmeld.Api.Access;
using Pinmeld.Api.Auditing;
using Pinmeld.Infrastructure;
using Pinmeld.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;
using OpenIddict.Server;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Pinmeld.Api.Auth;

internal static partial class AuthenticationSetup
{
    public const string AuthRateLimitPolicy = "auth";

    public static IServiceCollection AddPinmeldAuth(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var authSection = configuration.GetSection(PinmeldAuthOptions.SectionName);
        services.AddOptions<PinmeldAuthOptions>().Bind(authSection);
        var authOptions = authSection.Get<PinmeldAuthOptions>() ?? new PinmeldAuthOptions();
        var allowInsecureHttp = authOptions.AllowInsecureHttp || environment.IsDevelopment();
        authOptions.Validate(allowInsecureHttp);

        services.AddHttpContextAccessor();
        services.AddMemoryCache();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<SessionGuard>();
        services.AddScoped<CurrentUser>();
        services.AddScoped<AccessService>();
        services.AddScoped<AuditLog>();
        services.AddScoped<SignInService>();

        // Data Protection protects the session cookie and OAuth correlation cookies. Keys are stored on the data volume.
        services.AddDataProtection().SetApplicationName("pinmeld");
        services.AddOptions<KeyManagementOptions>()
            .Configure<DataPaths, ILoggerFactory>((o, paths, loggers) =>
                o.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(Path.Combine(paths.Keys, "dataprotection")), loggers));

        var authentication = services
            .AddAuthentication(o =>
            {
                o.DefaultScheme = AuthSchemes.Default;
                o.DefaultChallengeScheme = AuthSchemes.Default;
            })
            .AddPolicyScheme(AuthSchemes.Default, displayName: null, o => o.ForwardDefaultSelector = context =>
                context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                    ? OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme
                    : AuthSchemes.Cookie)
            .AddCookie(AuthSchemes.Cookie, o =>
            {
                o.Cookie.Name = "pinmeld.session";
                o.Cookie.Path = "/";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                o.ExpireTimeSpan = TimeSpan.FromDays(14);
                o.SlidingExpiration = true;
                o.LoginPath = "/auth/login";
                o.ReturnUrlParameter = "returnUrl";
                o.AccessDeniedPath = "/auth/denied";
                o.Events = new CookieAuthenticationEvents
                {
                    OnValidatePrincipal = SessionGuard.ValidatePrincipalAsync,
                    // APIs answer with status codes; only browser navigation is redirected to sign-in.
                    OnRedirectToLogin = ctx => RedirectOrStatus(ctx, StatusCodes.Status401Unauthorized),
                    OnRedirectToAccessDenied = ctx => RedirectOrStatus(ctx, StatusCodes.Status403Forbidden),
                };
            });

        if (authOptions.Google.IsConfigured)
        {
            authentication.AddOpenIdConnect(AuthSchemes.Google, "Google", o =>
            {
                o.Authority = "https://accounts.google.com";
                o.ClientId = authOptions.Google.ClientId;
                o.ClientSecret = authOptions.Google.ClientSecret;
                o.ResponseType = "code";
                o.UsePkce = true;
                o.CallbackPath = "/auth/callback/google";
                o.SignInScheme = AuthSchemes.Cookie;
                o.Scope.Clear();
                o.Scope.Add("openid");
                o.Scope.Add("email");
                o.Scope.Add("profile");
                o.MapInboundClaims = false;
                o.SaveTokens = false;
                o.GetClaimsFromUserInfoEndpoint = true;
                o.Events = new OpenIdConnectEvents
                {
                    OnRedirectToIdentityProvider = ctx =>
                    {
                        ctx.ProtocolMessage.Prompt = "select_account";
                        return Task.CompletedTask;
                    },
                    OnTicketReceived = ctx => CompleteSignInAsync(ctx, ExternalIdentity.FromGoogle(ctx.Principal!)),
                    OnRemoteFailure = OnRemoteFailureAsync,
                };
            });
        }

        foreach (var provider in authOptions.Oidc.Where(o => o.IsConfigured))
        {
            authentication.AddOpenIdConnect(AuthSchemes.ForProvider(provider.Id), provider.DisplayNameOrId, o => ConfigureOidc(o, provider, allowInsecureHttp));
        }

        // Providers that administrators add on the Admin page: their schemes are added while the server runs (SignInProviders).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<OpenIdConnectOptions>, OpenIdConnectPostConfigureOptions>());
        services.AddSingleton(new SignInProviderSettings(allowInsecureHttp));
        services.AddSingleton<SignInProviders>();
        services.AddSingleton<IConfigureOptions<OpenIdConnectOptions>, StoredOidcConfigurator>();
        services.AddHostedService(sp => sp.GetRequiredService<SignInProviders>());

        // MCP: bearer tokens like the extension's, but challenges point clients at the protected-resource metadata
        // (/.well-known/oauth-protected-resource/api/mcp), which says where to sign in. Tokens must be issued for the MCP endpoint.
        authentication
            .AddPolicyScheme(AuthSchemes.Mcp, displayName: null, o =>
            {
                o.ForwardAuthenticate = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
                o.ForwardChallenge = McpAuthenticationDefaults.AuthenticationScheme;
                o.ForwardForbid = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme;
            })
            .AddMcp(o =>
            {
                o.ResourceMetadata = new ProtectedResourceMetadata { ResourceName = "Pinmeld" };
                o.Events.OnResourceMetadataRequest = context =>
                {
                    var origin = McpResource.Origin(context.HttpContext.Request);
                    context.ResourceMetadata = new ProtectedResourceMetadata
                    {
                        Resource = McpResource.Uri(context.HttpContext.Request),
                        AuthorizationServers = [origin + "/"],
                        ScopesSupported = [McpResource.Scope, Scopes.OfflineAccess],
                        BearerMethodsSupported = ["header"],
                        ResourceName = "Pinmeld",
                    };
                    return Task.CompletedTask;
                };
            });

        services.AddAuthorization(o =>
        {
            o.AddPolicy(McpResource.Policy, policy => policy
                .AddAuthenticationSchemes(AuthSchemes.Mcp)
                .RequireAuthenticatedUser()
                .RequireAssertion(context => context.Resource is HttpContext http
                    && context.User.GetAudiences().Contains(McpResource.Uri(http.Request), StringComparer.Ordinal)));

            // An endpoint that doesn't say who can call it needs sign-in, so forgetting to say can't open it to everyone.
            // Addresses that aren't an endpoint at all (a missing file) stay a plain 404. EndpointAuthorizationTests checks
            // that each endpoint does say, and lists the ones that are open.
            o.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAssertion(context => context.User.Identity?.IsAuthenticated == true
                    || (context.Resource is HttpContext http && http.GetEndpoint() is null))
                .Build();
        });
        services.AddAntiforgery(o => o.Cookie.Name = "pinmeld.consent");

        services.AddOpenIddict()
            .AddCore(o => o.UseEntityFrameworkCore().UseDbContext<PinmeldDbContext>())
            .AddServer(o =>
            {
                o.SetAuthorizationEndpointUris("connect/authorize")
                    .SetTokenEndpointUris("connect/token")
                    // MCP clients look for RFC 8414 metadata; OpenID Connect clients for the usual document. Same content.
                    .SetConfigurationEndpointUris(".well-known/openid-configuration", ".well-known/oauth-authorization-server");
                o.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow();
                o.RequireProofKeyForCodeExchange();
                // S256 only: "plain" PKCE protects nothing if the request is seen (OAuth 2.1, MCP authorization spec).
                o.Configure(options => options.CodeChallengeMethods.Remove(CodeChallengeMethods.Plain));
                o.RegisterScopes(Scopes.OpenId, Scopes.Email, Scopes.Profile, Scopes.OfflineAccess, McpResource.Scope);

                // The one resource (RFC 8707) is the MCP endpoint, whose address depends on how the server is reached, so the
                // authorization endpoint checks it rather than a fixed list (see AuthEndpoints.AuthorizeAsync).
                o.DisableResourceValidation();

                // Apps such as Claude register themselves (RFC 7591) at /connect/register.
                o.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(builder => builder.UseInlineHandler(context =>
                {
                    context.Metadata["registration_endpoint"] = new Uri(context.BaseUri!, "connect/register").AbsoluteUri;
                    return default;
                }));
                o.SetAccessTokenLifetime(TimeSpan.FromMinutes(15));
                o.SetRefreshTokenLifetime(TimeSpan.FromDays(30));

                var aspNetCore = o.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough();
                if (allowInsecureHttp)
                {
                    aspNetCore.DisableTransportSecurityRequirement();
                }
            })
            .AddValidation(o =>
            {
                o.UseLocalServer();
                o.UseAspNetCore();
                // Look up each token in the database, so revoking it (disable user, "sign out everywhere") takes effect immediately.
                o.EnableTokenEntryValidation();
                o.EnableAuthorizationEntryValidation();
            });

        // Signing and encryption keys are persisted on the data volume (see ServerKeys).
        services.AddOptions<OpenIddictServerOptions>().Configure<DataPaths>((o, paths) =>
        {
            o.SigningCredentials.Add(new SigningCredentials(ServerKeys.LoadOrCreate(paths, "token-signing"), SecurityAlgorithms.RsaSha256));
            o.EncryptionCredentials.Add(new EncryptingCredentials(
                ServerKeys.LoadOrCreate(paths, "token-encryption"), SecurityAlgorithms.RsaOAEP, SecurityAlgorithms.Aes256CbcHmacSha512));
        });

        services.AddHostedService<FirstPartyClientSeeder>();
        services.AddHostedService<TokenPruningService>();

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(AuthRateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = authOptions.AuthRequestsPerMinute, Window = TimeSpan.FromMinutes(1) }));
        });

        return services;
    }

    public static WebApplication UsePinmeldAuth(this WebApplication app)
    {
        app.UseRateLimiter();
        app.UseAuthentication();

        // A token issued for the MCP endpoint is only good there: it can't be passed along to the rest of the API.
        app.Use((context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
                && !context.Request.Path.StartsWithSegments(McpResource.Path, StringComparison.OrdinalIgnoreCase)
                && context.User.GetAudiences().Any(a => a.EndsWith(McpResource.Path, StringComparison.Ordinal)))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }

            return next(context);
        });
        app.UseAuthorization();
        app.UseMiddleware<CsrfMiddleware>();
        return app;
    }

    /// <summary>The OpenID Connect handler's settings for a provider, from the server's configuration or added by an administrator.</summary>
    internal static void ConfigureOidc(OpenIdConnectOptions o, PinmeldAuthOptions.OidcProviderOptions provider, bool allowInsecureHttp)
    {
        o.Authority = provider.Authority;
        o.ClientId = provider.ClientId;
        o.ClientSecret = provider.ClientSecret.Length > 0 ? provider.ClientSecret : null;
        o.ResponseType = "code";
        o.UsePkce = true;
        o.CallbackPath = $"/auth/callback/{provider.Id}";
        o.SignInScheme = AuthSchemes.Cookie;
        o.RequireHttpsMetadata = !allowInsecureHttp;
        o.Scope.Clear();
        o.Scope.Add("openid");
        foreach (var scope in provider.Scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(s => s != "openid"))
        {
            o.Scope.Add(scope);
        }

        o.MapInboundClaims = false;
        o.SaveTokens = false;

        // Some providers put email and name only in the userinfo response, not in the ID token.
        o.GetClaimsFromUserInfoEndpoint = true;
        o.ClaimActions.MapUniqueJsonKey("email_verified", "email_verified");
        o.ClaimActions.MapUniqueJsonKey("picture", "picture");
        o.Events = new OpenIdConnectEvents
        {
            // Runs after the ID token and the userinfo response are both in.
            OnTicketReceived = ctx => CompleteSignInAsync(ctx, ExternalIdentity.FromOidc(ctx.Principal!, provider)),
            OnRemoteFailure = OnRemoteFailureAsync,
        };
    }

    /// <summary>Runs the sign-in rules and replaces the provider's claims with Pinmeld's own. Only Pinmeld's user id, email, name and security stamp go into the cookie.</summary>
    private static async Task CompleteSignInAsync(TicketReceivedContext context, ExternalIdentity identity)
    {
        var signIn = context.HttpContext.RequestServices.GetRequiredService<SignInService>();
        var decision = await signIn.SignInAsync(identity, context.HttpContext.RequestAborted);

        if (!decision.IsAllowed)
        {
            context.HandleResponse();
            context.Response.Redirect($"/auth/denied?reason={decision.DenialReason}");
            return;
        }

        context.Principal = PrincipalFactory.CreateCookiePrincipal(decision.User!);
    }

    private static Task OnRemoteFailureAsync(RemoteFailureContext context)
    {
        LogRemoteFailure(context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthenticationSetup)), context.Scheme.Name, context.Failure);
        context.HandleResponse();
        context.Response.Redirect("/auth/denied?reason=ProviderError");
        return Task.CompletedTask;
    }

    private static Task RedirectOrStatus(Microsoft.AspNetCore.Authentication.RedirectContext<CookieAuthenticationOptions> context, int statusCode)
    {
        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = statusCode;
        }
        else
        {
            context.Response.Redirect(context.RedirectUri);
        }

        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message =
        "No sign-in provider is configured, so nobody can sign in. Pinmeld stores no passwords: it signs people in through " +
        "Google or an OpenID Connect identity server. The quickest options: (1) a Google OAuth client, set GOOGLE_CLIENT_ID and " +
        "GOOGLE_CLIENT_SECRET; (2) running it by yourself, start the bundled Dex identity server with " +
        "'docker compose -f docker-compose.yml -f docker-compose.dex.yml up -d' (docs/sso-oidc.md, 'Running Pinmeld by yourself'); (3) your company's " +
        "provider (Okta, Entra ID, JumpCloud, Keycloak, ...), set the OIDC_* settings. Also set PINMELD_BOOTSTRAP_ADMINS to your " +
        "email. Steps for each: docs/sso-oidc.md")]
    internal static partial void LogNoProviders(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in with {Scheme} failed")]
    private static partial void LogRemoteFailure(ILogger logger, string scheme, Exception? exception);
}

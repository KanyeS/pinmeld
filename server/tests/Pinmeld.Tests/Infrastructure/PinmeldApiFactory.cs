using System.Net.Http.Json;
using Pinmeld.Api.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Tests.Infrastructure;

/// <summary>
/// Boots the real API against a throwaway SQLite file in a temp directory. One instance is shared per test group,
/// so tests use unique emails and names and never assume the database is empty.
/// </summary>
public class PinmeldApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string BootstrapAdminEmail = "admin@pinmeld.test";
    public const string ExtensionRedirectUri = "https://extension-id.chromiumapp.org/";
    public const string TestLoginPath = "/test/login";
    public const string OidcProviderId = "jumpcloud";
    public const string OidcVerifiedDomain = "sso.test";

    /// <summary>The test server has no client address; a request with this header comes from the address it names.</summary>
    public const string ClientIpHeader = "X-Test-Client-Ip";

    /// <summary>The site map crawler's key, as the crawler service would send it.</summary>
    public const string CrawlerKey = "test-crawler-key-0123456789abcdef0123456789";

    /// <summary>The updater's key, as the updater service would send it.</summary>
    public const string UpdaterKey = "test-updater-key-0123456789abcdef0123456789";

    /// <summary>Where the server asks for Pinmeld's newest release (answered by <see cref="Outbound"/>).</summary>
    public const string ReleasesApi = "https://api.github-releases.test";

    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "pinmeld-tests", Guid.NewGuid().ToString("N"));

    public string DatabasePath => Path.Combine(_dataDirectory, "pinmeld.db");

    /// <summary>The identity provider behind <see cref="OidcProviderId"/>.</summary>
    public FakeOidcProvider Oidc { get; } = new();

    /// <summary>Emails the server sent.</summary>
    public RecordingEmailSender Emails { get; } = new();

    /// <summary>The fake GitHub people connect their own accounts to.</summary>
    public const string GitHubWeb = "https://github-oauth.test";

    public const string GitHubApi = "https://api.github-oauth.test";

    /// <summary>The GitLab and Forgejo instances people connect their own accounts on.</summary>
    public const string GitLabUrl = "https://gitlab-oauth.test";

    public const string ForgejoUrl = "https://forgejo-oauth.test";

    /// <summary>Calls the server made to Slack, webhooks and issue trackers.</summary>
    public FakeOutboundHandler Outbound { get; } = new();

    /// <summary>The Prometheus watching the server under test, which only instance administrators can connect.</summary>
    public const string SelfPrometheusUrl = "http://prometheus.internal:9090";

    public FakeDiagramService Diagrams { get; } = new();

    /// <summary>What the stand-in for Google Web Risk says is dangerous, by host.</summary>
    public FakeSiteThreatLookup SiteThreats { get; } = new();
    public FakePageSpeedClient PageSpeed { get; } = new();

    /// <summary>The queries the server under test runs.</summary>
    public QueryRecorder Queries { get; } = new();

    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>More settings, for a factory that runs the server differently (such as a demo server).</summary>
    protected virtual IReadOnlyDictionary<string, string> ExtraSettings => new Dictionary<string, string>();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Database", $"Data Source={DatabasePath}");
        builder.UseSetting("Pinmeld:Auth:BootstrapAdmins", BootstrapAdminEmail);
        builder.UseSetting("Pinmeld:Auth:ExtensionRedirectUris", ExtensionRedirectUri);
        builder.UseSetting("Pinmeld:Auth:AllowInsecureHttp", "true");
        builder.UseSetting("Pinmeld:Auth:AuthRequestsPerMinute", "100000");
        builder.UseSetting("Pinmeld:Sharing:PublicRequestsPerMinute", "100000");
        builder.UseSetting("Pinmeld:IpData:Enabled", "false");
        builder.UseSetting("Pinmeld:Sites:RetireRepositoryUrl", ""); // tests give the scanner a database of their own
        builder.UseSetting("Pinmeld:SiteMaps:CrawlerKey", CrawlerKey);
        builder.UseSetting("Pinmeld:Updates:UpdaterKey", UpdaterKey);
        builder.UseSetting("Pinmeld:Updates:ApiUrl", ReleasesApi);
        // Far from now, or a test that turns automatic updates on would see one start by itself.
        builder.UseSetting("Pinmeld:Updates:InstallHour", $"{(DateTime.Now.Hour + 12) % 24}");
        builder.UseSetting("Pinmeld:DataSources:SelfPrometheusUrl", SelfPrometheusUrl);
        foreach (var (key, value) in ExtraSettings)
        {
            builder.UseSetting(key, value);
        }

        // Two providers, so sign-in shows a chooser. Google's metadata is only fetched on a challenge, which tests don't follow.
        builder.UseSetting("Pinmeld:Auth:Google:ClientId", "google-client");
        builder.UseSetting("Pinmeld:Auth:Google:ClientSecret", "google-secret");
        builder.UseSetting("Pinmeld:Auth:Oidc:0:Id", OidcProviderId);
        builder.UseSetting("Pinmeld:Auth:Oidc:0:DisplayName", "JumpCloud");
        builder.UseSetting("Pinmeld:Auth:Oidc:0:Authority", FakeOidcProvider.Issuer);
        builder.UseSetting("Pinmeld:Auth:Oidc:0:ClientId", FakeOidcProvider.ClientId);
        builder.UseSetting("Pinmeld:Auth:Oidc:0:ClientSecret", "oidc-secret");
        builder.UseSetting("Pinmeld:Auth:Oidc:0:VerifiedDomains", OidcVerifiedDomain);

        // A GitHub OAuth app, so people can connect their own accounts; repositories on GitHubApi use them.
        builder.UseSetting("Pinmeld:Trackers:GitHub:ClientId", "gh-client");
        builder.UseSetting("Pinmeld:Trackers:GitHub:ClientSecret", "gh-secret");
        builder.UseSetting("Pinmeld:Trackers:GitHub:WebUrl", GitHubWeb);
        builder.UseSetting("Pinmeld:Trackers:GitHub:ApiUrl", GitHubApi);
        builder.UseSetting("Pinmeld:Trackers:GitLab:ClientId", "gl-client");
        builder.UseSetting("Pinmeld:Trackers:GitLab:ClientSecret", "gl-secret");
        builder.UseSetting("Pinmeld:Trackers:GitLab:Url", GitLabUrl);
        builder.UseSetting("Pinmeld:Trackers:Forgejo:ClientId", "fj-client");
        builder.UseSetting("Pinmeld:Trackers:Forgejo:ClientSecret", "fj-secret");
        builder.UseSetting("Pinmeld:Trackers:Forgejo:Url", ForgejoUrl);
        builder.UseSetting("Pinmeld:Trackers:Linear:ClientId", "ln-client");
        builder.UseSetting("Pinmeld:Trackers:Linear:ClientSecret", "ln-secret");
        builder.UseSetting("Pinmeld:Trackers:Jira:ClientId", "at-client");
        builder.UseSetting("Pinmeld:Trackers:Jira:ClientSecret", "at-secret");
        builder.UseSetting("Pinmeld:Trackers:AzureDevOps:ClientId", "az-client");
        builder.UseSetting("Pinmeld:Trackers:AzureDevOps:ClientSecret", "az-secret");
        builder.UseSetting("Pinmeld:Trackers:Figma:ClientId", "fg-client");
        builder.UseSetting("Pinmeld:Trackers:Figma:ClientSecret", "fg-secret");
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<IStartupFilter, TestClientIpStartupFilter>();
            services.AddSingleton<IStartupFilter, TestLoginStartupFilter>();
            services.AddSingleton<IStartupFilter>(Queries);
            services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>(Queries);
        });

        // Configure runs before the handler's post-configuration, which builds the backchannel client from this handler.
        builder.ConfigureTestServices(services =>
        {
            // Every OpenID Connect provider but Google talks to the fake one: the configured one, and any an admin adds in a test.
            services.AddSingleton<Microsoft.Extensions.Options.IConfigureOptions<OpenIdConnectOptions>>(new FakeOidcBackchannel(Oidc));
            services.AddSingleton<Pinmeld.Api.Features.Notifications.IEmailSender>(Emails);
            services.AddSingleton<Pinmeld.Api.Features.Diagrams.IDiagramService>(Diagrams);
            services.AddSingleton<Pinmeld.Api.Features.Sites.ISiteThreatLookup>(SiteThreats);
            services.AddSingleton<Pinmeld.Api.Features.SiteMaps.IPageSpeedClient>(PageSpeed);
            services.AddSingleton<Pinmeld.Api.Features.Annotations.INetworkLookup, FakeNetworkLookup>();
            services.AddHttpClient(Pinmeld.Api.Features.Notifications.NotificationDispatcher.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Outbound).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            services.AddHttpClient(Pinmeld.Api.Features.Updates.UpdateService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Outbound).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            services.AddHttpClient(Pinmeld.Api.Features.DataSources.MetricQueryService.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Outbound).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            services.AddHttpClient(Pinmeld.Api.Features.DataSources.MetricQueryService.SelfClientName).ConfigurePrimaryHttpMessageHandler(() => Outbound).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            services.AddHttpClient(Pinmeld.Api.Features.Figma.FigmaClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Outbound).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            services.AddHttpClient(Pinmeld.Api.Features.Assistant.AssistantClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Outbound).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
        });
    }

    /// <summary>A client with its own cookie jar, signed in as <paramref name="identity"/> through the real sign-in rules.</summary>
    public async Task<HttpClient> SignInAsync(ExternalIdentity identity)
    {
        var client = CreateBrowserClient();
        var response = await client.PostAsJsonAsync(TestLoginPath, identity);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Test sign-in for {identity.Email} was refused: {await response.Content.ReadAsStringAsync()}");
        }

        return client;
    }

    /// <summary>Runs the sign-in rules without throwing. Returns the denial reason, or null if allowed.</summary>
    public async Task<string?> TrySignInAsync(ExternalIdentity identity)
    {
        using var client = CreateBrowserClient();
        var response = await client.PostAsJsonAsync(TestLoginPath, identity);
        return response.IsSuccessStatusCode ? null : await response.Content.ReadAsStringAsync();
    }

    /// <param name="https">Use https, so Secure cookies (such as the OIDC correlation cookie) are sent back.</param>
    public HttpClient CreateBrowserClient(bool https = false)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
            BaseAddress = new Uri(https ? "https://localhost" : "http://localhost"),
        });
        client.DefaultRequestHeaders.Add(CsrfHeader.Name, "1");
        return client;
    }

    public Task<HttpClient> SignInAsAdminAsync() =>
        SignInAsync(Identities.Consumer(BootstrapAdminEmail, subject: "bootstrap-admin-subject"));

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        Oidc.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }

    /// <summary>Sets the connection's remote address from <see cref="ClientIpHeader"/>, as Kestrel would from the socket.</summary>
    private sealed class TestClientIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (System.Net.IPAddress.TryParse(context.Request.Headers[ClientIpHeader].ToString(), out var address))
                {
                    context.Connection.RemoteIpAddress = address;
                }

                return nextMiddleware(context);
            });
            next(app);
        };
    }

    /// <summary>Test-only replacement for the providers' callbacks: runs <see cref="SignInService"/> and issues the real session cookie.</summary>
    private sealed class TestLoginStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Map(TestLoginPath, login => login.Run(async context =>
            {
                var identity = await context.Request.ReadFromJsonAsync<ExternalIdentity>();
                var decision = await context.RequestServices.GetRequiredService<SignInService>().SignInAsync(identity!, context.RequestAborted);
                if (!decision.IsAllowed)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsync(decision.DenialReason.ToString()!);
                    return;
                }

                await context.SignInAsync(AuthSchemes.Cookie, PrincipalFactory.CreateCookiePrincipal(decision.User!));
                context.Response.StatusCode = StatusCodes.Status204NoContent;
            }));
            next(app);
        };
    }
}

[CollectionDefinition(Name)]
public sealed class ApiTestGroup : ICollectionFixture<PinmeldApiFactory>
{
    public const string Name = "api";
}

/// <summary>Points every OpenID Connect scheme except Google at <see cref="FakeOidcProvider"/>.</summary>
internal sealed class FakeOidcBackchannel(FakeOidcProvider provider) : Microsoft.Extensions.Options.IConfigureNamedOptions<OpenIdConnectOptions>
{
    public void Configure(string? name, OpenIdConnectOptions options)
    {
        if (name != AuthSchemes.Google)
        {
            options.BackchannelHttpHandler = provider;
        }
    }

    public void Configure(OpenIdConnectOptions options) => Configure(Microsoft.Extensions.Options.Options.DefaultName, options);
}

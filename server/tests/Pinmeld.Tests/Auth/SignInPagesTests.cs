using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Auth;

/// <summary>The pages the server draws itself, before anyone is signed in.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class SignInPagesTests(PinmeldApiFactory factory)
{
    private static async Task<string> PageAsync(HttpClient client, string path, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        var html = await response.Content.ReadAsStringAsync();
        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        return html;
    }

    [Theory]
    [InlineData("NotInvited", "hasn't been invited")]
    [InlineData("EmailNotVerified", "didn't confirm that your email address is verified")]
    [InlineData("Disabled", "has been disabled by an administrator")]
    [InlineData("AccountConflict", "signs in a different way")]
    [InlineData("ProviderError", "Please try again.")]
    [InlineData("<script>alert(1)</script>", "You don't have access to this page.")]
    public async Task A_refused_sign_in_says_why(string reason, string expected)
    {
        using var client = factory.CreateBrowserClient();

        var html = await PageAsync(client, $"/auth/denied?reason={Uri.EscapeDataString(reason)}");

        Assert.Contains(expected, WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Without_a_provider_the_page_says_how_to_set_one_up()
    {
        await using var fresh = new PinmeldApiFactory();
        await using var none = fresh.WithWebHostBuilder(b =>
        {
            foreach (var key in new[] { "Google:ClientId", "Google:ClientSecret", "Oidc:0:Id", "Oidc:0:Authority", "Oidc:0:ClientId", "Oidc:0:ClientSecret" })
            {
                b.UseSetting($"Pinmeld:Auth:{key}", "");
            }
        });
        using var client = none.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var html = await PageAsync(client, "/auth/login", HttpStatusCode.ServiceUnavailable);

        Assert.Contains("GOOGLE_CLIENT_ID", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_provider_name_is_shown_as_text()
    {
        await using var fresh = new PinmeldApiFactory();
        await using var odd = fresh.WithWebHostBuilder(b => b.UseSetting("Pinmeld:Auth:Oidc:0:DisplayName", "<img src=x> & \"Co\""));
        using var client = odd.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var html = await PageAsync(client, "/auth/login?returnUrl=/a%3Fb=1%26c=%22%3E");

        Assert.DoesNotContain("<img", html, StringComparison.Ordinal);
        Assert.Contains("Sign in with <img src=x> & \"Co\"", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
        Assert.Contains("returnUrl=%2Fa%3Fb%3D1%26c%3D%22%3E\"", html, StringComparison.Ordinal);
    }
}

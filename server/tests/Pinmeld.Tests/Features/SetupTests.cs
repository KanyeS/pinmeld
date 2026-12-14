using System.Net;
using System.Net.Http.Json;
using Pinmeld.Tests.Infrastructure;
using Pinmeld.Tests.Network;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Pinmeld.Tests.Features;

/// <summary>
/// The first-run setup guide: open for a new server's first administrator, then remembered once closed or finished.
/// Some tests start a server of their own, so these run on their own, one at a time.
/// </summary>
[Collection(NetworkTestGroup.Name)]
public sealed class SetupTests(PinmeldApiFactory factory)
{
    private sealed record SetupDto(string State, string? Step);

    [Fact]
    public async Task A_new_server_asks_for_setup_until_it_is_closed_or_finished()
    {
        await using var fresh = new PinmeldApiFactory();
        using var admin = await SignInAsAdminAsync(fresh);

        Assert.Equal(new SetupDto("new", null), await GetAsync(admin));

        using (var dismissed = await admin.PutJsonAsync("/api/admin/setup", new { state = "dismissed", step = "email" }))
        {
            Assert.Equal(new SetupDto("dismissed", "email"), await dismissed.ReadAsync<SetupDto>());
        }

        Assert.Equal(new SetupDto("dismissed", "email"), await GetAsync(admin));

        await admin.PutJsonAsync("/api/admin/setup", new { state = "finished" }).ExpectAsync(HttpStatusCode.OK);
        Assert.Equal(new SetupDto("finished", null), await GetAsync(admin));

        await admin.PutJsonAsync("/api/admin/setup", new { state = "new" }).ExpectAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_server_already_in_use_does_not_open_it_and_only_administrators_see_it()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (owner, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Owner");

        Assert.Equal("dismissed", (await GetAsync(admin)).State);
        await owner.GetAsync(new Uri("/api/admin/setup", UriKind.Relative)).ExpectAsync(HttpStatusCode.Forbidden);
        await owner.PutJsonAsync("/api/admin/setup", new { state = "finished" }).ExpectAsync(HttpStatusCode.Forbidden);
        owner.Dispose();
    }

    private static async Task<SetupDto> GetAsync(HttpClient client)
    {
        using var response = await client.GetAsync(new Uri("/api/admin/setup", UriKind.Relative));
        return await response.ReadAsync<SetupDto>();
    }

    private static async Task<HttpClient> SignInAsAdminAsync(WebApplicationFactory<Program> server)
    {
        var client = server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        client.DefaultRequestHeaders.Add(Pinmeld.Api.Auth.CsrfHeader.Name, "1");
        using var response = await client.PostAsJsonAsync(PinmeldApiFactory.TestLoginPath,
            Identities.Consumer(PinmeldApiFactory.BootstrapAdminEmail, subject: "bootstrap-admin-subject"));
        response.EnsureSuccessStatusCode();
        return client;
    }
}

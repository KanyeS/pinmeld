using System.Net;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record VaultDto(Guid Id, string Name, string Role, bool IsVault);

public sealed record MeWithVaultDto(Guid Id, List<VaultDto> Organizations);

[Collection(ApiTestGroup.Name)]
public sealed partial class VaultTests(PinmeldApiFactory factory)
{
    private static async Task<VaultDto> OpenVaultAsync(HttpClient client, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.PostJsonAsync("/api/me/vault", new { });
        return await response.ReadAsync<VaultDto>(expected);
    }

    /// <summary>A person in a fresh organisation, as a Commenter, with their vault open.</summary>
    private async Task<(HttpClient Admin, Guid OrgId, HttpClient Client, MeDto Me, VaultDto Vault)> SetUpAsync(string role = "Commenter")
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (client, me) = await Scenario.AddMemberAsync(factory, admin, org.Id, role);
        var vault = await OpenVaultAsync(client, HttpStatusCode.Created);
        return (admin, org.Id, client, me, vault);
    }

    [Fact]
    public async Task Opening_the_vault_makes_it_once_and_lists_it_as_yours()
    {
        var (admin, _, client, _, vault) = await SetUpAsync();
        using var _a = admin;
        using var _c = client;

        Assert.True(vault.IsVault);
        Assert.Equal("Owner", vault.Role);
        Assert.Equal(vault.Id, (await OpenVaultAsync(client)).Id);

        using var me = await client.GetAsync(new Uri("/api/me", UriKind.Relative));
        var listed = Assert.Single((await me.ReadAsync<MeWithVaultDto>()).Organizations, o => o.IsVault);
        Assert.Equal(vault.Id, listed.Id);
    }

    [Fact]
    public async Task Administrators_never_see_or_open_someone_elses_vault()
    {
        var (admin, _, client, _, vault) = await SetUpAsync();
        using var _a = admin;
        using var _c = client;
        using var created = await client.PostJsonAsync($"/api/orgs/{vault.Id}/docs", new { title = "Diary" });
        var doc = await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);

        using var me = await admin.GetAsync(new Uri("/api/me", UriKind.Relative));
        Assert.DoesNotContain((await me.ReadAsync<MeWithVaultDto>()).Organizations, o => o.Id == vault.Id);
        await admin.GetAsync(new Uri($"/api/orgs/{vault.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await admin.GetAsync(new Uri($"/api/orgs/{vault.Id}/docs", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await admin.GetAsync(new Uri($"/api/docs/{doc.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        // Their own vault is theirs, though.
        var own = await OpenVaultAsync(admin, HttpStatusCode.Created);
        await admin.GetAsync(new Uri($"/api/orgs/{own.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Nobody_else_can_be_brought_into_a_vault()
    {
        var (admin, orgId, client, me, vault) = await SetUpAsync();
        using var _a = admin;
        using var _c = client;

        await client.PostJsonAsync($"/api/orgs/{vault.Id}/invitations", new { email = "someone@example.com", role = "Viewer" }).ExpectAsync(HttpStatusCode.Conflict);
        await client.PatchJsonAsync($"/api/orgs/{vault.Id}", new { allowedDomains = new[] { "example.com" } }).ExpectAsync(HttpStatusCode.Conflict);
        await client.PostJsonAsync($"/api/orgs/{vault.Id}/teams", new { name = "Friends" }).ExpectAsync(HttpStatusCode.Conflict);
        await client.DeleteAsync(new Uri($"/api/orgs/{vault.Id}/members/{me.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.Conflict);

        // Renaming is fine.
        await client.PatchJsonAsync($"/api/orgs/{vault.Id}", new { name = "Notes" }).ExpectAsync(HttpStatusCode.OK);

        // Its docs aren't shared with organisations.
        using var created = await client.PostJsonAsync($"/api/orgs/{vault.Id}/docs", new { title = "Private" });
        var doc = await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);
        await client.PutJsonAsync($"/api/docs/{doc.Id}/organizations/{orgId}", new { canEdit = false }).ExpectAsync(HttpStatusCode.Conflict);
        await client.PostJsonAsync("/api/shares", new { kind = "doc", docId = doc.Id }).ExpectAsync(HttpStatusCode.Conflict);
    }
}

using System.Net;
using Microsoft.AspNetCore.SignalR;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record LockedDocDto(Guid Id, int Version, bool CanEdit, bool CanManage, bool IsLocked, bool CanLock);

public sealed record LockedTreeDocDto(Guid Id, string Title, bool IsLocked);

public sealed record LockedTreeDto(List<LockedTreeDocDto> Docs);

/// <summary>
/// Locked docs: only Managers and above in the doc's own space lock, unlock and change them; everyone else only reads them,
/// live sessions included.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class DocLockTests(PinmeldApiFactory factory)
{
    private static async Task<LockedDocDto> GetAsync(HttpClient client, Guid docId)
    {
        using var response = await client.GetAsync(new Uri($"/api/docs/{docId}", UriKind.Relative));
        return await response.ReadAsync<LockedDocDto>();
    }

    private static async Task<HttpResponseMessage> LockAsync(HttpClient client, Guid docId, bool locked) =>
        await client.PutJsonAsync($"/api/docs/{docId}/lock", new { locked });

    [Fact]
    public async Task Only_admins_lock_and_everyone_else_then_only_reads()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (cy, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Editor");
        var (ada, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Admin");
        using var _cy = cy;
        using var _ada = ada;
        using var created = await cy.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"Handbook {Guid.NewGuid():N}" });
        var doc = await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);

        Assert.False((await GetAsync(cy, doc.Id)).CanLock);
        using (var refused = await LockAsync(cy, doc.Id, true))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        await using var cyLive = await DocsProbe.ConnectAsync(factory, cy);
        Assert.True((await cyLive.OpenAsync(doc.Id)).CanEdit);

        using (var locked = await LockAsync(ada, doc.Id, true))
        {
            var info = await locked.ReadAsync<LockedDocDto>();
            Assert.True(info.IsLocked);
            Assert.True(info.CanLock);
            Assert.True(info.CanEdit);
        }

        // Cy's open session loses editing at once, and everything else is refused too.
        Assert.Equal(("access", "False"), await cyLive.NextAsync("access"));
        await Assert.ThrowsAsync<HubException>(() => cyLive.UpdateAsync(doc.Id, 1));
        var seen = await GetAsync(cy, doc.Id);
        Assert.True(seen.IsLocked);
        Assert.False(seen.CanEdit);
        Assert.False(seen.CanManage);
        using (var rename = await cy.PatchJsonAsync($"/api/docs/{doc.Id}", new { version = seen.Version, title = "Renamed" }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, rename.StatusCode);
        }

        using (var tree = await cy.GetAsync(new Uri($"/api/orgs/{org.Id}/docs", UriKind.Relative)))
        {
            Assert.True((await tree.ReadAsync<LockedTreeDto>()).Docs.Single(d => d.Id == doc.Id).IsLocked);
        }

        using (var unlocked = await LockAsync(ada, doc.Id, false))
        {
            Assert.False((await unlocked.ReadAsync<LockedDocDto>()).IsLocked);
        }

        Assert.Equal(("access", "True"), await cyLive.NextAsync("access"));
        Assert.True((await GetAsync(cy, doc.Id)).CanEdit);
    }

    [Fact]
    public async Task Product_managers_lock_their_products_docs_and_editors_do_not()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var product = await Scenario.CreateProjectAsync(admin, org.Id, $"Checkout {Guid.NewGuid():N}");
        var (mo, moMe) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        var (ed, edMe) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var _mo = mo;
        using var _ed = ed;
        await Scenario.GrantAsync(admin, product.Id, moMe.Id, "Manager");
        await Scenario.GrantAsync(admin, product.Id, edMe.Id, "Editor");
        using var created = await ed.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = $"Pricing {Guid.NewGuid():N}", projectId = product.Id });
        var doc = await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);

        using (var refused = await LockAsync(ed, doc.Id, true))
        {
            Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        }

        using (var locked = await LockAsync(mo, doc.Id, true))
        {
            Assert.True((await locked.ReadAsync<LockedDocDto>()).CanEdit);
        }

        Assert.False((await GetAsync(ed, doc.Id)).CanEdit);
        using var delete = await ed.DeleteAsync(new Uri($"/api/docs/{doc.Id}?version=1", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
    }
}

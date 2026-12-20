using System.Net;
using Pinmeld.Api.Access;
using Pinmeld.Domain.Authorization;
using Pinmeld.Domain.Organizations;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Tests.Features;

/// <summary>Corners of the access checks that mutation testing showed no other test was watching (see CONTRIBUTING.md, Testing).</summary>
[Collection(ApiTestGroup.Name)]
public sealed class AccessCheckTests(PinmeldApiFactory factory)
{
    [Fact]
    public async Task Someone_who_cant_see_a_feature_isnt_told_it_exists()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var product = await Scenario.CreateProjectAsync(admin, org.Id);
        var (editor, me) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Editor");
        using var _1 = editor;
        var open = await CreateFeatureAsync(admin, product.Id, isRestricted: false);
        var restricted = await CreateFeatureAsync(admin, product.Id, isRestricted: true);

        // Seen, but not theirs to manage: refused. Not seen: the same answers as for a feature that isn't there.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(editor, open));
        await GrantAsync(editor, open, me.Id).ExpectAsync(HttpStatusCode.Forbidden);
        foreach (var unseen in new[] { restricted, Guid.NewGuid() })
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(editor, unseen));
            await GrantAsync(editor, unseen, me.Id).ExpectAsync(HttpStatusCode.NotFound);
        }

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(admin, restricted));
    }

    [Fact]
    public async Task A_products_manager_manages_its_restricted_features()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var product = await Scenario.CreateProjectAsync(admin, org.Id);
        var (manager, me) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var _1 = manager;
        await Scenario.GrantAsync(admin, product.Id, me.Id, "Manager");

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(manager, await CreateFeatureAsync(admin, product.Id, isRestricted: true)));
    }

    [Theory]
    [InlineData(Role.Viewer, true, Role.Commenter)] // the share gives more than they have at home
    [InlineData(Role.Editor, true, Role.Editor)] // home gives more than the share
    [InlineData(Role.Viewer, false, Role.Viewer)]
    public async Task Someone_with_a_doc_at_home_and_through_a_share_has_the_higher_role(Role homeRole, bool canEdit, Role expected)
    {
        using var admin = await factory.SignInAsAdminAsync();
        var (docId, person) = await SharedDocAsync(admin, homeRole, canEdit);

        var access = await WithDbAsync(db => DocAccess.RoleAsync(db, person, docId, includeDeleted: false, CancellationToken.None));

        Assert.Equal(expected, access?.Role);
        Assert.Equal(homeRole, access?.HomeRole);
    }

    [Fact]
    public async Task A_disabled_person_opens_nothing_not_even_through_a_share()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var (docId, person) = await SharedDocAsync(admin, Role.Editor, canEdit: true);
        Task<HashSet<Guid>> VisibleAsync() => WithDbAsync(db => DocAccess.VisibleAsync(db, person, [docId], CancellationToken.None));
        Assert.Equal([docId], await VisibleAsync());

        await WithDbAsync(async db =>
        {
            (await db.Users.FindAsync(person))!.IsDisabled = true;
            return await db.SaveChangesAsync();
        });

        Assert.Empty(await VisibleAsync());
        Assert.Null(await WithDbAsync(db => DocAccess.RoleAsync(db, person, docId, includeDeleted: false, CancellationToken.None)));
    }

    [Fact]
    public void A_locked_doc_is_read_only_for_everyone_who_cant_lock_it()
    {
        Role?[] roles = [null, .. Enum.GetValues<Role>()];
        foreach (var home in roles)
        {
            foreach (var shared in roles)
            {
                var access = DocRole.Of(home, shared, Guid.NewGuid(), isLocked: true);
                var canLock = home >= Role.Manager;
                Assert.True(access.IsLocked);
                Assert.Equal(canLock, access.CanLock);
                // Each way in stays a way in, and only as a Viewer.
                Assert.Equal(canLock ? home : home is null ? null : Role.Viewer, access.HomeRole);
                Assert.Equal(canLock ? shared : shared is null ? null : Role.Viewer, access.SharedRole);
            }
        }
    }

    [Fact]
    public async Task Among_several_docs_a_share_shows_only_its_own_and_only_to_the_members_it_is_for()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var home = await Scenario.CreateOrganizationAsync(admin);
        var other = await Scenario.CreateOrganizationAsync(admin);
        var third = await Scenario.CreateOrganizationAsync(admin);
        var (member, memberMe) = await Scenario.AddMemberAsync(factory, admin, other.Id, "Viewer");
        var (outsider, outsiderMe) = await Scenario.AddMemberAsync(factory, admin, third.Id, "Viewer");
        member.Dispose();
        outsider.Dispose();
        var shared = await CreateDocAsync(admin, home.Id);
        var kept = await CreateDocAsync(admin, home.Id);
        var own = await CreateDocAsync(admin, other.Id);
        await ShareAsync(admin, shared, other.Id, canEdit: false);

        Task<HashSet<Guid>> VisibleAsync(Guid person) => WithDbAsync(db => DocAccess.VisibleAsync(db, person, [shared, kept, own], CancellationToken.None));
        Assert.Equal([shared, own], await VisibleAsync(memberMe.Id));
        Assert.Empty(await VisibleAsync(outsiderMe.Id));
    }

    [Fact]
    public async Task A_doc_shared_with_two_of_someones_organisations_gives_the_higher_role()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var (docId, person) = await SharedDocAsync(admin, Role.Viewer, canEdit: true);
        var readers = await Scenario.CreateOrganizationAsync(admin);
        await JoinAsync(person, readers.Id);
        await ShareAsync(admin, docId, readers.Id, canEdit: false);

        var access = await WithDbAsync(db => DocAccess.RoleAsync(db, person, docId, includeDeleted: false, CancellationToken.None));

        Assert.Equal(Role.Commenter, access?.SharedRole);
    }

    [Fact]
    public async Task The_servers_administrator_opens_docs_in_organisations_they_arent_in()
    {
        using var admin = await factory.SignInAsAdminAsync();
        using var me = await admin.GetAsync(new Uri("/api/me", UriKind.Relative));
        var adminId = (await me.ReadAsync<MeDto>()).Id;
        var org = await Scenario.CreateOrganizationAsync(admin);
        var docId = await CreateDocAsync(admin, org.Id);
        await WithDbAsync(db => db.OrganizationMembers.Where(m => m.OrganizationId == org.Id && m.UserId == adminId).ExecuteDeleteAsync());

        var access = await WithDbAsync(db => DocAccess.RoleAsync(db, adminId, docId, includeDeleted: false, CancellationToken.None));

        Assert.Equal(Role.Owner, access?.HomeRole);
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, Guid featureId)
    {
        using var response = await client.GetAsync(new Uri($"/api/access/feature/{featureId}", UriKind.Relative));
        return response.StatusCode;
    }

    private static Task<HttpResponseMessage> GrantAsync(HttpClient client, Guid featureId, Guid userId) =>
        client.PutJsonAsync($"/api/access/feature/{featureId}/user/{userId}", new { role = "Manager" });

    private static async Task<Guid> CreateFeatureAsync(HttpClient admin, Guid productId, bool isRestricted)
    {
        using var created = await admin.PostJsonAsync($"/api/projects/{productId}/features", new { name = $"Feature {Guid.NewGuid():N}", urlPatterns = Array.Empty<string>(), isRestricted });
        return (await created.ReadAsync<FeatureDto>(HttpStatusCode.Created)).Id;
    }

    /// <summary>A doc in one organisation, shared with another, and someone who is in both (a Commenter in the second).</summary>
    private async Task<(Guid DocId, Guid Person)> SharedDocAsync(HttpClient admin, Role homeRole, bool canEdit)
    {
        var home = await Scenario.CreateOrganizationAsync(admin);
        var other = await Scenario.CreateOrganizationAsync(admin);
        var (client, me) = await Scenario.AddMemberAsync(factory, admin, home.Id, homeRole.ToString());
        client.Dispose();
        var docId = await CreateDocAsync(admin, home.Id);
        await JoinAsync(me.Id, other.Id);
        await ShareAsync(admin, docId, other.Id, canEdit);
        return (docId, me.Id);
    }

    private static async Task<Guid> CreateDocAsync(HttpClient admin, Guid orgId)
    {
        using var created = await admin.PostJsonAsync($"/api/orgs/{orgId}/docs", new { title = $"Plan {Guid.NewGuid():N}" });
        return (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;
    }

    private static Task ShareAsync(HttpClient admin, Guid docId, Guid orgId, bool canEdit) =>
        admin.PutJsonAsync($"/api/docs/{docId}/organizations/{orgId}", new { canEdit }).ExpectAsync(HttpStatusCode.NoContent);

    /// <summary>Makes someone a Commenter in another organisation too.</summary>
    private Task JoinAsync(Guid userId, Guid orgId) => WithDbAsync(db =>
    {
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = orgId, UserId = userId, Role = Role.Commenter, JoinedAt = DateTime.UtcNow });
        return db.SaveChangesAsync();
    });

    private async Task<T> WithDbAsync<T>(Func<PinmeldDbContext, Task<T>> use)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<PinmeldDbContext>());
    }
}

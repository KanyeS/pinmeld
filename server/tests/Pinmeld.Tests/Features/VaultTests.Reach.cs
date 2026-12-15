using System.Net;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Tests.Features;

public sealed record ElsewhereOrgDto(Guid Id, string Name);

public sealed record ElsewhereDocDto(Guid Id, ElsewhereOrgDto Organization, string Folder, string Title);

public sealed record VaultTreeDto(List<DocSummaryDto> Docs, List<ElsewhereDocDto>? Elsewhere);

public sealed record VaultLinkDto(string Text, Guid? DocId, string? Title, ElsewhereOrgDto? Organization);

public sealed record VaultDocDto(Guid Id, Guid OrganizationId, int Version, List<VaultLinkDto> Links);

public sealed record VaultSearchDto(Guid Id, string Title, ElsewhereOrgDto? Organization);

public sealed record DocTextDto(Guid Id, ElsewhereOrgDto Organization, string Title, string Content);

public sealed record MoveWarningDto(string Kind, string Message, List<string>? Items);

public sealed record MovePreviewDto(Guid DocId, string Destination, List<MoveWarningDto> Warnings, List<string> Blockers);

public sealed partial class VaultTests
{
    private static async Task<DocSummaryDto> DocAsync(HttpClient client, Guid orgId, string title, string folder = "", Guid? projectId = null)
    {
        using var response = await client.PostJsonAsync($"/api/orgs/{orgId}/docs", new { title, folder, projectId });
        return await response.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);
    }

    private async Task WriteAsync(Guid docId, string markdown)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var doc = await db.Docs.SingleAsync(d => d.Id == docId);
        doc.Content = markdown;
        await db.SaveChangesAsync();
        await scope.ServiceProvider.GetRequiredService<DocIndexer>().IndexDocAsync(doc, CancellationToken.None);
        await db.SaveChangesAsync();
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(new Uri(url, UriKind.Relative));
        return await response.ReadAsync<T>();
    }

    [Fact]
    public async Task A_vaults_links_and_search_reach_what_its_owner_can_see_in_their_organisations()
    {
        var (admin, orgId, client, _, vault) = await SetUpAsync();
        using var _a = admin;
        using var _c = client;
        var roadmap = await DocAsync(admin, orgId, "Roadmap");
        await WriteAsync(roadmap.Id, "Ship the zebra importer");
        // A product they have no access to: its docs stay out of reach.
        var secret = await Scenario.CreateProjectAsync(admin, orgId);
        var hidden = await DocAsync(admin, orgId, "Hidden plan", projectId: secret.Id);
        await WriteAsync(hidden.Id, "zebra secrets");

        var tree = await GetAsync<VaultTreeDto>(client, $"/api/orgs/{vault.Id}/docs");
        Assert.Contains(tree.Elsewhere!, d => d.Id == roadmap.Id && d.Organization.Id == orgId);
        Assert.DoesNotContain(tree.Elsewhere!, d => d.Id == hidden.Id);

        // [[Roadmap]] isn't in the vault, so it means the organisation's; [[Hidden plan]] means nothing.
        var notes = await DocAsync(client, vault.Id, "Notes");
        await WriteAsync(notes.Id, "See [[Roadmap]] and [[Hidden plan]] and [[Later]]");
        var read = await GetAsync<VaultDocDto>(client, $"/api/docs/{notes.Id}");
        var link = Assert.Single(read.Links, l => l.Text == "Roadmap");
        Assert.Equal(roadmap.Id, link.DocId);
        Assert.Equal(orgId, link.Organization?.Id);
        Assert.Null(Assert.Single(read.Links, l => l.Text == "Hidden plan").DocId);

        // A doc made later in the organisation is linked once it exists.
        var later = await DocAsync(admin, orgId, "Later");
        read = await GetAsync<VaultDocDto>(client, $"/api/docs/{notes.Id}");
        Assert.Equal(later.Id, Assert.Single(read.Links, l => l.Text == "Later").DocId);

        // A doc of the vault's own wins over the organisation's.
        var own = await DocAsync(client, vault.Id, "Roadmap");
        read = await GetAsync<VaultDocDto>(client, $"/api/docs/{notes.Id}");
        Assert.Equal(own.Id, Assert.Single(read.Links, l => l.Text == "Roadmap").DocId);

        var hits = await GetAsync<List<VaultSearchDto>>(client, $"/api/orgs/{vault.Id}/docs/search?q=zebra");
        var hit = Assert.Single(hits);
        Assert.Equal(roadmap.Id, hit.Id);
        Assert.Equal(orgId, hit.Organization?.Id);

        // Embeds read the organisation's doc as its owner, who can open it.
        var text = await GetAsync<DocTextDto>(client, $"/api/docs/{roadmap.Id}/text");
        Assert.Equal("Roadmap", text.Title);
        await client.GetAsync(new Uri($"/api/docs/{hidden.Id}/text", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_organisation_never_sees_into_a_vault()
    {
        var (admin, orgId, client, _, vault) = await SetUpAsync();
        using var _a = admin;
        using var _c = client;
        var (mate, _) = await Scenario.AddMemberAsync(factory, admin, orgId, "Commenter");
        using var _m = mate;
        var diary = await DocAsync(client, vault.Id, "Diary");
        await WriteAsync(diary.Id, "zebra thoughts, and [[Roadmap]]");
        var roadmap = await DocAsync(admin, orgId, "Roadmap");

        await mate.GetAsync(new Uri($"/api/docs/{diary.Id}/text", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        Assert.Empty(await GetAsync<List<VaultSearchDto>>(mate, $"/api/orgs/{orgId}/docs/search?q=zebra"));
        // The organisation's doc doesn't list the vault doc that links to it, except to the vault's owner.
        var asMate = await GetAsync<DocDto>(mate, $"/api/docs/{roadmap.Id}");
        Assert.DoesNotContain(asMate.Backlinks, b => b.Id == diary.Id);
    }

    [Fact]
    public async Task Moving_a_doc_to_an_organisation_warns_first_then_takes_everything_with_it()
    {
        var (admin, orgId, client, _, vault) = await SetUpAsync();
        using var _a = admin;
        using var _c = client;
        var (mate, _) = await Scenario.AddMemberAsync(factory, admin, orgId, "Viewer");
        using var _m = mate;
        var draft = await DocAsync(client, vault.Id, "Proposal");
        var aside = await DocAsync(client, vault.Id, "Private aside");
        await WriteAsync(draft.Id, "zebra plan. See [[Private aside]].");
        await WriteAsync(aside.Id, "Back to [[Proposal]]");

        var preview = await GetAsync<MovePreviewDto>(client, $"/api/docs/{draft.Id}/move-to-organization?organizationId={orgId}");
        Assert.Empty(preview.Blockers);
        Assert.Contains(preview.Warnings, w => w.Kind == "audience");
        Assert.Contains(preview.Warnings, w => w.Kind == "permanent");
        Assert.Equal(["Private aside"], Assert.Single(preview.Warnings, w => w.Kind == "links").Items);
        Assert.Equal(["Private aside"], Assert.Single(preview.Warnings, w => w.Kind == "backlinks").Items);

        var version = (await GetAsync<VaultDocDto>(client, $"/api/docs/{draft.Id}")).Version;
        // Not without reading the warning.
        await client.PostJsonAsync($"/api/docs/{draft.Id}/move-to-organization", new { organizationId = orgId, version, acknowledged = false })
            .ExpectAsync(HttpStatusCode.Conflict);
        await mate.GetAsync(new Uri($"/api/docs/{draft.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        using var moved = await client.PostJsonAsync($"/api/docs/{draft.Id}/move-to-organization", new { organizationId = orgId, version, acknowledged = true });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);

        var asMate = await GetAsync<VaultDocDto>(mate, $"/api/docs/{draft.Id}");
        Assert.Equal(orgId, asMate.OrganizationId);
        Assert.Contains(await GetAsync<List<VaultSearchDto>>(mate, $"/api/orgs/{orgId}/docs/search?q=zebra"), h => h.Id == draft.Id);
        // Its link to the vault leads nowhere for them; the vault's link to it still works for the owner, into the organisation.
        Assert.Null(Assert.Single(asMate.Links).DocId);
        var back = await GetAsync<VaultDocDto>(client, $"/api/docs/{aside.Id}");
        Assert.Equal(draft.Id, Assert.Single(back.Links).DocId);

        // Nothing comes back the other way, and organisation docs don't move this way.
        await client.GetAsync(new Uri($"/api/docs/{draft.Id}/move-to-organization?organizationId={vault.Id}", UriKind.Relative))
            .ExpectAsync(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task A_doc_only_moves_into_a_space_its_owner_can_add_to_and_where_its_name_is_free()
    {
        var (admin, orgId, client, _, vault) = await SetUpAsync("Viewer");
        using var _a = admin;
        using var _c = client;
        var other = await Scenario.CreateOrganizationAsync(admin);
        var draft = await DocAsync(client, vault.Id, "Proposal");

        // A Viewer can't add docs there, and an organisation they aren't in isn't revealed.
        await client.GetAsync(new Uri($"/api/docs/{draft.Id}/move-to-organization?organizationId={orgId}", UriKind.Relative)).ExpectAsync(HttpStatusCode.Forbidden);
        await client.GetAsync(new Uri($"/api/docs/{draft.Id}/move-to-organization?organizationId={other.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        var (writer, writerMe) = await Scenario.AddMemberAsync(factory, admin, other.Id, "Commenter");
        using var _w = writer;
        var writerVault = await OpenVaultAsync(writer, HttpStatusCode.Created);
        var mine = await DocAsync(writer, writerVault.Id, "Proposal");
        await DocAsync(admin, other.Id, "Proposal");
        var preview = await GetAsync<MovePreviewDto>(writer, $"/api/docs/{mine.Id}/move-to-organization?organizationId={other.Id}");
        Assert.Single(preview.Blockers);

        // Someone else's vault doc isn't theirs to move.
        await writer.GetAsync(new Uri($"/api/docs/{draft.Id}/move-to-organization?organizationId={other.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        _ = writerMe;
    }
}

public sealed record LookupDocDto(Guid Id, string Title);

public sealed record VaultLiveProjectDto(Guid Id, Guid OrganizationId, bool InVault);

public sealed partial class VaultTests
{
    [Fact]
    public async Task A_vaults_link_suggestions_and_products_say_what_they_reach()
    {
        var (admin, orgId, client, _, vault) = await SetUpAsync();
        using var _a = admin;
        using var _c = client;
        var roadmap = await DocAsync(admin, orgId, "Roadmap 2027");
        await DocAsync(client, vault.Id, "Roadmap notes");

        var suggested = await GetAsync<List<LookupDocDto>>(client, $"/api/orgs/{vault.Id}/docs/lookup?q=roadmap");
        Assert.Equal(["Roadmap notes", "Roadmap 2027"], suggested.Select(d => d.Title));
        // The organisation's own suggestions stay its own.
        Assert.DoesNotContain(await GetAsync<List<LookupDocDto>>(client, $"/api/orgs/{orgId}/docs/lookup?q=roadmap"), d => d.Title == "Roadmap notes");

        var product = await Scenario.CreateProjectAsync(client, vault.Id, "Private reviews");
        var projects = await GetAsync<List<VaultLiveProjectDto>>(client, "/api/live/projects");
        Assert.True(Assert.Single(projects, p => p.Id == product.Id).InVault);
        Assert.All(projects.Where(p => p.OrganizationId == orgId), p => Assert.False(p.InVault));
        _ = roadmap;
    }
}

public sealed record VaultLiveProductDto(Guid Id, string Name, Guid OrganizationId, bool CanComment, bool InVault);

public sealed partial class VaultTests
{
    [Fact]
    public async Task Live_comments_can_go_to_the_vault_which_is_made_with_a_product_the_first_time()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (client, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Commenter");
        using var _a = admin;
        using var _c = client;

        using var first = await client.PostJsonAsync("/api/live/vault", new { });
        var product = await first.ReadAsync<VaultLiveProductDto>(HttpStatusCode.OK);
        Assert.True(product.InVault);
        Assert.True(product.CanComment);
        Assert.Equal("My comments", product.Name);

        // Asked again: the same product, not another one.
        using var again = await client.PostJsonAsync("/api/live/vault", new { });
        Assert.Equal(product.Id, (await again.ReadAsync<VaultLiveProductDto>(HttpStatusCode.OK)).Id);

        var vault = await OpenVaultAsync(client);
        Assert.Equal(vault.Id, product.OrganizationId);
        var projects = await GetAsync<List<VaultLiveProductDto>>(client, "/api/live/projects");
        Assert.True(Assert.Single(projects, p => p.InVault).Id == product.Id);
    }
}

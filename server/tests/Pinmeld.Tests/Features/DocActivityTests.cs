using System.Net;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Tests.Features;

public sealed record DocActivityDto(int Views, int Edits, int Days);

[Collection(ApiTestGroup.Name)]
public sealed class DocActivityTests(PinmeldApiFactory factory)
{
    [Fact]
    public async Task Opens_and_edits_are_counted_once_a_person_a_day_and_shown_on_the_graph()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (commenter, commenterMe) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Commenter");
        var (viewer, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer");
        using var created = await commenter.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = "Hot doc" });
        var doc = await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);
        using var quiet = await commenter.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = "Quiet doc" });
        var other = await quiet.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);

        // The viewer opening it twice counts once; the commenter adds another.
        Assert.Equal(new DocActivityDto(1, 0, 7), await VisitAsync(viewer, doc.Id));
        Assert.Equal(new DocActivityDto(1, 0, 7), await VisitAsync(viewer, doc.Id));
        Assert.Equal(new DocActivityDto(2, 0, 7), await VisitAsync(commenter, doc.Id));

        // Edits are counted the same way (the docs hub counts each edit it receives).
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
            var activity = scope.ServiceProvider.GetRequiredService<DocActivity>();
            await activity.EditedAsync(db, doc.Id, commenterMe.Id, default);
            await activity.EditedAsync(db, doc.Id, commenterMe.Id, default);
        }

        var graph = await (await viewer.GetAsync(new Uri($"/api/orgs/{org.Id}/docs/graph", UriKind.Relative))).ReadAsync<DocGraphDto>();
        Assert.Equal((2, 1), graph.Nodes.Where(n => n.Id == $"d:{doc.Id}").Select(n => (n.Views, n.Edits)).Single());
        Assert.Equal((0, 0), graph.Nodes.Where(n => n.Id == $"d:{other.Id}").Select(n => (n.Views, n.Edits)).Single());

        // Someone outside the organisation can't count (or see) it.
        var otherOrg = await Scenario.CreateOrganizationAsync(admin);
        var (outsider, _) = await Scenario.AddMemberAsync(factory, admin, otherOrg.Id, "Commenter");
        await outsider.PostJsonAsync($"/api/docs/{doc.Id}/visit", new { }).ExpectAsync(HttpStatusCode.NotFound);
        Assert.Equal(new DocActivityDto(2, 1, 7), await VisitAsync(viewer, doc.Id));

        admin.Dispose();
        commenter.Dispose();
        viewer.Dispose();
        outsider.Dispose();
    }

    private static async Task<DocActivityDto> VisitAsync(HttpClient client, Guid docId)
    {
        using var response = await client.PostJsonAsync($"/api/docs/{docId}/visit", new { });
        return await response.ReadAsync<DocActivityDto>();
    }
}

using System.Net;
using Pinmeld.Api.Features.Kanban;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

/// <summary>An organisation's own task fields: Admins set them, every kanban in it shows them.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class TaskFieldTests(PinmeldApiFactory factory)
{
    [Fact]
    public async Task Admins_set_the_organisations_task_fields_and_its_kanbans_read_them()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (ana, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Commenter");

        using var empty = await ana.GetAsync($"/api/orgs/{org.Id}/task-fields");
        var none = await empty.ReadAsync<TaskFieldsResponse>();
        Assert.Empty(none.Fields);
        Assert.False(none.CanManage);

        // Only Admins change them.
        using var refused = await ana.PutJsonAsync($"/api/orgs/{org.Id}/task-fields", new { fields = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);

        using var bad = await admin.PutJsonAsync($"/api/orgs/{org.Id}/task-fields",
            new { fields = new[] { new { id = "", name = "Team", type = "select", options = Array.Empty<string>() } } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        using var badType = await admin.PutJsonAsync($"/api/orgs/{org.Id}/task-fields",
            new { fields = new[] { new { id = "", name = "Team", type = "colour", options = Array.Empty<string>() } } });
        Assert.Equal(HttpStatusCode.BadRequest, badType.StatusCode);

        using var put = await admin.PutJsonAsync($"/api/orgs/{org.Id}/task-fields", new
        {
            fields = new object[]
            {
                new { id = "", name = " Customer ", type = "select", options = new[] { "Acme", "Acme", " Globex ", "" } },
                new { id = "", name = "Points", type = "number", options = new[] { "ignored" } },
            },
        });
        var saved = await put.ReadAsync<TaskFieldsResponse>();
        Assert.Equal(["Customer", "Points"], saved.Fields.Select(f => f.Name));
        Assert.Equal(["Acme", "Globex"], saved.Fields[0].Options);
        Assert.Empty(saved.Fields[1].Options);
        Assert.All(saved.Fields, f => Assert.False(string.IsNullOrEmpty(f.Id)));

        // Renaming keeps the id, so tasks keep their values.
        var customerId = saved.Fields[0].Id;
        using var renamed = await admin.PutJsonAsync($"/api/orgs/{org.Id}/task-fields",
            new { fields = new[] { new { id = customerId, name = "Client", type = "select", options = new[] { "Acme" } } } });
        Assert.Equal(customerId, Assert.Single((await renamed.ReadAsync<TaskFieldsResponse>()).Fields).Id);

        using var created = await ana.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = "Roadmap", kind = "kanban" });
        var kanban = await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created);
        using var onKanban = await ana.GetAsync($"/api/kanbans/{kanban.Id}/org-fields");
        Assert.Equal("Client", Assert.Single((await onKanban.ReadAsync<TaskFieldsResponse>()).Fields).Name);
    }
}

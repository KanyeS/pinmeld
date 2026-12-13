using System.Net;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record CommentActorDto(Guid Id, string DisplayName);

public sealed record MetricCommentDto(
    Guid Id, DateTime Time, string? Series, Guid? ParentId, string Text, CommentActorDto Author, DateTime? ResolvedAt, bool CanEdit, bool CanDelete);

/// <summary>Comments on points of a chart: who reads and writes them, threads, resolving and deleting.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class MetricCommentTests(PinmeldApiFactory factory)
{
    [Fact]
    public async Task People_comment_on_a_point_and_answer_in_one_thread()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (outsider, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Viewer"); // in the organisation, not the product
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        var (commenter, commenterMe) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");
        var (viewer, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Viewer");
        using var _ = admin;
        using var __ = commenter;
        using var ___ = viewer;
        using var ____ = outsider;

        using var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "sample", name = "Sample", spaces = new { general = false, projectIds = new[] { project.Id } },
        });
        var source = await created.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
        using var made = await commenter.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new
        {
            projectId = project.Id, dataSourceId = source.Id, name = "Visits", query = new { series = "visits" },
        });
        var metric = await made.ReadAsync<MetricDto>(HttpStatusCode.Created);
        var url = $"/api/metrics/{metric.Id}/comments";

        var at = new DateTime(2024, 5, 2, 10, 0, 0, DateTimeKind.Utc);
        using var first = await commenter.PostJsonAsync(url, new { time = at, series = "Visits", text = "  The newsletter went out.  " });
        var thread = await first.ReadAsync<MetricCommentDto>(HttpStatusCode.Created);
        Assert.Equal("The newsletter went out.", thread.Text);
        Assert.Equal(commenterMe.Id, thread.Author.Id);
        Assert.True(thread.CanEdit);

        await viewer.PostJsonAsync(url, new { time = at, text = "Me too" }).ExpectAsync(HttpStatusCode.Forbidden);
        await outsider.GetAsync(new Uri(url, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound); // the product is hidden from them
        await commenter.PostJsonAsync(url, new { time = at, text = "" }).ExpectAsync(HttpStatusCode.BadRequest);

        // An answer to an answer joins the thread, on its point.
        using var reply = await admin.PostJsonAsync(url, new { time = DateTime.UtcNow, text = "And the sale started.", parentId = thread.Id });
        var answer = await reply.ReadAsync<MetricCommentDto>(HttpStatusCode.Created);
        using var deeper = await commenter.PostJsonAsync(url, new { time = DateTime.UtcNow, text = "Both, then.", parentId = answer.Id });
        var last = await deeper.ReadAsync<MetricCommentDto>(HttpStatusCode.Created);
        Assert.Equal(thread.Id, last.ParentId);
        Assert.Equal(at, last.Time);
        Assert.Equal("Visits", last.Series);

        var seen = await (await viewer.GetAsync(new Uri(url, UriKind.Relative))).ReadAsync<List<MetricCommentDto>>();
        Assert.Equal([thread.Id, answer.Id, last.Id], seen.Select(c => c.Id));
        Assert.All(seen, c => Assert.False(c.CanDelete));
        var elsewhere = await (await viewer.GetAsync(new Uri($"{url}?from=2024-06-01T00:00:00Z&to=2024-07-01T00:00:00Z", UriKind.Relative)))
            .ReadAsync<List<MetricCommentDto>>();
        Assert.Empty(elsewhere);

        // Resolving is the thread's; text is its writer's.
        await viewer.PatchJsonAsync($"/api/metric-comments/{thread.Id}", new { resolved = true }).ExpectAsync(HttpStatusCode.Forbidden);
        await commenter.PatchJsonAsync($"/api/metric-comments/{answer.Id}", new { resolved = true }).ExpectAsync(HttpStatusCode.BadRequest);
        using (var resolved = await admin.PatchJsonAsync($"/api/metric-comments/{thread.Id}", new { resolved = true }))
        {
            Assert.NotNull((await resolved.ReadAsync<MetricCommentDto>()).ResolvedAt);
        }

        await admin.PatchJsonAsync($"/api/metric-comments/{thread.Id}", new { text = "Not mine" }).ExpectAsync(HttpStatusCode.Forbidden);
        await commenter.DeleteAsync(new Uri($"/api/metric-comments/{answer.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.Forbidden);

        // An Admin deletes anyone's; the thread's replies go with it.
        await admin.DeleteAsync(new Uri($"/api/metric-comments/{thread.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NoContent);
        Assert.Empty(await (await viewer.GetAsync(new Uri(url, UriKind.Relative))).ReadAsync<List<MetricCommentDto>>());
        await viewer.GetAsync(new Uri($"/api/metric-comments/{last.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
    }
}

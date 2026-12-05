using System.Net;
using Pinmeld.Api.Hosting.Performance;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record PerformanceStatsDto(string Name, long Calls, long Failed, double TotalMs, double P95Ms, double MaxMs, double DbMs, long DbQueries);

public sealed record PerformanceFeatureDto(PerformanceStatsDto Stats, double Share, List<PerformanceStatsDto> Operations);

public sealed record PerformanceDto(int Minutes, long Calls, double TotalMs, List<PerformanceFeatureDto> Features);

/// <summary>Instance administrators see which features the server's time goes to.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class PerformanceTests(PinmeldApiFactory factory)
{
    [Fact]
    public async Task Requests_are_counted_under_their_feature_with_their_database_work()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        for (var i = 0; i < 3; i++)
        {
            using var response = await admin.GetAsync(new Uri($"/api/orgs/{org.Id}/projects", UriKind.Relative));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var result = await admin.GetAsync(new Uri("/api/admin/performance?minutes=15", UriKind.Relative));
        var performance = await result.ReadAsync<PerformanceDto>();

        Assert.Equal(15, performance.Minutes);
        var orgs = performance.Features.Single(f => f.Stats.Name == "Organisations & projects");
        var projects = orgs.Operations.Single(o => o.Name == "GET /api/orgs/{orgId}/projects");
        Assert.True(projects.Calls >= 3);
        Assert.True(projects.DbQueries >= 3);
        Assert.True(projects.TotalMs >= projects.DbMs);
        Assert.InRange(orgs.Share, 0, 1);
        Assert.Equal(performance.Features.OrderByDescending(f => f.Stats.TotalMs).Select(f => f.Stats.Name), performance.Features.Select(f => f.Stats.Name));
    }

    [Fact]
    public async Task Only_instance_administrators_see_it()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (member, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Admin");
        await member.GetAsync(new Uri("/api/admin/performance", UriKind.Relative)).ExpectAsync(HttpStatusCode.Forbidden);
    }

    [Fact]
    public void Percentiles_come_from_the_histogram_and_never_exceed_the_slowest_call()
    {
        var stats = new PerformanceRecorder.Stats();
        for (var i = 0; i < 95; i++)
        {
            stats.Add(4, 1, 1, failed: false);
        }

        for (var i = 0; i < 5; i++)
        {
            stats.Add(400, 0, 0, failed: true);
        }

        Assert.Equal(5, stats.Percentile(0.95)); // 4 ms falls in the "up to 5 ms" step
        Assert.Equal(400, stats.Percentile(0.99)); // the 500 ms step, capped at the slowest call
        Assert.Equal((100, 5, 95), (stats.Calls, stats.Failed, stats.DbQueries));
    }

    [Theory]
    [InlineData("api/orgs/{orgId:guid}/projects/", "/api/orgs/{orgId}/projects")]
    [InlineData("/sites/{slug}/{**path}", "/sites/{slug}/{**path}")]
    [InlineData("api/docs/{docId:guid}/revisions/{n:int:min(1)}", "/api/docs/{docId}/revisions/{n}")]
    [InlineData("api/items/{id?}", "/api/items/{id}")]
    public void Routes_read_like_their_openapi_paths(string route, string expected) => Assert.Equal(expected, PerformanceTracking.RouteName(route));

    [Theory]
    [InlineData("Annotations", "Comments")]
    [InlineData("Presence", "Live cursors")]
    [InlineData("kanbans", "Kanban")]
    [InlineData("somethingNew", "SomethingNew")]
    public void Tags_read_as_feature_names(string tag, string expected) => Assert.Equal(expected, PerformanceTracking.FeatureName(tag));
}

using System.Net;
using System.Text;
using System.Text.Json;
using Pinmeld.Api.Features.DataSources;
using Pinmeld.Api.Features.DataSources.Adapters;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

/// <summary>PostHog, Plausible, Umami and any JSON API.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class WebAnalyticsTests(PinmeldApiFactory factory)
{
    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task<(HttpClient Admin, Guid OrgId, Guid ProjectId, HttpClient Commenter)> OrgAsync(PinmeldApiFactory factory)
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        var (commenter, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");
        return (admin, org.Id, project.Id, commenter);
    }

    private static async Task<Guid> ConnectAsync(HttpClient admin, Guid orgId, Guid projectId, string kind, object settings, object secrets)
    {
        using var response = await admin.PostJsonAsync($"/api/orgs/{orgId}/data-sources", new
        {
            kind, name = $"{kind} source", settings, secrets, spaces = new { general = false, projectIds = new[] { projectId } },
        });
        return (await response.ReadAsync<DataSourceDto>(HttpStatusCode.Created)).Id;
    }

    private static async Task<QueryResultDto> ChartAsync(HttpClient client, Guid orgId, Guid projectId, Guid sourceId, object query, string from, string to)
    {
        using var created = await client.PostJsonAsync($"/api/orgs/{orgId}/metrics", new { projectId, dataSourceId = sourceId, name = $"Chart {Guid.NewGuid():N}", query });
        var metric = await created.ReadAsync<MetricDto>(HttpStatusCode.Created);
        using var answer = await client.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { from, to });
        return await answer.ReadAsync<QueryResultDto>();
    }

    private static long Ms(int y, int m, int d, int h = 0) => new DateTimeOffset(y, m, d, h, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    [Fact]
    public async Task PostHog_trends_are_built_for_everyone_and_HogQL_is_for_Admins()
    {
        var host = $"https://ph{Guid.NewGuid():N}.example";
        factory.Outbound.Responders[$"{host}/api/projects/7/query/"] = (_, body) => body.Contains("HogQLQuery", StringComparison.Ordinal)
            ? Json("""{"columns":["day","n"],"results":[["2024-05-01T00:00:00Z",4],["2024-05-02T00:00:00Z",6]]}""")
            : Json("""
                {"results":[
                  {"label":"$pageview","breakdown_value":"Chrome","days":["2024-05-01","2024-05-02"],"data":[10,12]},
                  {"label":"$pageview","breakdown_value":"Firefox","days":["2024-05-01","2024-05-02"],"data":[3,null]}]}
                """);
        var (admin, orgId, projectId, commenter) = await OrgAsync(factory);
        using var _ = admin;
        using var __ = commenter;
        var source = await ConnectAsync(admin, orgId, projectId, "posthog", new { url = host, projectId = "7" }, new { apiKey = "phx_k" });

        var result = await ChartAsync(commenter, orgId, projectId, source,
            new { events = new[] { "$pageview" }, math = "dau", over = "time", breakdown = "$browser" }, "2024-05-01T00:00:00Z", "2024-05-08T00:00:00Z");
        Assert.Equal(["time", "Chrome", "Firefox"], result.Columns.Select(c => c.Name));
        Assert.Equal("users", result.Columns[1].Unit);
        Assert.Equal(Ms(2024, 5, 2), result.Rows[1][0].GetInt64());
        Assert.Equal(JsonValueKind.Null, result.Rows[1][2].ValueKind);

        var (sent, body) = Assert.Single(factory.Outbound.To($"{host}/api/projects/7/query/"));
        Assert.Equal("Bearer phx_k", sent.Headers.Authorization?.ToString());
        using (var request = JsonDocument.Parse(body))
        {
            var q = request.RootElement.GetProperty("query");
            Assert.Equal("TrendsQuery", q.GetProperty("kind").GetString());
            Assert.Equal("dau", q.GetProperty("series")[0].GetProperty("math").GetString());
            Assert.Equal("day", q.GetProperty("interval").GetString());
            Assert.Equal("$browser", q.GetProperty("breakdownFilter").GetProperty("breakdown").GetString());
        }

        var hogql = new { hogql = "SELECT toStartOfDay(timestamp) AS day, count() AS n FROM events WHERE timestamp >= {{from}} GROUP BY day" };
        await commenter.PostJsonAsync($"/api/orgs/{orgId}/metrics", new { projectId, dataSourceId = source, name = "HogQL", query = hogql }).ExpectAsync(HttpStatusCode.Forbidden);
        var raw = await ChartAsync(admin, orgId, projectId, source, hogql, "2024-05-01T00:00:00Z", "2024-05-03T00:00:00Z");
        Assert.Equal(["day", "n"], raw.Columns.Select(c => c.Name));
        Assert.Equal("Time", raw.Columns[0].Type);
        Assert.Contains(factory.Outbound.To($"{host}/api/projects/7/query/"), r => r.Body.Contains("toDateTime(\\u00272024-05-01 00:00:00\\u0027, \\u0027UTC\\u0027)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Plausible_charts_ask_the_stats_api_and_filter()
    {
        var host = $"https://pl{Guid.NewGuid():N}.example";
        factory.Outbound.Responders[$"{host}/api/v2/query"] = (_, _) => Json("""
            {"results":[{"metrics":[120,0.5],"dimensions":["Google"]},{"metrics":[40,0.25],"dimensions":["Direct / None"]}]}
            """);
        var (admin, orgId, projectId, commenter) = await OrgAsync(factory);
        using var _ = admin;
        using var __ = commenter;
        var source = await ConnectAsync(admin, orgId, projectId, "plausible", new { url = host, siteId = "shop.example" }, new { apiKey = "pk" });

        var result = await ChartAsync(commenter, orgId, projectId, source,
            new { metrics = new[] { "visitors", "bounce_rate" }, over = "total", breakdown = "visit:source", filter = new { dimension = "event:page", match = "contains", value = "/blog" } },
            "2024-05-01T00:00:00Z", "2024-05-31T00:00:00Z");
        Assert.Equal(["Source", "visitors", "bounce_rate"], result.Columns.Select(c => c.Name));
        Assert.Equal("%", result.Columns[2].Unit);
        Assert.Equal("Google", result.Rows[0][0].GetString());

        using var request = JsonDocument.Parse(Assert.Single(factory.Outbound.To($"{host}/api/v2/query")).Body);
        Assert.Equal("shop.example", request.RootElement.GetProperty("site_id").GetString());
        Assert.Equal(["2024-05-01", "2024-05-31"], request.RootElement.GetProperty("date_range").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal("""[["contains","event:page",["/blog"]]]""", request.RootElement.GetProperty("filters").GetRawText());

        // Only Plausible's own metrics.
        await commenter.PostJsonAsync($"/api/orgs/{orgId}/metrics", new { projectId, dataSourceId = source, name = "Bad", query = new { metrics = new[] { "revenue" } } })
            .ExpectAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Umami_signs_in_with_a_password_and_charts_pageviews_and_visitors()
    {
        var host = $"https://um{Guid.NewGuid():N}.example/api";
        var website = Guid.NewGuid();
        factory.Outbound.Responders[$"{host}/auth/login"] = (_, body) => body.Contains("\"password\":\"pw\"", StringComparison.Ordinal)
            ? Json("""{"token":"umami-token"}""")
            : Json("""{"error":"Incorrect username and/or password."}""", HttpStatusCode.Unauthorized);
        factory.Outbound.Responders[$"{host}/websites/{website}/pageviews"] = (_, _) => Json("""
            {"pageviews":[{"x":"2024-05-01 00:00:00","y":50},{"x":"2024-05-02 00:00:00","y":70}],"sessions":[{"x":"2024-05-01 00:00:00","y":20},{"x":"2024-05-02 00:00:00","y":25}]}
            """);
        factory.Outbound.Responders[$"{host}/websites/{website}/stats"] = (_, _) => Json("""{"pageviews":{"value":120},"visitors":{"value":45},"totaltime":{"value":3600}}""");
        var (admin, orgId, projectId, commenter) = await OrgAsync(factory);
        using var _ = admin;
        using var __ = commenter;
        var source = await ConnectAsync(admin, orgId, projectId, "umami", new { url = host, websiteId = website.ToString(), username = "admin" }, new { password = "pw" });

        var series = await ChartAsync(commenter, orgId, projectId, source, new { metrics = new[] { "pageviews", "visitors" }, over = "time" }, "2024-05-01T00:00:00Z", "2024-05-08T00:00:00Z");
        Assert.Equal(["time", "pageviews", "visitors"], series.Columns.Select(c => c.Name));
        Assert.Equal((70.0, 25.0), (series.Rows[1][1].GetDouble(), series.Rows[1][2].GetDouble()));
        var (sent, _) = Assert.Single(factory.Outbound.To($"{host}/websites/{website}/pageviews"));
        Assert.Equal("Bearer umami-token", sent.Headers.Authorization?.ToString());
        Assert.Contains("unit=day", sent.RequestUri!.Query, StringComparison.Ordinal);

        var totals = await ChartAsync(commenter, orgId, projectId, source, new { metrics = new[] { "visitors", "totaltime" }, over = "total" }, "2024-05-01T00:00:00Z", "2024-05-08T00:00:00Z");
        Assert.Equal((45.0, 3600.0), (totals.Rows[0][0].GetDouble(), totals.Rows[0][1].GetDouble()));
        Assert.Single(factory.Outbound.To($"{host}/auth/login")); // the token is kept

        await commenter.PostJsonAsync($"/api/orgs/{orgId}/metrics", new { projectId, dataSourceId = source, name = "Bad", query = new { metrics = new[] { "bounces" }, over = "time" } })
            .ExpectAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_JSON_API_is_read_under_its_address_only()
    {
        var host = $"https://js{Guid.NewGuid():N}.example";
        factory.Outbound.Responders[$"{host}/v1/stats"] = (_, _) => Json("""
            {"data":{"days":[{"at":1714521600,"visits":5,"orders":1,"name":"a"},{"at":1714608000,"visits":8,"orders":2,"name":"b"}]}}
            """);
        var (admin, orgId, projectId, commenter) = await OrgAsync(factory);
        using var _ = admin;
        using var __ = commenter;
        var source = await ConnectAsync(admin, orgId, projectId, "http-json", new { url = $"{host}/v1/", headerName = "X-API-Key" }, new { headerValue = "k1" });

        var result = await ChartAsync(commenter, orgId, projectId, source,
            new { path = "stats?from={{from}}&until={{toUnix}}", rows = "data.days", time = "at", fields = new[] { "visits", "orders" } }, "2024-05-01T00:00:00Z", "2024-05-03T00:00:00Z");
        Assert.Equal(["at", "visits", "orders"], result.Columns.Select(c => c.Name));
        Assert.Equal("Time", result.Columns[0].Type);
        Assert.Equal(Ms(2024, 5, 2), result.Rows[1][0].GetInt64());

        var (sent, _) = Assert.Single(factory.Outbound.To($"{host}/v1/stats"));
        Assert.Equal("?from=2024-05-01T00%3A00%3A00Z&until=1714694400", sent.RequestUri!.Query);
        Assert.Equal("k1", sent.Headers.GetValues("X-API-Key").Single());

        foreach (var path in new[] { "../admin", "/v1/stats", "https://evil.example/", "%2e%2e/admin", "//evil.example/x" })
        {
            await commenter.PostJsonAsync($"/api/orgs/{orgId}/metrics", new { projectId, dataSourceId = source, name = "Out", query = new { path, rows = "" } })
                .ExpectAsync(HttpStatusCode.BadRequest);
        }

        var range = new TimeRange(DateTime.UnixEpoch, DateTime.UnixEpoch.AddDays(1), TimeSpan.FromHours(1));
        var resolved = HttpJsonAdapter.Resolve($"{host}/v1/", "x/%2E%2E/%2E%2E/admin", range);
        Assert.True(resolved is null || resolved.AbsolutePath.StartsWith("/v1/", StringComparison.Ordinal), resolved?.ToString());
        Assert.Equal(2, HttpJsonAdapter.Find(JsonDocument.Parse("""{"a":[{"b":[1,2]}]}""").RootElement, "a[0].b")?.Count);
    }
}

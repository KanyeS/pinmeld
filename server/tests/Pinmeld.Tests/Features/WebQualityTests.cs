using System.Net;
using System.Text;
using System.Text.Json;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record CatalogEntryDto(string Name, string? Description, string? Kind);

public sealed record CatalogDto(List<CatalogEntryDto> Entries, bool Truncated);

/// <summary>Core Web Vitals from the Chrome UX Report's history, and Sentry's errors and transactions.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class WebQualityTests(PinmeldApiFactory factory)
{
    private const string Crux = "https://chromeuxreport.googleapis.com/v1/records:queryHistoryRecord";

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private async Task<(HttpClient Admin, Guid OrgId, Guid ProjectId, Guid SourceId)> ConnectAsync(string kind, object settings, object secrets)
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        using var response = await admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind, name = kind, settings, secrets, spaces = new { general = false, projectIds = new[] { project.Id } },
        });
        return (admin, org.Id, project.Id, (await response.ReadAsync<DataSourceDto>(HttpStatusCode.Created)).Id);
    }

    private static async Task<QueryResultDto> PreviewAsync(HttpClient client, Guid orgId, Guid projectId, Guid sourceId, object query, string from, string to)
    {
        using var answer = await client.PostJsonAsync($"/api/orgs/{orgId}/metrics/preview", new { projectId, dataSourceId = sourceId, query, from, to });
        return await answer.ReadAsync<QueryResultDto>();
    }

    private static long Ms(int y, int m, int d) => new DateTimeOffset(y, m, d, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static string History(double?[] lcp, string?[] cls, double[] good)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var densities = string.Join(",", good.Select(v => v.ToString(inv)));
        var p75 = string.Join(",", lcp.Select(v => v?.ToString(inv) ?? "null"));
        var shifts = string.Join(",", cls.Select(v => v is null ? "null" : $"\"{v}\""));
        return """{"record":{"key":{"origin":"https://shop.example"},"metrics":{"largest_contentful_paint":{"histogramTimeseries":[{"start":0,"end":2500,"densities":["""
            + densities + """]}],"percentilesTimeseries":{"p75s":[""" + p75 + """]}},"cumulative_layout_shift":{"percentilesTimeseries":{"p75s":["""
            + shifts + """]}}},"collectionPeriods":[""" + """
                {"firstDate":{"year":2024,"month":4,"day":7},"lastDate":{"year":2024,"month":5,"day":4}},
                {"firstDate":{"year":2024,"month":4,"day":14},"lastDate":{"year":2024,"month":5,"day":11}},
                {"firstDate":{"year":2024,"month":4,"day":21},"lastDate":{"year":2024,"month":5,"day":18}}]}}
                """;
    }

    [Fact]
    public async Task Core_Web_Vitals_come_week_by_week_and_by_device()
    {
        var key = $"key-{Guid.NewGuid():N}";
        factory.Outbound.Responders[Crux] = (request, body) =>
        {
            if (request.Headers.GetValues("X-Goog-Api-Key").Single() != key)
            {
                return Json("""{"error":{"code":403,"message":"API key not valid."}}""", HttpStatusCode.Forbidden);
            }

            return body.Contains("TABLET", StringComparison.Ordinal)
                ? Json("""{"error":{"code":404,"message":"chrome ux report data not found"}}""", HttpStatusCode.NotFound)
                : body.Contains("DESKTOP", StringComparison.Ordinal)
                    ? Json(History([1200, 1300, 1250], ["0.01", "0.02", "0.02"], [0.9, 0.91, 0.92]))
                    : Json(History([2400, null, 2600], ["0.1", "0.12", "NaN"], [0.75, 0.76, 0.7]));
        };
        var (admin, orgId, projectId, source) = await ConnectAsync("crux", new { origin = "https://shop.example" }, new { apiKey = key });
        using var _ = admin;

        var weeks = await PreviewAsync(admin, orgId, projectId, source,
            new { metrics = new[] { "largest_contentful_paint", "largest_contentful_paint:good", "cumulative_layout_shift" }, over = "time" },
            "2024-05-01T00:00:00Z", "2024-05-20T00:00:00Z");
        Assert.Equal(["time", "largest_contentful_paint", "largest_contentful_paint:good", "cumulative_layout_shift"], weeks.Columns.Select(c => c.Name));
        Assert.Equal(["ms", "%", null], weeks.Columns.Skip(1).Select(c => c.Unit));
        Assert.Equal(Ms(2024, 5, 4), weeks.Rows[0][0].GetInt64());
        Assert.Equal(2400, weeks.Rows[0][1].GetDouble());
        Assert.Equal(75, weeks.Rows[0][2].GetDouble());
        Assert.Equal(0.1, weeks.Rows[0][3].GetDouble());
        Assert.Equal(JsonValueKind.Null, weeks.Rows[1][1].ValueKind);
        Assert.Equal(JsonValueKind.Null, weeks.Rows[2][3].ValueKind); // "NaN"

        using (var sent = JsonDocument.Parse(factory.Outbound.To(Crux).Last().Body))
        {
            Assert.Equal("https://shop.example", sent.RootElement.GetProperty("origin").GetString());
            Assert.Equal(["largest_contentful_paint", "cumulative_layout_shift"], sent.RootElement.GetProperty("metrics").EnumerateArray().Select(m => m.GetString()));
            Assert.False(sent.RootElement.TryGetProperty("formFactor", out JsonElement _));
        }

        // A page, by device: tablets have too few visitors, so they're left out; a short range shows the latest week.
        var devices = await PreviewAsync(admin, orgId, projectId, source,
            new { metrics = new[] { "largest_contentful_paint" }, over = "total", breakdown = "formFactor", url = "https://shop.example/checkout" },
            "2024-06-01T00:00:00Z", "2024-06-02T00:00:00Z");
        Assert.Equal(["Device", "largest_contentful_paint"], devices.Columns.Select(c => c.Name));
        Assert.Equal([("Phones", 2600d), ("Desktops", 1250d)],
            devices.Rows.Select(r => (r[0].GetString(), r[1].GetDouble())).OrderByDescending(r => r.Item2));
        Assert.Contains(factory.Outbound.To(Crux), r => r.Body.Contains("\"url\":\"https://shop.example/checkout\"", StringComparison.Ordinal));

        await admin.PostJsonAsync($"/api/orgs/{orgId}/metrics/preview", new
        {
            projectId, dataSourceId = source, query = new { metrics = new[] { "largest_contentful_paint" }, url = "javascript:alert(1)" },
            from = "2024-05-01T00:00:00Z", to = "2024-05-20T00:00:00Z",
        }).ExpectAsync(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Sentry_counts_errors_over_time_by_release_and_as_totals()
    {
        var host = $"https://sentry{Guid.NewGuid():N}.example";
        factory.Outbound.Responders[$"{host}/api/0/organizations/acme/events-stats/"] = (request, _) =>
            request.RequestUri!.Query.Contains("topEvents", StringComparison.Ordinal)
                ? Json("""
                    {"1.2.0":{"data":[[1714521600,[{"count":3}]],[1714608000,[{"count":5}]]],"order":0},
                     "1.1.0":{"data":[[1714521600,[{"count":1}]],[1714608000,[{"count":0}]]],"order":1}}
                    """)
                : request.RequestUri.Query.Contains("yAxis=count_unique", StringComparison.Ordinal)
                    ? Json("""
                        {"count()":{"data":[[1714521600,[{"count":4}]],[1714608000,[{"count":5}]]]},
                         "count_unique(user)":{"data":[[1714521600,[{"count":2}]],[1714608000,[{"count":3}]]]}}
                        """)
                    : Json("""{"data":[[1714521600,[{"count":0.25}]]]}""");
        factory.Outbound.Responders[$"{host}/api/0/organizations/acme/events/"] = (_, _) =>
            Json("""{"data":[{"transaction":"/checkout","p95(transaction.duration)":812.5,"failure_rate()":0.031},{"transaction":"/","p95(transaction.duration)":120,"failure_rate()":0}]}""");
        factory.Outbound.Responders[$"{host}/api/0/organizations/acme/projects/"] = (_, _) => Json("""[{"id":"42","slug":"web","name":"Web"}]""");
        var (admin, orgId, projectId, source) = await ConnectAsync("sentry", new { url = host, organization = "acme" }, new { token = "sntrys_x" });
        using var _ = admin;

        var catalog = await (await admin.GetAsync(new Uri($"/api/orgs/{orgId}/data-sources/{source}/catalog?projectId={projectId}", UriKind.Relative)))
            .ReadAsync<CatalogDto>();
        Assert.Contains(catalog.Entries, e => e is { Name: "42", Description: "Web", Kind: "project" });

        var byRelease = await PreviewAsync(admin, orgId, projectId, source,
            new { dataset = "errors", project = "42", query = "level:error", metrics = new[] { "count()" }, over = "time", breakdown = "release" },
            "2024-05-01T00:00:00Z", "2024-05-08T00:00:00Z");
        Assert.Equal(["time", "1.2.0", "1.1.0"], byRelease.Columns.Select(c => c.Name));
        Assert.Equal(1714608000000, byRelease.Rows[1][0].GetInt64());
        Assert.Equal(5, byRelease.Rows[1][1].GetDouble());
        var (sent, _) = factory.Outbound.To($"{host}/api/0/organizations/acme/events-stats/").Last();
        Assert.Equal("Bearer sntrys_x", sent.Headers.Authorization?.ToString());
        var query = Uri.UnescapeDataString(sent.RequestUri!.Query);
        Assert.Contains("dataset=errors", query, StringComparison.Ordinal);
        Assert.Contains("project=42", query, StringComparison.Ordinal);
        Assert.Contains("query=level:error", query, StringComparison.Ordinal);
        Assert.Contains("interval=1d", query, StringComparison.Ordinal);
        Assert.Contains("field=release", query, StringComparison.Ordinal);

        var two = await PreviewAsync(admin, orgId, projectId, source,
            new { metrics = new[] { "count()", "count_unique(user)" }, over = "time" }, "2024-05-01T00:00:00Z", "2024-05-02T00:00:00Z");
        Assert.Equal(["time", "Events", "Users affected"], two.Columns.Select(c => c.Name));
        Assert.Equal([5d, 3d], two.Rows[1].Skip(1).Select(v => v.GetDouble()));
        Assert.Contains("interval=1h", factory.Outbound.To($"{host}/api/0/organizations/acme/events-stats/").Last().Request.RequestUri!.Query, StringComparison.Ordinal);

        var slow = await PreviewAsync(admin, orgId, projectId, source,
            new { dataset = "transactions", metrics = new[] { "p95(transaction.duration)", "failure_rate()" }, over = "total", breakdown = "transaction" },
            "2024-05-01T00:00:00Z", "2024-05-08T00:00:00Z");
        Assert.Equal(["Transaction", "p95(transaction.duration)", "failure_rate()"], slow.Columns.Select(c => c.Name));
        Assert.Equal(["ms", "%"], slow.Columns.Skip(1).Select(c => c.Unit));
        Assert.Equal(3.1, slow.Rows[0][2].GetDouble());

        // Transactions' measures aren't errors'.
        await admin.PostJsonAsync($"/api/orgs/{orgId}/metrics/preview", new
        {
            projectId, dataSourceId = source, query = new { dataset = "errors", metrics = new[] { "apdex()" } },
            from = "2024-05-01T00:00:00Z", to = "2024-05-08T00:00:00Z",
        }).ExpectAsync(HttpStatusCode.UnprocessableEntity);
    }
}

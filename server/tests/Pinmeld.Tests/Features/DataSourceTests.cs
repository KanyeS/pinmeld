using System.Net;
using System.Text;
using System.Text.Json;
using Pinmeld.Api.Features.DataSources;
using Pinmeld.Api.Features.DataSources.Adapters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

public sealed record DataSourceSpacesDto(bool General, List<Guid> ProjectIds);

public sealed record DataSourceDto(Guid Id, string Kind, string Name, Dictionary<string, string> Settings, List<string> SecretsSet, DataSourceSpacesDto Spaces, string? LastError);

public sealed record UsableDataSourceDto(Guid Id, string Kind, string Name);

public sealed record MetricDto(Guid Id, Guid? ProjectId, Guid DataSourceId, string Name, JsonElement Query, string DefaultRange, bool CanEdit);

public sealed record ResultColumnDto(string Name, string Type, string? Unit);

public sealed record QueryResultDto(List<ResultColumnDto> Columns, List<List<JsonElement>> Rows, bool Truncated, DateTime From, DateTime To, int StepSeconds);

public sealed record SnapshotDto(Guid Id, Guid? MetricId, string Name, QueryResultDto Result);

public sealed record TestResultDto(bool Ok, string? Error);

public sealed record MarkerDto(long Time, string Label, string? Url);

public sealed record MarkedResultDto(List<MarkerDto> Markers);

public sealed record PublicSnapshotsDto(List<SnapshotDto> Snapshots);

public sealed record PublicDocSnapshotsDto(PublicSnapshotsDto Doc);

/// <summary>Data sources (connected by organisation Admins, shared with doc spaces) and the metrics charted from them.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class DataSourceTests(PinmeldApiFactory factory)
{
    private const string Matrix = """
        {"status":"success","data":{"resultType":"matrix","result":[
          {"metric":{"__name__":"http_requests","job":"api"},"values":[[1700000000,"1"],[1700000060,"0.5"]]},
          {"metric":{"__name__":"http_requests","job":"web"},"values":[[1700000000,"2"]]}
        ]}}
        """;

    private sealed record Org(HttpClient Admin, Guid Id, Guid ProjectId, HttpClient Commenter, HttpClient Viewer) : IDisposable
    {
        public void Dispose()
        {
            Admin.Dispose();
            Commenter.Dispose();
            Viewer.Dispose();
        }
    }

    private async Task<Org> OrgAsync()
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        var (commenter, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");
        var (viewer, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Viewer");
        return new Org(admin, org.Id, project.Id, commenter, viewer);
    }

    /// <summary>A Prometheus at a fresh address, answering queries with <paramref name="answer"/>.</summary>
    private string Prometheus(string answer = Matrix, HttpStatusCode status = HttpStatusCode.OK)
    {
        var url = $"https://prom-{Guid.NewGuid():N}.example";
        factory.Outbound.Responders[url + "/api/v1/"] = (_, _) => new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "application/json") };
        return url;
    }

    private static async Task<DataSourceDto> ConnectAsync(Org org, string url, bool shareWithProject = true)
    {
        using var response = await org.Admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "prometheus", name = "Prod metrics", settings = new { url }, secrets = new { token = "s3cret-token" },
            spaces = new { general = false, projectIds = shareWithProject ? new[] { org.ProjectId } : [] },
        });
        return await response.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
    }

    private static async Task<MetricDto> MetricAsync(HttpClient client, Org org, Guid sourceId, string name = "Requests", object? query = null)
    {
        using var response = await client.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new
        {
            projectId = org.ProjectId, dataSourceId = sourceId, name, query = query ?? new { promql = "rate(http_requests[5m])", legend = "{{job}}" },
        });
        return await response.ReadAsync<MetricDto>(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Admins_connect_sources_and_their_secrets_are_never_sent_back()
    {
        using var org = await OrgAsync();
        var source = await ConnectAsync(org, Prometheus());

        Assert.Equal(["token"], source.SecretsSet);
        using (var list = await org.Admin.GetAsync(new Uri($"/api/orgs/{org.Id}/data-sources", UriKind.Relative)))
        {
            var text = await list.Content.ReadAsStringAsync();
            Assert.DoesNotContain("s3cret-token", text, StringComparison.Ordinal);
            Assert.Equal([org.ProjectId], Assert.Single(JsonSerializer.Deserialize<List<DataSourceDto>>(text, ApiClientExtensions.Json)!).Spaces.ProjectIds);
        }

        // Only Admins manage them.
        await org.Commenter.GetAsync(new Uri($"/api/orgs/{org.Id}/data-sources", UriKind.Relative)).ExpectAsync(HttpStatusCode.Forbidden);
        await org.Commenter.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new { kind = "sample", name = "Mine" }).ExpectAsync(HttpStatusCode.Forbidden);

        // Leaving secrets out keeps them; an empty one removes it.
        using (var rename = await org.Admin.PatchJsonAsync($"/api/orgs/{org.Id}/data-sources/{source.Id}", new { name = "Renamed", settings = new { url = "https://prom.example", username = "pinmeld" } }))
        {
            var renamed = await rename.ReadAsync<DataSourceDto>();
            Assert.Equal("Renamed", renamed.Name);
            Assert.Equal(["token"], renamed.SecretsSet);
            Assert.Equal("pinmeld", renamed.Settings["username"]);
        }

        using (var clear = await org.Admin.PatchJsonAsync($"/api/orgs/{org.Id}/data-sources/{source.Id}", new { secrets = new { token = "" } }))
        {
            Assert.Empty((await clear.ReadAsync<DataSourceDto>()).SecretsSet);
        }
    }

    [Fact]
    public async Task Settings_are_checked()
    {
        using var org = await OrgAsync();
        await org.Admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new { kind = "prometheus", name = "No address", settings = new { } }).ExpectAsync(HttpStatusCode.BadRequest);
        await org.Admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new { kind = "prometheus", name = "Bad", settings = new { url = "file:///etc/passwd" } }).ExpectAsync(HttpStatusCode.BadRequest);
        await org.Admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new { kind = "nope", name = "Unknown" }).ExpectAsync(HttpStatusCode.BadRequest);
        await org.Admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "sample", name = "Elsewhere", spaces = new { general = false, projectIds = new[] { Guid.NewGuid() } },
        }).ExpectAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task A_space_charts_only_sources_shared_with_it()
    {
        using var org = await OrgAsync();
        var source = await ConnectAsync(org, Prometheus(), shareWithProject: false);

        using (var usable = await org.Commenter.GetAsync(new Uri($"/api/orgs/{org.Id}/data-sources/usable?projectId={org.ProjectId}", UriKind.Relative)))
        {
            Assert.Empty(await usable.ReadAsync<List<UsableDataSourceDto>>());
        }

        await org.Commenter.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new { projectId = org.ProjectId, dataSourceId = source.Id, name = "R", query = new { promql = "up" } })
            .ExpectAsync(HttpStatusCode.BadRequest);

        await org.Admin.PutJsonAsync($"/api/orgs/{org.Id}/data-sources/{source.Id}/spaces", new { general = false, projectIds = new[] { org.ProjectId } }).ExpectAsync(HttpStatusCode.OK);
        using (var usable = await org.Commenter.GetAsync(new Uri($"/api/orgs/{org.Id}/data-sources/usable?projectId={org.ProjectId}", UriKind.Relative)))
        {
            Assert.Equal(source.Id, Assert.Single(await usable.ReadAsync<List<UsableDataSourceDto>>()).Id);
        }

        var metric = await MetricAsync(org.Commenter, org, source.Id);
        await org.Viewer.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { range = "1h" }).ExpectAsync(HttpStatusCode.OK);

        // Unshared, its metrics stop answering.
        await org.Admin.PutJsonAsync($"/api/orgs/{org.Id}/data-sources/{source.Id}/spaces", new { general = true, projectIds = Array.Empty<Guid>() }).ExpectAsync(HttpStatusCode.OK);
        await org.Viewer.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { range = "1h" }).ExpectAsync(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Metrics_query_prometheus_with_the_secret_and_answer_with_a_table()
    {
        using var org = await OrgAsync();
        var url = Prometheus();
        var source = await ConnectAsync(org, url);
        var metric = await MetricAsync(org.Commenter, org, source.Id);
        Assert.True(metric.CanEdit);

        using var response = await org.Viewer.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { from = "2023-11-14T22:13:20Z", to = "2023-11-14T23:13:20Z" });
        var result = await response.ReadAsync<QueryResultDto>();

        Assert.Equal(["time", "api", "web"], result.Columns.Select(c => c.Name));
        Assert.Equal(["Time", "Number", "Number"], result.Columns.Select(c => c.Type));
        Assert.Equal(2, result.Rows.Count);
        Assert.Equal(1700000000000, result.Rows[0][0].GetInt64());
        Assert.Equal((1.0, 2.0), (result.Rows[0][1].GetDouble(), result.Rows[0][2].GetDouble()));
        Assert.Equal(JsonValueKind.Null, result.Rows[1][2].ValueKind); // web has no second point
        Assert.Equal(15, result.StepSeconds);

        var sent = Assert.Single(factory.Outbound.To(url + "/api/v1/query_range")).Request;
        Assert.Equal("Bearer s3cret-token", sent.Headers.Authorization?.ToString());
        Assert.Contains("query=rate%28http_requests%5B5m%5D%29", sent.RequestUri!.Query, StringComparison.Ordinal);
        Assert.Contains("start=1700000000&end=1700003600&step=15", sent.RequestUri.Query, StringComparison.Ordinal);

        // Asked again, the answer comes from what's kept.
        await org.Commenter.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { from = "2023-11-14T22:13:20Z", to = "2023-11-14T23:13:20Z" }).ExpectAsync(HttpStatusCode.OK);
        Assert.Single(factory.Outbound.To(url + "/api/v1/query_range"));
    }

    [Fact]
    public async Task Viewers_see_metrics_but_only_commenters_and_up_change_them()
    {
        using var org = await OrgAsync();
        var source = await ConnectAsync(org, Prometheus());
        var metric = await MetricAsync(org.Commenter, org, source.Id);

        using (var list = await org.Viewer.GetAsync(new Uri($"/api/orgs/{org.Id}/metrics?projectId={org.ProjectId}", UriKind.Relative)))
        {
            Assert.False(Assert.Single(await list.ReadAsync<List<MetricDto>>()).CanEdit);
        }

        await org.Viewer.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new { projectId = org.ProjectId, dataSourceId = source.Id, name = "V", query = new { promql = "up" } })
            .ExpectAsync(HttpStatusCode.Forbidden);
        await org.Viewer.PatchJsonAsync($"/api/metrics/{metric.Id}", new { name = "Mine" }).ExpectAsync(HttpStatusCode.Forbidden);
        await org.Viewer.DeleteAsync(new Uri($"/api/metrics/{metric.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.Forbidden);

        // People outside the organisation don't learn it exists.
        using var other = await OrgAsync();
        await other.Commenter.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { range = "1h" }).ExpectAsync(HttpStatusCode.NotFound);

        using (var renamed = await org.Commenter.PatchJsonAsync($"/api/metrics/{metric.Id}", new { name = "Request rate", defaultRange = "24h" }))
        {
            var updated = await renamed.ReadAsync<MetricDto>();
            Assert.Equal(("Request rate", "24h"), (updated.Name, updated.DefaultRange));
        }

        await org.Commenter.DeleteAsync(new Uri($"/api/metrics/{metric.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Metric_names_queries_and_ranges_are_checked()
    {
        using var org = await OrgAsync();
        var source = await ConnectAsync(org, Prometheus());
        var metric = await MetricAsync(org.Commenter, org, source.Id, "Requests");

        await org.Commenter.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new { projectId = org.ProjectId, dataSourceId = source.Id, name = "requests", query = new { promql = "up" } })
            .ExpectAsync(HttpStatusCode.BadRequest); // taken, whatever the case
        await org.Commenter.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new { projectId = org.ProjectId, dataSourceId = source.Id, name = "a [[b]]", query = new { promql = "up" } })
            .ExpectAsync(HttpStatusCode.BadRequest);
        await org.Commenter.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new { projectId = org.ProjectId, dataSourceId = source.Id, name = "Empty", query = new { promql = " " } })
            .ExpectAsync(HttpStatusCode.BadRequest);
        await org.Commenter.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { range = "forever" }).ExpectAsync(HttpStatusCode.BadRequest);
        await org.Commenter.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { from = "2024-01-02T00:00:00Z", to = "2024-01-01T00:00:00Z" }).ExpectAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Source_errors_are_explained()
    {
        using var org = await OrgAsync();
        var source = await ConnectAsync(org, Prometheus("""{"status":"error","errorType":"bad_data","error":"parse error at char 5"}""", HttpStatusCode.BadRequest));
        var metric = await MetricAsync(org.Commenter, org, source.Id);

        using var response = await org.Commenter.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { range = "1h" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("Prometheus: parse error at char 5", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using var test = await org.Admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources/{source.Id}/test", new { });
        var outcome = await test.ReadAsync<TestResultDto>();
        Assert.False(outcome.Ok);

        using var list = await org.Admin.GetAsync(new Uri($"/api/orgs/{org.Id}/data-sources", UriKind.Relative));
        Assert.Contains("parse error", Assert.Single(await list.ReadAsync<List<DataSourceDto>>()).LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Snapshots_keep_the_numbers_after_the_metric_is_gone()
    {
        using var org = await OrgAsync();
        using var created = await org.Admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "sample", name = "Sample", spaces = new { general = true, projectIds = new[] { org.ProjectId } },
        });
        var source = await created.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
        var metric = await MetricAsync(org.Commenter, org, source.Id, "Visits", new { series = "visits,orders" });

        using var taken = await org.Commenter.PostJsonAsync($"/api/metrics/{metric.Id}/snapshots", new { range = "24h" });
        var snapshot = await taken.ReadAsync<SnapshotDto>(HttpStatusCode.Created);
        Assert.Equal(["time", "visits", "orders"], snapshot.Result.Columns.Select(c => c.Name));
        Assert.True(snapshot.Result.Rows.Count > 200);

        await org.Commenter.DeleteAsync(new Uri($"/api/metrics/{metric.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NoContent);
        using var again = await org.Viewer.GetAsync(new Uri($"/api/metric-snapshots/{snapshot.Id}", UriKind.Relative));
        var kept = await again.ReadAsync<SnapshotDto>();
        Assert.Equal(("Visits", null, snapshot.Result.Rows.Count), (kept.Name, kept.MetricId, kept.Result.Rows.Count));

        using var other = await OrgAsync();
        await other.Commenter.GetAsync(new Uri($"/api/metric-snapshots/{snapshot.Id}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
    }

    private static async Task<DataSourceDto> SampleAsync(Org org)
    {
        using var created = await org.Admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "sample", name = "Sample", spaces = new { general = true, projectIds = new[] { org.ProjectId } },
        });
        return await created.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Charts_can_mark_github_releases_from_a_source_shared_with_their_space()
    {
        using var org = await OrgAsync();
        var sample = await SampleAsync(org);
        var api = $"https://gh-{Guid.NewGuid():N}.example/api/v3";
        var recent = DateTime.UtcNow.AddHours(-2).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        factory.Outbound.Responders[api + "/repos/acme/shop/releases"] = (request, _) =>
        {
            Assert.Equal("Bearer gh-token", request.Headers.Authorization?.ToString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""
                    [{"name":"v2.3","tag_name":"v2.3","published_at":"{{recent}}","html_url":"https://github.com/acme/shop/releases/v2.3","draft":false},
                     {"name":"Next","published_at":null,"draft":true},
                     {"tag_name":"v1.0","published_at":"2020-01-01T00:00:00Z","draft":false}]
                    """, Encoding.UTF8, "application/json"),
            };
        };
        DataSourceDto github;
        using (var created = await org.Admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "github", name = "Shop repo", settings = new { url = api }, secrets = new { token = "gh-token" },
            spaces = new { general = false, projectIds = new[] { org.ProjectId } },
        }))
        {
            github = await created.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
        }

        var view = new { kind = "line", markers = new { dataSourceId = github.Id, query = new { repo = "acme/shop", events = "releases" } } };
        using var made = await org.Commenter.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new
        {
            projectId = org.ProjectId, dataSourceId = sample.Id, name = "Visits", query = new { series = "visits" }, view,
        });
        var metric = await made.ReadAsync<MetricDto>(HttpStatusCode.Created);

        using (var answer = await org.Viewer.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { range = "24h" }))
        {
            var marked = await answer.ReadAsync<MarkedResultDto>();
            var mark = Assert.Single(marked.Markers); // the draft isn't out, and v1.0 is before the range
            Assert.Equal(("v2.3", "https://github.com/acme/shop/releases/v2.3"), (mark.Label, mark.Url));
        }

        // Not shared with the space any more: the chart still draws, without marks.
        await org.Admin.PutJsonAsync($"/api/orgs/{org.Id}/data-sources/{github.Id}/spaces", new { general = true, projectIds = Array.Empty<Guid>() })
            .ExpectAsync(HttpStatusCode.OK);
        using var unmarked = await org.Viewer.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { range = "6h" });
        Assert.Empty((await unmarked.ReadAsync<MarkedResultDto>()).Markers);
    }

    [Fact]
    public void Github_events_become_marks()
    {
        using var json = JsonDocument.Parse("""[{"environment":"production","ref":"main","created_at":"2026-12-13T10:00:00Z"},{"tag_name":"v3","published_at":"2026-12-12T09:00:00Z"}]""");
        var deploy = GitHubAdapter.ToEvent(json.RootElement[0], deployment: true)!;
        Assert.Equal(("production main", new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()), (deploy.Label, deploy.Time));
        Assert.Equal("v3", GitHubAdapter.ToEvent(json.RootElement[1], deployment: false)!.Label);
        Assert.Null(GitHubAdapter.BaseUri("https://gh.example/api/v3?x=1"));
    }

    [Fact]
    public async Task Frozen_charts_reach_guests_and_other_organisations_only_through_a_doc_that_shows_them()
    {
        using var org = await OrgAsync();
        var sample = await SampleAsync(org);
        var metric = await MetricAsync(org.Commenter, org, sample.Id, "Visits", new { series = "visits" });
        using var taken = await org.Commenter.PostJsonAsync($"/api/metrics/{metric.Id}/snapshots", new { range = "24h" });
        var snapshot = await taken.ReadAsync<SnapshotDto>(HttpStatusCode.Created);

        // One in General, which a product doc mustn't hand out.
        using var general = await org.Commenter.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new
        {
            dataSourceId = sample.Id, name = "Orders", query = new { series = "orders" },
        });
        var generalMetric = await general.ReadAsync<MetricDto>(HttpStatusCode.Created);
        using var takenGeneral = await org.Commenter.PostJsonAsync($"/api/metrics/{generalMetric.Id}/snapshots", new { range = "24h" });
        var generalSnapshot = await takenGeneral.ReadAsync<SnapshotDto>(HttpStatusCode.Created);

        using var created = await org.Admin.PostJsonAsync($"/api/orgs/{org.Id}/docs", new { title = "Weekly", projectId = org.ProjectId });
        var docId = (await created.ReadAsync<DocSummaryDto>(HttpStatusCode.Created)).Id;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var text = scope.ServiceProvider.GetRequiredService<DocText>();
            var markdown = $"Visits ![[snapshot:{snapshot.Id}]] and ![[snapshot:{generalSnapshot.Id}]], live ![[metric:Visits@7d]]";
            await text.EditAsync(docId, (await scope.ServiceProvider.GetRequiredService<PinmeldDbContext>().Docs.SingleAsync(d => d.Id == docId)).CreatedByUserId,
                _ => [new TextEdit(0, 0, markdown)], CancellationToken.None);
        }

        using (var shared = await org.Admin.PostJsonAsync("/api/shares", new { kind = "doc", docId }))
        {
            var share = await shared.ReadAsync<ShareDto>(HttpStatusCode.Created);
            using var guest = factory.CreateClient(new() { AllowAutoRedirect = false, HandleCookies = false });
            using var response = await guest.GetAsync(new Uri($"/api/public/shares/{SharingTests.TokenOf(share)}", UriKind.Relative));
            var doc = await response.ReadAsync<PublicDocSnapshotsDto>();
            Assert.Equal(snapshot.Id, Assert.Single(doc.Doc.Snapshots).Id);
        }

        // Someone in another organisation the doc is shared with sees the snapshot only by way of the doc.
        using var other = await OrgAsync();
        var url = $"/api/metric-snapshots/{snapshot.Id}";
        await other.Commenter.GetAsync(new Uri(url, UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await other.Commenter.GetAsync(new Uri($"{url}?docId={docId}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await org.Admin.PutJsonAsync($"/api/docs/{docId}/organizations/{other.Id}", new { canEdit = false }).ExpectAsync(HttpStatusCode.NoContent);
        using (var seen = await other.Commenter.GetAsync(new Uri($"{url}?docId={docId}", UriKind.Relative)))
        {
            Assert.Equal("Visits", (await seen.ReadAsync<SnapshotDto>()).Name);
        }

        await other.Commenter.GetAsync(new Uri($"/api/metric-snapshots/{generalSnapshot.Id}?docId={docId}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);
        await other.Commenter.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { range = "24h" }).ExpectAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public void Named_ranges_end_on_a_step_so_answers_can_be_shared()
    {
        var now = new DateTime(2026, 12, 13, 10, 7, 41, DateTimeKind.Utc);
        var range = TimeRange.Last("24h", now)!;
        Assert.Equal(TimeSpan.FromMinutes(5), range.Step);
        Assert.Equal(new DateTime(2026, 12, 13, 10, 5, 0, DateTimeKind.Utc), range.To);
        Assert.Equal(range.To.AddHours(-24), range.From);
        Assert.Equal(TimeSpan.FromHours(12), TimeRange.Last("90d", now)!.Step);
        Assert.Null(TimeRange.Last("1m", now));
        Assert.Null(TimeRange.Last("5y", now));
        Assert.Null(TimeRange.Last("7x", now));
    }

    [Fact]
    public void Prometheus_series_are_named_by_the_legend_or_their_labels()
    {
        using var json = JsonDocument.Parse(Matrix);
        var data = json.RootElement.GetProperty("data");
        Assert.Equal(["time", """http_requests{job="api"}""", """http_requests{job="web"}"""], PrometheusAdapter.ToTable(data, null).Columns.Select(c => c.Name));
        Assert.Equal(["time", "rps", "rps (2)"], PrometheusAdapter.ToTable(data, "rps").Columns.Select(c => c.Name));
        Assert.Null(PrometheusAdapter.BaseUri("https://user:pw@prom.example"));
        Assert.Equal("https://prom.example/sub/", PrometheusAdapter.BaseUri("https://prom.example/sub")!.ToString());
    }
}

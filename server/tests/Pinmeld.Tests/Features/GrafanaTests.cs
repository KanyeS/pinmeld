using System.Net;
using System.Text;
using System.Text.Json;
using Pinmeld.Api.Features.DataSources;
using Pinmeld.Api.Features.DataSources.Adapters;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Infrastructure.Persistence;
using Pinmeld.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YDotNet.Document.Cells;

namespace Pinmeld.Tests.Features;

public sealed record GrafanaDashboardDto(string Uid, string Title, string? Folder);

public sealed record ImportGrafanaDto(Guid BoardId, string Title, string Folder, int Charts, List<string> Skipped);

public sealed record MetricViewDto(Guid Id, string Name, JsonElement Query, JsonElement View, string DefaultRange);

/// <summary>Grafana as a data source: querying through it, and importing its dashboards as boards of charts.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class GrafanaTests(PinmeldApiFactory factory)
{
    private static readonly List<GrafanaDataSource> Sources =
    [
        new("prom-uid", "Prometheus", "prometheus", true),
        new("loki-uid", "Logs", "loki", false),
        new("pg-uid", "Shop DB", "grafana-postgresql-datasource", false),
    ];

    private const string Dashboard = """
        {
          "title": "Shop / overview",
          "time": {"from": "now-6h", "to": "now"},
          "templating": {"list": [
            {"name": "ds", "type": "datasource", "query": "prometheus", "current": {"value": "prom-uid"}},
            {"name": "job", "type": "query", "current": {"value": ["api", "web.v2"]}},
            {"name": "env", "type": "custom", "current": {"value": "$__all"}, "allValue": "prod|staging"}
          ]},
          "panels": [
            {"id": 1, "type": "timeseries", "title": "Requests", "description": "Per job.", "gridPos": {"x": 0, "y": 0, "w": 12, "h": 8},
             "datasource": {"type": "prometheus", "uid": "$ds"},
             "fieldConfig": {"defaults": {"unit": "reqps", "custom": {"fillOpacity": 20}}},
             "targets": [
               {"refId": "A", "expr": "sum by (job) (rate(http_requests_total{job=~\"$job\", env=~\"${env}\"}[$__rate_interval]))", "legendFormat": "{{job}}"},
               {"refId": "B", "expr": "up", "hide": true}
             ]},
            {"id": 2, "type": "stat", "title": "Orders", "gridPos": {"x": 12, "y": 0, "w": 6, "h": 4},
             "datasource": {"type": "grafana-postgresql-datasource", "uid": "pg-uid"},
             "targets": [{"refId": "A", "rawSql": "select count(*) from orders", "format": "table"}]},
            {"id": 3, "type": "heatmap", "title": "Latency spread", "gridPos": {"x": 18, "y": 0, "w": 6, "h": 8}, "targets": [{"expr": "x"}]},
            {"id": 4, "type": "row", "title": "More", "collapsed": true, "gridPos": {"x": 0, "y": 8, "w": 24, "h": 1}, "panels": [
              {"id": 5, "type": "timeseries", "title": "Errors", "gridPos": {"x": 0, "y": 9, "w": 24, "h": 6},
               "datasource": {"type": "prometheus", "uid": "${DS_PROMETHEUS}"},
               "fieldConfig": {"defaults": {"custom": {"drawStyle": "bars"}}},
               "targets": [{"refId": "A", "expr": "sum(rate(errors_total[5m]))"}]}
            ]},
            {"id": 6, "type": "text", "title": "Read me", "gridPos": {"x": 0, "y": 9, "w": 8, "h": 3}, "options": {"content": "Ask **#shop** first."}},
            {"id": 7, "type": "timeseries", "title": "Mixed", "gridPos": {"x": 8, "y": 9, "w": 16, "h": 3},
             "datasource": {"uid": "-- Mixed --"},
             "targets": [{"refId": "A", "datasource": {"uid": "loki-uid"}, "expr": "count_over_time({app=\"shop\"}[1m])"}, {"refId": "B", "expr": "up"}]},
            {"id": 8, "type": "timeseries", "title": "Gone", "gridPos": {"x": 0, "y": 12, "w": 8, "h": 3},
             "datasource": {"uid": "deleted-uid"}, "targets": [{"expr": "up"}]}
          ]
        }
        """;

    [Fact]
    public void Dashboards_become_charts_where_their_panels_were_with_variables_filled_in()
    {
        using var json = JsonDocument.Parse(Dashboard);
        var imported = GrafanaImport.Convert(json.RootElement, Sources);

        Assert.Equal("Shop / overview", imported.Title);
        Assert.Equal("6h", imported.Range);
        Assert.Equal(["job = api, web.v2", "env = All"], imported.Variables);
        Assert.Equal(["Requests", "Orders", "Errors", "Read me", "Mixed"], imported.Panels.Select(p => p.Title));
        Assert.Equal(2, imported.Skipped.Count);
        Assert.Contains(imported.Skipped, s => s.StartsWith("Latency spread: Pinmeld can't draw a heatmap", StringComparison.Ordinal));
        Assert.Contains(imported.Skipped, s => s.StartsWith("Gone: its data source", StringComparison.Ordinal));

        var requests = imported.Panels[0];
        Assert.Equal(("area", "req/s", "Per job."), (requests.Chart, requests.Unit, requests.Description));
        Assert.Equal((40d, 40d, 588d, 308d), (requests.X, requests.Y, requests.W, requests.H));
        var target = Assert.Single(requests.Query!["queries"]!.AsArray())!; // the hidden one is left out
        Assert.Equal("sum by (job) (rate(http_requests_total{job=~\"(api|web\\.v2)\", env=~\"prod|staging\"}[$__rate_interval]))", target["expr"]!.GetValue<string>());
        Assert.Equal("{{job}}", target["legendFormat"]!.GetValue<string>());
        Assert.Equal(("prom-uid", "prometheus"), (target["datasource"]!["uid"]!.GetValue<string>(), target["datasource"]!["type"]!.GetValue<string>()));

        Assert.Equal("stat", imported.Panels[1].Chart);
        Assert.Equal("pg-uid", imported.Panels[1].Query!["queries"]![0]!["datasource"]!["uid"]!.GetValue<string>());

        // The collapsed row's panel sits where it would open; what was below the row moves down by its height.
        var errors = imported.Panels[2];
        Assert.Equal(("bar", 40 + (9 * 40d)), (errors.Chart, errors.Y));
        Assert.Equal("prom-uid", errors.Query!["queries"]![0]!["datasource"]!["uid"]!.GetValue<string>());
        Assert.Equal(40 + ((9 + 6) * 40d), imported.Panels[3].Y);
        Assert.Equal("Read me\n\nAsk **#shop** first.", imported.Panels[3].Text);
        Assert.Null(imported.Panels[3].Query);

        var mixed = imported.Panels[4].Query!["queries"]!.AsArray();
        Assert.Equal(["loki-uid", "prom-uid"], mixed.Select(q => q!["datasource"]!["uid"]!.GetValue<string>()));
    }

    [Fact]
    public void Variables_are_filled_in_every_way_grafana_writes_them_but_its_own_are_left()
    {
        var values = new Dictionary<string, string> { ["job"] = "api", ["n"] = "5" };
        Assert.Equal("a{job=\"api\"} api api [$__interval] $missing 5m", GrafanaImport.Interpolate("a{job=\"$job\"} ${job} [[job]] [$__interval] $missing ${n:raw}m", values));
    }

    [Fact]
    public void Grafana_frames_become_one_table()
    {
        using var answer = JsonDocument.Parse("""
            {"results":{
              "A":{"status":200,"frames":[
                {"schema":{"fields":[{"name":"Time","type":"time"},{"name":"Value","type":"number","labels":{"job":"api"},"config":{"displayNameFromDS":"api"}}]},
                 "data":{"values":[[1000,2000],[1.5,null]]}},
                {"schema":{"fields":[{"name":"Time","type":"time"},{"name":"up","type":"number","labels":{"__name__":"up","job":"web"}}]},
                 "data":{"values":[[2000],[1]]}}
              ]},
              "B":{"status":200,"frames":[{"schema":{"name":"total","fields":[{"name":"time","type":"time"},{"name":"Value","type":"number"}]},"data":{"values":[[1000],[7]]}}]}
            }}
            """);
        var table = GrafanaAdapter.ToTable(answer.RootElement, ["A", "B"]);

        Assert.Equal(["time", "api", "up{job=\"web\"}", "total"], table.Columns.Select(c => c.Name));
        Assert.Equal(2, table.Rows.Count);
        Assert.Equal([1000L, 1.5, null, 7.0], table.Rows[0]);
        Assert.Equal([2000L, null, 1.0, null], table.Rows[1]);

        using var rows = JsonDocument.Parse("""
            {"results":{"A":{"frames":[{"schema":{"fields":[{"name":"name","type":"string"},{"name":"count","type":"number"}]},"data":{"values":[["shoes","hats"],[3,4]]}}]}}}
            """);
        var plain = GrafanaAdapter.ToTable(rows.RootElement, ["A"]);
        Assert.Equal([ColumnType.Text, ColumnType.Number], plain.Columns.Select(c => c.Type));
        Assert.Equal(["hats", 4.0], plain.Rows[1]);

        using var failed = JsonDocument.Parse("""{"results":{"A":{"error":"parse error","status":400,"frames":[{"schema":{"fields":[]},"data":{"values":[]}}]}}}""");
        Assert.Equal("Grafana: parse error", Assert.Throws<DataSourceException>(() => GrafanaAdapter.ToTable(failed.RootElement, ["A"])).Message);
        Assert.Equal("Grafana: parse error", GrafanaAdapter.ErrorMessage(failed.RootElement));
    }

    /// <summary>A Grafana at a fresh address, with the dashboard above and the data sources it uses.</summary>
    private string Grafana()
    {
        var url = $"https://grafana-{Guid.NewGuid():N}.example";
        HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        factory.Outbound.Responders[url + "/api/search"] = (_, _) => Json("""[{"uid":"shop","title":"Shop / overview","folderTitle":"Teams","url":"/d/shop/shop-overview"}]""");
        factory.Outbound.Responders[url + "/api/frontend/settings"] = (_, _) => Json("""
            {"datasources":{
              "Prometheus":{"uid":"prom-uid","name":"Prometheus","type":"prometheus","isDefault":true},
              "Logs":{"uid":"loki-uid","name":"Logs","type":"loki"},
              "Shop DB":{"uid":"pg-uid","name":"Shop DB","type":"grafana-postgresql-datasource"},
              "-- Mixed --":{"uid":"-- Mixed --","name":"-- Mixed --","type":"datasource"}
            }}
            """);
        factory.Outbound.Responders[url + "/api/dashboards/uid/shop"] = (_, _) => Json($$"""{"meta":{"url":"/d/shop/shop-overview"},"dashboard":{{Dashboard}}}""");
        factory.Outbound.Responders[url + "/api/ds/query"] = (_, _) => Json("""
            {"results":{"A":{"frames":[{"schema":{"fields":[{"name":"Time","type":"time"},{"name":"Value","type":"number","config":{"displayNameFromDS":"api"}}]},"data":{"values":[[1700000000000],[4]]}}]}}}
            """);
        return url;
    }

    private static async Task<(HttpClient Admin, Guid OrgId, Guid ProjectId, HttpClient Commenter, Guid SourceId)> SetUpAsync(PinmeldApiFactory factory, string url)
    {
        var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var project = await Scenario.CreateProjectAsync(admin, org.Id);
        var (commenter, _) = await Scenario.AddProjectMemberAsync(factory, admin, org.Id, "Commenter");
        using var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new
        {
            kind = "grafana", name = "Grafana", settings = new { url }, secrets = new { token = "glsa_token" },
            spaces = new { general = false, projectIds = new[] { project.Id } },
        });
        var source = await created.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
        return (admin, org.Id, project.Id, commenter, source.Id);
    }

    [Fact]
    public async Task People_import_a_dashboard_as_a_board_and_its_charts_ask_grafana()
    {
        var url = Grafana();
        var (admin, orgId, projectId, commenter, sourceId) = await SetUpAsync(factory, url);
        using var _ = admin;
        using var __ = commenter;

        using (var test = await admin.PostAsync(new Uri($"/api/orgs/{orgId}/data-sources/{sourceId}/test", UriKind.Relative), null))
        {
            Assert.True((await test.ReadAsync<TestResultDto>()).Ok);
        }

        using (var list = await commenter.GetAsync(new Uri($"/api/orgs/{orgId}/data-sources/{sourceId}/dashboards?projectId={projectId}&search=shop", UriKind.Relative)))
        {
            var dashboards = await list.ReadAsync<List<GrafanaDashboardDto>>();
            Assert.Equal(new GrafanaDashboardDto("shop", "Shop / overview", "Teams"), Assert.Single(dashboards));
        }

        Assert.Contains("query=shop", Assert.Single(factory.Outbound.To(url + "/api/search?type=dash-db")).Request.RequestUri!.Query, StringComparison.Ordinal);

        // A Commenter imports it: the SQL panel needs an organisation Admin, so it's left out (and said so).
        using var imported = await commenter.PostJsonAsync($"/api/orgs/{orgId}/data-sources/{sourceId}/dashboards/shop/import", new { projectId, folder = "Dashboards" });
        var result = await imported.ReadAsync<ImportGrafanaDto>(HttpStatusCode.Created);
        Assert.Equal(("Shop - overview", "Dashboards", 3), (result.Title, result.Folder, result.Charts));
        Assert.Contains(result.Skipped, s => s.StartsWith("Orders: its data source takes queries only organisation Admins write", StringComparison.Ordinal));

        using var metricsResponse = await commenter.GetAsync(new Uri($"/api/orgs/{orgId}/metrics?projectId={projectId}", UriKind.Relative));
        var metrics = await metricsResponse.ReadAsync<List<MetricViewDto>>();
        Assert.Equal(["Shop / overview: Errors", "Shop / overview: Mixed", "Shop / overview: Requests"], metrics.Select(m => m.Name));
        var requests = metrics.Single(m => m.Name.EndsWith("Requests", StringComparison.Ordinal));
        Assert.Equal("6h", requests.DefaultRange);
        Assert.Equal("area", requests.View.GetProperty("chart").GetString());
        Assert.Equal("req/s", requests.View.GetProperty("unit").GetString());

        // The board: a chart card for each, the text panel as a note, and where it came from.
        var cards = await CardsAsync(result.BoardId);
        Assert.Equal(3, cards.Count(c => c.Type == "chart"));
        Assert.Contains(cards, c => c.Type == "chart" && c.Fields.GetValueOrDefault("metricId") == requests.Id.ToString() && c.X == 40 && c.W == 588);
        Assert.Contains(cards, c => c.Type == "note" && c.Text == "Read me\n\nAsk **#shop** first.");
        var about = Assert.Single(cards, c => c.Type == "note" && c.Text!.StartsWith("Imported from the Grafana dashboard", StringComparison.Ordinal));
        Assert.Contains("job = api, web.v2", about.Text, StringComparison.Ordinal);
        Assert.Contains("- Latency spread: Pinmeld can't draw a heatmap panel", about.Text, StringComparison.Ordinal);
        Assert.Contains(cards, c => c.Type == "link" && c.Fields.GetValueOrDefault("url") == url + "/d/shop/shop-overview");

        // A chart asks Grafana with the token, the panel's query, and the range's spacing.
        using (var query = await commenter.PostJsonAsync($"/api/metrics/{requests.Id}/query", new { from = "2023-11-14T22:13:20Z", to = "2023-11-14T23:13:20Z" }))
        {
            var table = await query.ReadAsync<QueryResultDto>();
            Assert.Equal(["time", "api"], table.Columns.Select(c => c.Name));
        }

        var (sent, body) = Assert.Single(factory.Outbound.To(url + "/api/ds/query"));
        Assert.Equal("Bearer glsa_token", sent.Headers.Authorization?.ToString());
        using var sentJson = JsonDocument.Parse(body);
        Assert.Equal("1700000000000", sentJson.RootElement.GetProperty("from").GetString());
        var sentQuery = Assert.Single(sentJson.RootElement.GetProperty("queries").EnumerateArray());
        Assert.Equal(15000, sentQuery.GetProperty("intervalMs").GetInt64());
        Assert.StartsWith("sum by (job)", sentQuery.GetProperty("expr").GetString(), StringComparison.Ordinal);

        // The Commenter can't write SQL through Grafana either; the Admin can, and imports every panel.
        var sql = new { queries = new[] { new { refId = "A", datasource = new { uid = "pg-uid" }, rawSql = "select 1" } } };
        await commenter.PostJsonAsync($"/api/orgs/{orgId}/metrics/preview", new { projectId, dataSourceId = sourceId, query = sql, range = "1h" }).ExpectAsync(HttpStatusCode.Forbidden);
        await commenter.PostJsonAsync($"/api/orgs/{orgId}/metrics", new { projectId, dataSourceId = sourceId, name = "Raw", query = sql }).ExpectAsync(HttpStatusCode.Forbidden);
        using var again = await admin.PostJsonAsync($"/api/orgs/{orgId}/data-sources/{sourceId}/dashboards/shop/import", new { projectId, folder = "Dashboards" });
        var second = await again.ReadAsync<ImportGrafanaDto>(HttpStatusCode.Created);
        Assert.Equal(("Shop - overview (2)", 4), (second.Title, second.Charts));
        using var named = await admin.GetAsync(new Uri($"/api/orgs/{orgId}/metrics?projectId={projectId}", UriKind.Relative));
        Assert.Contains("Shop / overview: Requests (2)", (await named.ReadAsync<List<MetricViewDto>>()).Select(m => m.Name));
    }

    [Fact]
    public async Task Only_grafana_sources_shared_with_the_space_import()
    {
        var url = Grafana();
        var (admin, orgId, projectId, commenter, sourceId) = await SetUpAsync(factory, url);
        using var _ = admin;
        using var __ = commenter;

        await commenter.PostJsonAsync($"/api/orgs/{orgId}/data-sources/{sourceId}/dashboards/shop/import", new { projectId = (Guid?)null })
            .ExpectAsync(HttpStatusCode.NotFound); // not shared with General
        using var prometheus = await admin.PostJsonAsync($"/api/orgs/{orgId}/data-sources", new
        {
            kind = "prometheus", name = "Prom", settings = new { url = "https://prom.example" }, secrets = new { },
            spaces = new { general = false, projectIds = new[] { projectId } },
        });
        var prom = await prometheus.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
        await commenter.GetAsync(new Uri($"/api/orgs/{orgId}/data-sources/{prom.Id}/dashboards?projectId={projectId}", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        var elsewhere = await Scenario.CreateOrganizationAsync(admin);
        var (outsider, _) = await Scenario.AddMemberAsync(factory, admin, elsewhere.Id, "Commenter");
        using var ___ = outsider;
        await outsider.PostJsonAsync($"/api/orgs/{orgId}/data-sources/{sourceId}/dashboards/shop/import", new { projectId }).ExpectAsync(HttpStatusCode.NotFound);
    }

    private sealed record Card(string Type, double X, double W, string? Text, Dictionary<string, string> Fields);

    private async Task<List<Card>> CardsAsync(Guid boardId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        var state = await db.Docs.Where(d => d.Id == boardId).Select(d => d.State).SingleAsync();
        using var ydoc = DocText.Load(state, []);
        var map = ydoc.Map("cards");
        using var read = ydoc.ReadTransaction();
        var cards = new List<Card>();
        foreach (var (_, value) in map.Iterate(read))
        {
            var card = value.Map;
            var fields = new Dictionary<string, string>();
            string? text = null;
            foreach (var (key, field) in card.Iterate(read))
            {
                if (field.Tag == OutputTag.String)
                {
                    fields[key] = field.String;
                }
                else if (field.Tag == OutputTag.Text)
                {
                    text = field.Text.String(read);
                }
            }

            var x = card.Get(read, "x")!.Double;
            var w = card.Get(read, "w")!.Double;
            cards.Add(new Card(fields["type"], x, w, text, fields));
        }

        return cards;
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Features;

/// <summary>A server serving its own metrics for Prometheus, on a port of its own.</summary>
public sealed class MetricsServerFactory : PinmeldApiFactory
{
    public int MetricsPort { get; } = FreePort();

    protected override IReadOnlyDictionary<string, string> ExtraSettings => new Dictionary<string, string>
    {
        ["Pinmeld:Metrics:Prometheus"] = "true",
        ["Pinmeld:Metrics:Host"] = "*", // as the compose files set it
        ["Pinmeld:Metrics:Port"] = MetricsPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

/// <summary>Pinmeld watching itself: its metrics for a Prometheus, and that Prometheus as a data source.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class MonitoringTests(PinmeldApiFactory factory)
{
    [Fact]
    public async Task Metrics_are_served_on_their_own_port_with_pinmelds_own_numbers()
    {
        await using var server = new MetricsServerFactory();
        using var admin = await server.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        using (var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", new { kind = "sample", name = "Sample", spaces = new { general = true, projectIds = Array.Empty<Guid>() } }))
        {
            var source = await created.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
            using var made = await admin.PostJsonAsync($"/api/orgs/{org.Id}/metrics", new { dataSourceId = source.Id, name = "Visits", query = new { series = "visits" } });
            var metric = await made.ReadAsync<MetricDto>(HttpStatusCode.Created);
            await admin.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { range = "24h" }).ExpectAsync(HttpStatusCode.OK);
            await admin.PostJsonAsync($"/api/metrics/{metric.Id}/query", new { range = "24h" }).ExpectAsync(HttpStatusCode.OK);
        }

        // Not on the public port.
        await admin.GetAsync(new Uri("/metrics", UriKind.Relative)).ExpectAsync(HttpStatusCode.NotFound);

        using var scraper = new HttpClient();
        var text = "";
        for (var attempt = 0; attempt < 20 && !text.Contains("pinmeld_data_sources_queries", StringComparison.Ordinal); attempt++)
        {
            await Task.Delay(attempt == 0 ? 0 : 250);
            // By address, not "localhost": every interface is listening.
            text = await scraper.GetStringAsync(new Uri($"http://127.0.0.1:{server.MetricsPort}/metrics"));
        }

        Assert.Contains("pinmeld_docs_connections", text, StringComparison.Ordinal);
        Assert.Contains("pinmeld_presence_connections", text, StringComparison.Ordinal);
        Assert.Contains("""pinmeld_data_sources_queries_total{otel_scope_name="Pinmeld",kind="sample",outcome="ok"} 1""", text, StringComparison.Ordinal);
        Assert.Contains("""pinmeld_data_sources_queries_total{otel_scope_name="Pinmeld",kind="sample",outcome="cached"} 1""", text, StringComparison.Ordinal);
        Assert.Contains("""pinmeld_data_sources_query_duration_seconds_bucket{otel_scope_name="Pinmeld",kind="sample",le="0.25"} 1""", text, StringComparison.Ordinal);
        Assert.Contains("http_server_request_duration_seconds", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_instance_administrators_connect_the_servers_own_prometheus()
    {
        using var admin = await factory.SignInAsAdminAsync();
        var org = await Scenario.CreateOrganizationAsync(admin);
        var (orgAdmin, _) = await Scenario.AddMemberAsync(factory, admin, org.Id, "Admin");
        using var _ = orgAdmin;

        var body = new
        {
            kind = "prometheus", name = "This server", settings = new { url = PinmeldApiFactory.SelfPrometheusUrl + "/" },
            spaces = new { general = true, projectIds = Array.Empty<Guid>() },
        };
        await orgAdmin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", body).ExpectAsync(HttpStatusCode.Forbidden);
        using (var kinds = await orgAdmin.GetAsync(new Uri($"/api/orgs/{org.Id}/data-sources/kinds", UriKind.Relative)))
        {
            Assert.DoesNotContain("prometheus.internal", await kinds.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        using (var kinds = await admin.GetAsync(new Uri($"/api/orgs/{org.Id}/data-sources/kinds", UriKind.Relative)))
        {
            Assert.Contains($"\"thisServerUrl\":\"{PinmeldApiFactory.SelfPrometheusUrl}\"", await kinds.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }

        factory.Outbound.Responders[PinmeldApiFactory.SelfPrometheusUrl + "/api/v1/"] = (_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"status":"success","data":{"resultType":"scalar","result":[1700000000,"1"]}}""", Encoding.UTF8, "application/json"),
        };
        using var created = await admin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources", body);
        var source = await created.ReadAsync<DataSourceDto>(HttpStatusCode.Created);
        using (var tested = await orgAdmin.PostJsonAsync($"/api/orgs/{org.Id}/data-sources/{source.Id}/test", new { }))
        {
            Assert.True((await tested.ReadAsync<TestResultDto>()).Ok);
        }

        // The organisation's Admin can rename it and share it, but not point it somewhere else and back.
        await orgAdmin.PatchJsonAsync($"/api/orgs/{org.Id}/data-sources/{source.Id}", new { name = "Pinmeld itself" }).ExpectAsync(HttpStatusCode.OK);
        await orgAdmin.PatchJsonAsync($"/api/orgs/{org.Id}/data-sources/{source.Id}", new { settings = new { url = PinmeldApiFactory.SelfPrometheusUrl } })
            .ExpectAsync(HttpStatusCode.Forbidden);
    }
}

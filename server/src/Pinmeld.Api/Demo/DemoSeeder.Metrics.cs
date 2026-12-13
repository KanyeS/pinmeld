using System.Text.Json;
using Pinmeld.Api.Features.DataSources;
using Pinmeld.Api.Features.DataSources.Adapters;
using Pinmeld.Api.Features.Docs;
using Pinmeld.Domain.DataSources;
using Pinmeld.Domain.Docs;
using YDotNet.Document.Cells;

namespace Pinmeld.Api.Demo;

/// <summary>
/// Charts in the demo: the built-in sample source (a made-up shop's traffic, orders, errors and page times, with its
/// releases marked), shared with both spaces; a few charts of it in the product; a dashboard board of them; and a report
/// doc showing two live and one frozen. Visitors can't connect real sources in the demo, so this is what they try.
/// </summary>
internal sealed partial class DemoSeeder
{
    public const string DashboardTitle = "Shop dashboard";
    public const string ReportTitle = "Weekly shop report";

    private void AddCharts(DateTime now)
    {
        var source = new DataSource
        {
            OrganizationId = DemoPolicy.OrganizationId, Kind = DataSourceKinds.Sample, Name = "Sample shop data", CreatedByUserId = Team, CreatedAt = now,
        };
        db.DataSources.Add(source);
        db.DataSourceShares.Add(new DataSourceShare { DataSourceId = source.Id, ProjectId = null });
        db.DataSourceShares.Add(new DataSourceShare { DataSourceId = source.Id, ProjectId = DemoPolicy.ProductId });

        Metric Chart(string name, string description, string series, string chart, string range = "7d", bool releases = false)
        {
            var metric = new Metric
            {
                OrganizationId = DemoPolicy.OrganizationId, ProjectId = DemoPolicy.ProductId, DataSourceId = source.Id, Name = name, Description = description,
                QueryJson = JsonSerializer.Serialize(releases ? (object)new { series, releases = true } : new { series }),
                ViewJson = JsonSerializer.Serialize(new { chart }), DefaultRange = range, CreatedByUserId = Team, CreatedAt = now, UpdatedAt = now,
            };
            db.Metrics.Add(metric);
            return metric;
        }

        var traffic = Chart("Shop traffic", "Visits and new accounts an hour, with releases marked.", "visits,signups", "area", releases: true);
        var orders = Chart("Orders", "Orders placed an hour.", "orders", "bar");
        var errors = Chart("Checkout errors", "Checkouts that failed, an hour.", "checkout_errors", "line", "24h", releases: true);
        var latency = Chart("Page time (p95)", "How long the slowest 5% of pages take to load.", "latency_p95", "stat", "24h");

        // A frozen chart for the report: last week's orders, as they were when the demo was built.
        var range = TimeRange.Last("7d", now)!;
        using var query = JsonDocument.Parse(orders.QueryJson);
        var result = new SampleAdapter().QueryAsync(null!, query.RootElement, range, CancellationToken.None).Result;
        var snapshot = new MetricSnapshot
        {
            OrganizationId = DemoPolicy.OrganizationId, ProjectId = DemoPolicy.ProductId, MetricId = orders.Id, Name = "Orders, last week", ViewJson = orders.ViewJson,
            From = range.From, To = range.To, TakenByUserId = Team, TakenAt = now,
            ResultJson = JsonSerializer.Serialize(MetricEndpoints.ToResponse(new QueryOutcome(result, range, now)), MetricEndpoints.Json),
        };
        db.MetricSnapshots.Add(snapshot);

        AddDoc(DemoPolicy.ProductId, "", ReportTitle, now, $"""
            # Weekly shop report

            Charts in a doc are live: they're drawn from the data source each time someone reads it. Type `![[metric:` to add
            one, and pick a chart by name. The ❄ **Freeze** button keeps a chart's numbers in the doc for good (people with
            a share link only ever see frozen ones).

            ## Traffic

            Visits dip every weekend; the dashed lines are releases.

            ![[metric:Shop traffic@7d]]

            ## Checkout

            ![[metric:Checkout errors@24h]]

            Last week's orders, frozen when this report was written:

            ![[snapshot:{snapshot.Id}]]

            See every chart together on the [[{DashboardTitle}]] board.

            #reports
            """, icon: "chart-line", color: "#0891b2");

        AddDashboard(now, [(traffic, 40, 40, 560, 300), (errors, 620, 40, 420, 300), (orders, 40, 360, 560, 280), (latency, 620, 360, 420, 280)]);
    }

    /// <summary>A board of chart cards, with a note on how to add one. Built as the browser would save it (boards/boardModel.ts).</summary>
    private void AddDashboard(DateTime now, (Metric Metric, double X, double Y, double W, double H)[] charts)
    {
        var board = AddDoc(DemoPolicy.ProductId, "", DashboardTitle, now, string.Join("\n", charts.Select(c => c.Metric.Name)), DocKinds.Board,
            icon: "layout-dashboard", color: "#0891b2");
        using var ydoc = DocText.Load(null, []);
        var cardsMap = ydoc.Map("cards");
        var meta = ydoc.Map("meta");
        byte[] empty;
        using (var read = ydoc.ReadTransaction())
        {
            empty = read.StateVectorV1();
        }

        using (var write = ydoc.WriteTransaction())
        {
            var z = 0d;
            foreach (var (metric, x, y, w, h) in charts)
            {
                cardsMap.Insert(write, Guid.NewGuid().ToString(), Input.Map(new Dictionary<string, Input>
                {
                    ["type"] = Input.String("chart"), ["metricId"] = Input.String(metric.Id.ToString()),
                    ["x"] = Input.Double(x), ["y"] = Input.Double(y), ["w"] = Input.Double(w), ["h"] = Input.Double(h), ["z"] = Input.Double(++z),
                }));
            }

            cardsMap.Insert(write, Guid.NewGuid().ToString(), Input.Map(new Dictionary<string, Input>
            {
                ["type"] = Input.String("note"), ["x"] = Input.Double(1060), ["y"] = Input.Double(40), ["w"] = Input.Double(240), ["h"] = Input.Double(170),
                ["z"] = Input.Double(++z), ["color"] = Input.String("#bbf7d0"),
                ["text"] = Input.Text("Every chart follows the board's time range (top right), unless its own is set. Add one with the chart button in the toolbar."),
            }));
            meta.Insert(write, "range", Input.String("7d"));
            write.Commit();
        }

        using var after = ydoc.ReadTransaction();
        board.State = after.StateDiffV1(empty);
    }
}

# Data sources and charts

Pinmeld can chart numbers from the tools a team already uses, live, on boards and in docs. An organisation Admin
connects each source once and chooses which doc spaces can chart it. People in those spaces then make charts from it:
a chart card on a board, `![[metric:Name]]` in a doc, or a frozen copy that never changes.

Pinmeld asks the source from the server, so passwords and tokens stay on the server and are never sent to browsers. It
keeps each answer for a short while (a minute for Prometheus and Grafana), so a board open on ten screens asks once. Guests
with a share link only ever see frozen charts.

## Connecting a source

Go to **Organisation → Data sources** (Admins only), pick the kind, and fill in its settings. **Test** checks that
Pinmeld can reach the source with them. Then tick the spaces that can chart it: General, and any products.

### Sources on a private network

By default the server only reaches public internet addresses, so a source can't be pointed at the server's own network.
Prometheus, Grafana and databases often sit on a private network, so an instance administrator can list the networks
sources may be on:

```bash
# deploy/.env
PINMELD_DATA_SOURCES_PRIVATE_NETWORKS=10.0.0.0/8,192.168.1.20
```

Use addresses and ranges, not host names. Only list networks whose services you're happy for any organisation Admin to
reach. The server's own Prometheus, from the monitoring profile, doesn't need listing: see [monitoring.md](monitoring.md).

## Kinds

### Prometheus

Works with Prometheus and anything that speaks its HTTP API, such as Thanos, Mimir or VictoriaMetrics.

- **Address**: where the API is, e.g. `https://prometheus.example.com`. Pinmeld asks `/api/v1/query_range` under it.
- **Bearer token**, or **username and password**, if it needs one.

Charts are PromQL. **Series names** works like Grafana's legend: `{{job}}` names each line by its `job` label.

### Grafana

Pinmeld asks Grafana's data sources through Grafana. That includes kinds Pinmeld has no connection for, such as Loki,
CloudWatch or Elasticsearch, and it uses the connections Grafana already has. Grafana dashboards can also be imported as
boards.

1. In Grafana, go to **Administration → Users and access → Service accounts → Add service account**. Give it the
   **Viewer** role, then **Add service account token**.
2. In Pinmeld, connect a **Grafana** source with Grafana's address and that token.

**Making a chart.** Pick one of Grafana's data sources. For Prometheus and Loki, write the query as you would in a
panel, including `$__rate_interval`. For any other kind, give the panel's queries as JSON: in Grafana, open the panel's
menu, then **Inspect → Query**.

**Importing a dashboard.** In the docs sidebar, choose **Add → Import**. Spaces with a Grafana source list its dashboards
under **Or a Grafana dashboard**. Picking one makes a board in that folder, where:

- each panel becomes a live chart card in the same place, asking Grafana as the panel did. Each chart is also saved in the
  space's charts, named `Dashboard: Panel`, so docs can embed it too;
- time series become line, area or bar charts; stat, gauge and bar gauge panels become a single number; table and pie
  chart panels become tables. Units come across;
- the dashboard's variables are fixed at the values it was saved with, and a note on the board lists them;
- text panels become notes;
- kinds Pinmeld can't draw (heatmaps, logs, traces, node graphs, maps…) and library panels are left out. The note on the
  board lists them, with a link back to the dashboard in Grafana.

Rows are dropped. A collapsed row's panels are laid out as if it were open. Dashboards saved in Grafana's newer layout
(schema v2) can't be imported yet; save them in the classic layout first.

**Who can query what.** A Grafana source can reach databases through Grafana. So, as with SQL sources, only organisation
Admins can save or preview a chart whose query goes to a Grafana data source that isn't read-only: anything other than
Prometheus, Loki, Graphite, Tempo, Jaeger, Zipkin, Elasticsearch, OpenSearch, CloudWatch, Google Cloud Monitoring, Azure
Monitor and Grafana's test data. When someone else imports a dashboard, those panels are left out and listed on the board.
The token's own Grafana permissions apply as well.

### GitHub releases and deploys

GitHub releases or deployments, drawn as marks on other charts so a dip can be matched to a release.

- **API address**: leave it empty for github.com. For GitHub Enterprise, use `https://your-host/api/v3`.
- **Token**: a fine-grained token that can read the repositories' contents and deployments. Public repositories'
  releases don't need one.

### Sample data

A made-up shop's traffic, orders, errors and page times, with no connection needed. It's what the public demo uses, and
it's handy for trying charts out.

## Limits

- Each query has 20 seconds and returns up to 10,000 rows and 50 series. Answers over 5 MB are refused.
- Each organisation can send 120 queries a minute to its sources. Answers that are already kept don't count.
  `Pinmeld__DataSources__QueriesPerMinute` changes this.
- `PINMELD_FEATURE_DATA_SOURCES=false` turns data sources and charts off for the whole server.

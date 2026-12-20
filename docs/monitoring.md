# Monitoring Pinmeld

Pinmeld can report its own metrics to Prometheus. The `monitoring` compose profile runs Prometheus and Grafana next to the server, with a ready-made **Pinmeld** dashboard. Once it's running, an instance administrator can also connect that Prometheus as a data source, so the server's health can go on a board like any other chart.

It's off by default and costs nothing until you turn it on.

## Turning it on

In `deploy/.env` (or `/opt/pinmeld/.env` on Lightsail):

```bash
PINMELD_METRICS=true
PINMELD_SELF_PROMETHEUS_URL=http://prometheus:9090
GRAFANA_ADMIN_PASSWORD=<something long>
# PINMELD_METRICS_RETENTION=15d   # how long Prometheus keeps data
```

Then start the stack with the profile:

```bash
docker compose --profile monitoring up -d
```

- **Prometheus** scrapes the server every 30 seconds and keeps the data on the `prometheus-data` volume.
- **Grafana** listens on `127.0.0.1:3000` only. Sign in as `admin` with `GRAFANA_ADMIN_PASSWORD`. Its home page is the Pinmeld dashboard, in the **Pinmeld** folder.

To reach Grafana from your own computer, use an SSH tunnel: `ssh -L 3000:localhost:3000 <your server>`, then open http://localhost:3000. To give it its own site instead, uncomment the `grafana.example.com` block in `Caddyfile.example` and set `GRAFANA_URL`.

### On Lightsail

The profile needs the **2 GB plan**: the 1 GB plan has only about 70 MB to spare (see [Watching memory](deploy-aws-lightsail.md#watching-memory)). Prometheus is capped at 192 MB and Grafana at 160 MB.

The compose file reads the configuration from `/opt/pinmeld/monitoring`, so download those files first:

```bash
cd /opt/pinmeld
base=https://raw.githubusercontent.com/<owner>/pinmeld/main/deploy/monitoring
for f in prometheus.yml grafana/provisioning/datasources/prometheus.yml \
         grafana/provisioning/dashboards/pinmeld.yml grafana/dashboards/pinmeld.json; do
  mkdir -p "monitoring/$(dirname "$f")"
  curl -fsSL "$base/$f" -o "monitoring/$f"
done
docker compose --profile monitoring up -d
```

## Where the metrics come from

With `PINMELD_METRICS=true` the server serves Prometheus metrics at `/metrics` on **port 9464**. That's a separate port from the app's, and compose doesn't publish it: only containers on the stack's own network, Prometheus included, can reach it. It's never served on the public port.

The server reports:

| Group | Metrics |
|---|---|
| Requests | `http_server_request_duration_seconds` (by route, method and status), `http_server_active_requests`, Kestrel connections and queued connections |
| Runtime | memory, GC heap per generation, GC pauses, CPU, thread pool, exceptions (`dotnet_*`) |
| Outbound calls | `http_client_request_duration_seconds`, by error type |
| Live sessions | `pinmeld_docs_connections` (open doc and board tabs), `pinmeld_presence_connections` |
| Data sources | `pinmeld_data_sources_queries_total` (by kind and outcome: ok, cached, error), `pinmeld_data_sources_query_duration_seconds` |
| Load shedding | `pinmeld_load_shedding_refused_total`, by reason, when the server turns requests away because it's busy |

The dashboard has a row for each: Overview, Requests, Runtime and Data sources. Edit it in Grafana if you like, but changes made there are lost when the file is updated. To keep your own version, save it as a copy.

### Sending to an existing Prometheus or OTLP collector

You don't have to use the profile. To scrape the server from your own Prometheus, put it on the same Docker network and scrape `server:9464`. To push metrics and traces to an OpenTelemetry collector instead, set `OTEL_EXPORTER_OTLP_ENDPOINT`; both can be on at once.

| Setting | Default | |
|---|---|---|
| `Pinmeld__Metrics__Prometheus` | `false` | Serve `/metrics` (`PINMELD_METRICS` in compose) |
| `Pinmeld__Metrics__Host` | `localhost` | Address to listen on; compose sets `*` so Prometheus can reach it |
| `Pinmeld__Metrics__Port` | `9464` | |

## Slow queries

The server logs a warning for each database query that takes 100 ms or more, whether or not metrics are on. To see them:

```bash
docker compose logs server | grep "Slow query"
```

Each line has the time (including reading the rows), the number of rows and the SQL, without the values people's data would be in. The same query is logged at most once a minute. A few during a backup or an update are normal; the same one again and again is worth [reporting](../CONTRIBUTING.md#queries).

To change the limit, set `Pinmeld__Logging__SlowQueryMs` in the server's environment (`0` turns it off).

## Charting the server inside Pinmeld

With `PINMELD_SELF_PROMETHEUS_URL` set, an instance administrator sees **Use this server's Prometheus** when adding a Prometheus source under **Organisation → Data sources**. It fills in a source called "This server". Share it with a project, and its charts can go on boards and in docs like any other metric, for example `rate(http_server_request_duration_seconds_count[5m])` for requests a second.

Only instance administrators can create a source with that address, because it reaches inside the server's own network. Other admins get a 403 if they try.

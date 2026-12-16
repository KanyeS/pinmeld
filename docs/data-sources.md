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

### Google Analytics and Search Console

One source covers both, with one Google service account.

1. In [Google Cloud](https://console.cloud.google.com/), pick or make a project and turn on the **Google Analytics Data
   API** and the **Google Search Console API** (APIs & Services → Library).
2. Go to **IAM & Admin → Service accounts → Create service account**. It needs no roles in the project. Open it, then
   **Keys → Add key → Create new key → JSON**, which downloads the key file.
3. Give its email (`…@….iam.gserviceaccount.com`) read access:
   - **Analytics:** Admin → Property access management → **+** → the email, with the Viewer role.
   - **Search Console:** Settings → Users and permissions → **Add user** → the email, with Restricted permission.
4. In Pinmeld, connect a **Google Analytics & Search Console** source with:
   - **GA4 property ID**: the number under Admin → Property details. Leave it empty for Search Console only;
   - **Search Console property** as Search Console names it: `sc-domain:example.com` for a domain property, or
     `https://www.example.com/` (with its slash) for an address prefix. Leave it empty for Analytics only;
   - the **service account key**: paste the whole JSON file.

**Test** signs in as the service account and reads each property. If Google refuses, the message names the email to
give access to.

**Making a chart.** Pick metrics from the property's own list, custom ones included (up to five). Then choose:

- **Over time**, one line per metric: a point a day, or an hour for ranges of up to three days;
- **Totals, biggest first**, a table: for example sessions by page, or Search Console clicks by query.

**By** breaks a chart down by a dimension, such as country, page or device. Over time that's one line per value, for the
biggest few, and only one metric. **Only where** filters by a dimension, for example pages starting `/blog`.

Google keeps each property to a few thousand requests a day, so Pinmeld keeps Google's answers for 15 minutes. Days are
in UTC. Search Console's numbers arrive two or three days late, one day at a time.

**On site maps.** When a Google source with a Search Console property is shared with a site map's space and covers its
site, each page's panel shows **Google search** for the last 28 days: clicks, impressions, click rate, average position,
and the searches people clicked it from.

### Power BI

Pinmeld reads a Power BI semantic model (dataset) with DAX, through the [executeQueries
API](https://learn.microsoft.com/rest/api/power-bi/datasets/execute-queries-in-group), signed in as a Microsoft Entra app.
It draws the numbers as its own charts; it doesn't embed reports.

1. In the [Entra admin centre](https://entra.microsoft.com/), go to **App registrations → New registration**. It needs
   no API permissions. Under **Certificates & secrets**, add a client secret and copy its value.
2. A Fabric (Power BI) administrator opens **Admin portal → Tenant settings** and turns on, for a security group the app
   is in, or the whole organisation:
   - **Service principals can call Fabric public APIs** (in Developer settings);
   - **Semantic model Execute Queries REST API** (in Integration settings).
3. In the workspace, **Manage access → Add people or groups**: add the app as a **Member** or **Contributor**, or give it
   **Build** permission on the semantic model.
4. In Pinmeld, connect a **Power BI** source with the tenant (its ID or domain), the app's client ID and secret, and the
   workspace and semantic model IDs. Both are in the model's address in Power BI:
   `…/groups/<workspace>/datasets/<model>/…`.

**Making a chart.** Pick up to five of the model's measures, then:

- **Over time**: choose the **Date column** the chart runs along, ideally the date table's date column;
- **Totals, biggest first**: a table, optionally limited to the chart's range by a date column.

**By** breaks it down by any column, including a column of a related table: the model's relationships apply, as in a
report. Pinmeld writes the DAX, quoting every name, so anyone who can make charts can use the builder.

**Writing DAX.** Organisation Admins can write the query themselves, because a hand-written query can read anything in
the model. Start it with `EVALUATE` (or `DEFINE`); `{{from}}` and `{{to}}` become the chart's range as DAX date-times.
A time column in the answer becomes the chart's time axis.

Things Power BI refuses, and what to do:

- **Row-level security.** Power BI doesn't let an app query a model with row-level security (RLS) roles. Use a model
  without them, such as a copy made for Pinmeld's charts.
- **"Power BI refused the app"**: one of the two tenant settings is off, or the app isn't in the workspace.
- Power BI allows 120 queries a minute per app, and 100,000 rows per query. Pinmeld keeps answers for 10 minutes.

### PostHog

- **Address**: `https://us.posthog.com` or `https://eu.posthog.com` for PostHog Cloud, or your own PostHog's. Empty
  means US Cloud.
- **Project ID**: Settings → Project.
- **Personal API key**: Settings → Personal API keys → **Create**, limited to this project, with the **Query** and
  **Event definitions** scopes set to Read.

**Making a chart.** Pick up to five events, count them or their **unique users**, over time (hour by hour for up to
three days) or as totals, and break one event down **by** a property such as `$browser`. Organisation Admins can write
**HogQL** instead; `{{from}}` and `{{to}}` are the chart's range.

### Plausible

- **Address**: empty for plausible.io, or your own Plausible's.
- **Site**: the domain, as Plausible lists it.
- **Stats API key**: Account settings → API keys → **New API key**, of the Stats API kind.

Charts pick Plausible's metrics (visitors, visits, pageviews, bounce rate, visit duration...), over time or as totals,
**by** a dimension such as source, page or country, and **only where** a dimension is or contains a value.

### Umami

- **API address**: `https://api.umami.is/v1` for Umami Cloud, or your own Umami's address followed by `/api`.
- **Website ID**: Settings → Websites → Edit.
- Umami Cloud: an **API key** (Settings → API keys). Your own Umami: a **username and password**; a view-only user is
  enough.

Over time, Umami charts pageviews and visitors. As totals, it has its stats (pageviews, visitors, visits, bounces and
time on site) or the top pages, referrers, browsers, countries or events.

### Any JSON API

For anything else with an HTTP API that answers JSON. The Admin gives the **address**, and charts may ask any path under
it, never above it or on another host, so end the address where charts may start (`https://api.example.com/v1/stats/`
rather than `https://api.example.com/`). An **Authorization header**, or another header such as `X-API-Key`, is sent
with every request.

Each chart says:

- the **path** under the address. `{{from}}` and `{{to}}` become the range as ISO 8601 dates and times; `{{fromUnix}}`
  and `{{toUnix}}`, in seconds;
- where the **rows** are in the answer, like `data.items` or `results[0].rows`. Empty means the answer is the list. The
  editor suggests the lists it finds at the address;
- the **time field**, if each row has one. Dates and Unix times, in seconds or milliseconds, both work;
- the **fields to keep**. Without them, every field is a column.

Numbers written as strings (`"12.5"`) count as numbers.

### PostgreSQL, MySQL and SQL Server

Pinmeld reads PostgreSQL, MySQL (and MariaDB) and SQL Server (and Azure SQL) databases. It never writes:

- **Make a user that can only read**, and give Pinmeld that one. For example:
  - PostgreSQL: `CREATE ROLE pinmeld LOGIN PASSWORD '…'; GRANT USAGE ON SCHEMA shop TO pinmeld; GRANT SELECT ON ALL TABLES IN SCHEMA shop TO pinmeld;`
  - MySQL: `CREATE USER 'pinmeld'@'%' IDENTIFIED BY '…'; GRANT SELECT ON shop.* TO 'pinmeld'@'%';`
  - SQL Server: `CREATE LOGIN pinmeld WITH PASSWORD = '…';` then, in the database, `CREATE USER pinmeld FOR LOGIN pinmeld; ALTER ROLE db_datareader ADD MEMBER pinmeld;`
- Every query is **one statement that starts with SELECT or WITH**, and runs in a transaction that is read-only
  (PostgreSQL, MySQL) and always rolled back (all three), with 15 seconds to finish.
- **Where it is.** Pinmeld connects to databases on the public internet, or on a private network the instance allows
  (see [Sources on a private network](#sources-on-a-private-network)). It looks the host up, checks the address, and
  connects to that address.
- **Encryption**: `require` (the default) encrypts the connection; `verify` also checks the server's certificate
  (against its certificate authority; SQL Server also checks the host name); `prefer` and `off` are for databases on a
  private network.
- **Schemas** (PostgreSQL and SQL Server): which schemas the chart builder and schema map show. Empty means all of them.

**Making a chart.** Pick a **table**, then what to **measure**: a count of rows, or a column's sum, average, largest,
smallest or distinct values. Then choose over time, along a **date column** (hour by hour for up to three days, else a
day at a time, in UTC), or as totals. **By** breaks it down by a column of the table, or of a table it refers to:
Pinmeld follows the foreign keys, and relations an Admin confirmed on the schema map (up to three, such as orders →
customers → regions), and writes the joins, so each row of the table is counted once. **Only where** keeps rows whose column is, or contains, a value. Pinmeld writes the SQL,
checking every name against the database's schema, so anyone who can make charts can use the builder.

**Writing SQL.** Organisation Admins can write the query themselves. `@from` and `@to` are the chart's range. A time
column in the answer becomes the chart's time axis, and the other columns its series.

### Core Web Vitals (Chrome UX Report)

Real Chrome visitors' Core Web Vitals, week by week, from the Chrome UX Report's history: a site's or one page's 75th
percentile of Largest Contentful Paint, Interaction to Next Paint, Cumulative Layout Shift, First Contentful Paint and
Time to First Byte, and the share of visits that were good. Each point covers the 28 days up to that week, for about the
last nine months; Google adds a week every Monday or so.

- **Site**: the site charts are about, unless a chart names one of its pages.
- **Google API key**: a key of a Google Cloud project with the *Chrome UX Report API* turned on. Leave it empty to use the
  server's PageSpeed key (`Pinmeld__SiteMaps__PageSpeedApiKey`), if it has one.
- Charts can show **all devices** or one kind, or break them down **by device**. Chrome only has numbers for sites and
  pages with enough visitors; a kind of device without them is left out.

### Sentry

Errors and transactions from a Sentry organization (sentry.io, its EU region at `https://de.sentry.io`, or self-hosted).

- **Organization**: its slug, as in its address.
- **Auth token**: an organization token or an internal integration's, with `org:read`, `project:read` and `event:read`.
- Chart **errors** (events, users affected, issues) or **transactions** (also failure rate, Apdex and duration
  percentiles), for one project or all of them, over time (hour by hour for up to three days) or as totals, by release,
  environment, transaction, level, browser, operating system or page. **Search** takes Sentry's own search, such as
  `level:error browser.name:Chrome`.

### ChurnZero

Customer accounts, contacts, events and tasks from ChurnZero, through its REST API (an OData service that ChurnZero
turns on as an add-on: ask your ChurnZero Customer Success Manager).

- **ChurnZero address**: the address you sign in at, like `https://yourcompany.us1app.churnzero.net`.
- **Username** and **REST API key**: the key is made in ChurnZero under Admin → API Keys, for that user. Pinmeld sends
  them as HTTP Basic.
- Chart an entity (**Account**, **Contact**, **Event**, **Task**, or another the API offers): the **count** of its rows,
  or the **sum**, **average**, smallest or largest of a number field (such as `TotalContractAmount`), as totals
  grouped by a field (such as an owner), or over time by a date field (such as `StartDate` or `NextRenewalDate`).
- **Filter** takes OData, such as `IsActive eq true`; ChurnZero's Generate Query tool (Admin → API Keys) writes these.
  Pinmeld reads at most 10,000 rows a chart and caches answers for 10 minutes.
- Not yet tried against a real ChurnZero account: the field names above are examples, and the chart editor offers the
  fields of an Account as ChurnZero returns them.

### GitHub releases and deploys

GitHub releases or deployments, drawn as marks on other charts so a dip can be matched to a release.

- **API address**: leave it empty for github.com. For GitHub Enterprise, use `https://your-host/api/v3`.
- **Token**: a fine-grained token that can read the repositories' contents and deployments. Public repositories'
  releases don't need one.

### Sample data

A made-up shop's traffic, orders, errors and page times, with no connection needed. It's what the public demo uses, and
it's handy for trying charts out.

## Schema maps

Databases and Power BI datasets have a **schema map**: their tables and views, columns, keys, indexes and how the
tables relate. It's structure only, never the data. Open it with **Schema** on the source (in the organisation's
**Data sources** settings), or **Schema map** in a chart's table picker.

- **Reading it.** Pinmeld reads the database's catalog (never its rows; row counts are the database's own estimates)
  when the map is first opened, again every day, and whenever an Admin clicks **Read again**. Changing the source's
  settings reads it again next time it's opened. A map keeps up to 1,000 tables; choose **Schemas** in the source's
  settings for bigger databases.
- **What changed.** Each read is compared with the one before: tables and columns added or removed, columns whose type
  changed or that can now be empty, and foreign keys added or removed. The last 200 changes are listed under
  **Changes**, and a table card shows *changed* for two weeks after its table did.
- **Suggested relations.** Many databases don't declare their foreign keys. Pinmeld suggests them from names: a column
  called `customer_id` or `CustomerId` refers to a table `customer`, `customers`, … whose primary key is one column of the
  same kind of type. Suggestions are dashed on the diagram and not used by the chart builder until an Admin **confirms**
  them; an Admin can also **dismiss** them.
- **Hiding tables.** Admins can hide tables (such as `auth.users`): only Admins see them on the map, and the chart
  builder doesn't offer them.
- **Describing tables and columns.** Anyone who can comment in a space the source is shared with can write what a table
  or column holds. The notes are kept in Pinmeld, not the database, and shown wherever the table is: on the map, on
  table cards and in docs, so the map is a data dictionary too.
- **Who sees it.** People in the spaces a source is shared with; organisation Admins see every source's map. Guests and
  people reading a shared doc from another organisation see what an embed is, not the table.

**On boards.** **Board of the schema** makes a board with a card for each table (up to 1,000) and an arrow for each
relation; with a table chosen, **Board** makes one of that table and its neighbours. Up to 40 tables go in columns by
how many relations apart they are; bigger boards are laid out like the docs graph, with related tables in clusters, since
one column of hundreds of tables can't be read. On any board, **Graph view** shows the cards as dots with their arrows
(titles appear as you zoom in), and **Spread out like the graph** moves the cards themselves into clusters, as one step
to undo. Past 150 tables the app warns
first: a board that big (and the schema page's diagram) can be slow to open and move around. Table cards show the columns as
the map last read them, so they keep up as the database changes. Add notes, docs and charts next to them.

**In docs.** `![[table:Shop DB/public.orders]]` shows a table's columns, with their descriptions;
`![[schema:Shop DB]]` the whole diagram (up to 150 tables), and `![[schema:Shop DB/public.orders~2]]` a table and the
tables up to two relations away. `Shop DB` is the data source's name.

## Comments on charts

Click a point on a live chart, on a board or in a doc, to leave a comment on that moment, for example "the newsletter
went out". The comment belongs to the chart's metric, not the board or doc, so a dot marks it on that chart wherever
it appears. Click a dot to read the thread, reply, or resolve it; resolved threads stop showing a dot.

Anyone who can comment in the chart's space can comment on its points; people who can only view see the dots and
threads. Authors edit their own comments, and authors or organisation Admins delete them. Frozen charts don't show
comments.

## Limits

- Each query has 20 seconds and returns up to 10,000 rows and 50 series. Answers over 5 MB are refused.
- Each organisation can send 120 queries a minute to its sources. Answers that are already kept don't count.
  `Pinmeld__DataSources__QueriesPerMinute` changes this.
- `PINMELD_FEATURE_DATA_SOURCES=false` turns data sources and charts off for the whole server.

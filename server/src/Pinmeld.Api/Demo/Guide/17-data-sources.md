# Data sources and charts

Pinmeld can chart numbers from the tools a team already uses, live, on boards and in docs: Prometheus, Grafana, Google
Analytics and Search Console, Power BI, PostHog, Plausible, Umami, Sentry, Core Web Vitals, PostgreSQL, MySQL, SQL Server
and any JSON API. Charts sit next to the docs and comments they're about, so "signups dropped on Tuesday" and the chart
that shows it are in one place.

In the demo, connecting sources is turned off. The demo's charts use **Sample data**, a made-up shop's traffic, orders
and errors: see the [Shop dashboard](https://demo.pinmeld.online/orgs/0193d000-0000-7000-8000-00000000de01/docs/0193d000-0000-7000-8000-00000000de36) board and the [Weekly shop report](https://demo.pinmeld.online/orgs/0193d000-0000-7000-8000-00000000de01/docs/0193d000-0000-7000-8000-00000000de37) doc.

## Connecting a source

An organisation Admin connects each source once, under **Organisation → Data sources**: pick the kind, fill in its
settings, and **Test** that Pinmeld can reach it. Then tick the spaces that can chart it: General, and any products.
People in those spaces make charts from it. Nobody else does.

Pinmeld asks the source from the server, so passwords and tokens stay on the server and never reach a browser. It keeps
each answer for a short while, so a board open on ten screens asks once. Databases are only ever read: every query runs
read-only, with a time limit and a row cap. Hand-written queries (SQL, DAX, HogQL) are for organisation Admins; everyone
else builds charts by picking fields.

```mermaid
flowchart LR
  admin([Organisation Admin]) -->|connects, shares with spaces| source[(Data source)]
  person([Someone in the space]) -->|makes| chart[Chart]
  chart --> board[Chart card on a board]
  chart --> doc["![[metric:Name]] in a doc"]
  board -->|asks, through the server| source
  doc -->|asks, through the server| source
```

## Charts on boards

On a [board](06-boards.md), **Chart from a data source** in the toolbar adds a chart card: pick the source, then what to
chart. The board has one time range for all its charts (24 hours, 7 days…), and a chart can have its own. Charts are
saved in the space, by name, so the same chart can go on several boards and in docs.

A Grafana dashboard can come in whole: **Add → Import** in the docs sidebar lists the dashboards of a Grafana source,
and picking one makes a board with a live chart card for each panel, where it was.

## Charts in docs

- `![[metric:Signups]]` on a line of its own draws the chart named Signups, live, and `![[metric:Signups@30d]]` over the
  last 30 days. Type `![[metric:` for a list.
- **Freeze** turns it into `![[snapshot:…]]`: a copy of the chart as it is now, which never changes. Good for a report
  of how last week went.
- People reading a share link, or the doc from another organisation, only ever see frozen charts.

## Comments on charts

Click a point on a live chart, on a board or in a doc, to comment on that moment: "the newsletter went out". The
comment belongs to the chart, not the board or doc, so a dot marks it wherever that chart appears. Click a dot to read
the thread, reply or resolve it. Anyone who can comment in the space can comment on its charts.

## Schema maps

Databases and Power BI models have a **schema map**: their tables, columns, keys and how the tables relate. It's
structure only, never the data. Open it with **Schema** on the source.

- Pinmeld reads it again every day, and lists what changed: tables and columns added or removed, types changed.
- Where a database doesn't declare its foreign keys, Pinmeld suggests them from names (`customer_id` →
  `customers`), dashed until an Admin confirms them.
- Anyone who can comment can describe a table or a column, so the map doubles as a data dictionary.
- **Board of the schema** makes a board with a card for each table and an arrow for each relation.
- In docs, `![[table:Shop DB/public.orders]]` shows a table's columns, and `![[schema:Shop DB]]` the whole diagram
  (`![[schema:Shop DB/public.orders~2]]`: a table and the tables up to two relations away).

Setting each kind of source up is described step by step in
[data-sources.md](https://github.com/KanyeS/pinmeld/blob/main/docs/data-sources.md) on GitHub. Turn data sources off
under **Admin → Features** (see [Administering a server](15-admin.md)).

Back to the [Pinmeld guide](00-pinmeld-guide.md).

import { describe, expect, it } from "vitest";
import { columnKey, columnRef } from "../src/metrics/fields/PowerBiFields";
import { measureKey, measureOf, measureOptions } from "../src/metrics/fields/SqlFields";
import { fromQuery, ready, toQuery } from "../src/metrics/metricDraft";

describe("the chart editor's Grafana queries", () => {
  it("edits one PromQL target in the form, keeping the rest of the target", () => {
    const imported = {
      queries: [
        {
          refId: "A",
          datasource: { uid: "prom", type: "prometheus" },
          expr: "up",
          legendFormat: "{{job}}",
          interval: "1m",
        },
      ],
    };
    const draft = fromQuery(imported);
    expect(draft).toMatchObject({ grafanaUid: "prom", promql: "up", legend: "{{job}}", grafanaAdvanced: false });
    expect(ready("grafana", draft)).toBe(true);

    expect(toQuery("grafana", { ...draft, promql: "sum(up)", legend: "" })).toEqual({
      queries: [{ refId: "A", datasource: { uid: "prom" }, expr: "sum(up)", interval: "1m" }],
    });
  });

  it("edits several targets, or ones the form doesn't know, as JSON", () => {
    const sql = { queries: [{ refId: "A", datasource: { uid: "pg" }, rawSql: "select 1" }] };
    const draft = fromQuery(sql);
    expect(draft.grafanaAdvanced).toBe(true);
    expect(JSON.parse(draft.grafanaJson)).toEqual(sql.queries);
    expect(toQuery("grafana", draft)).toEqual(sql);

    expect(ready("grafana", { ...draft, grafanaJson: "[" })).toBe(false);
    expect(ready("grafana", { ...draft, grafanaJson: "[]" })).toBe(false);
  });

  it("leaves Prometheus and sample queries as they were", () => {
    expect(toQuery("prometheus", fromQuery({ promql: "up", legend: "{{job}}" }))).toEqual({
      promql: "up",
      legend: "{{job}}",
    });
    expect(toQuery("sample", fromQuery({ series: "visits,orders" }))).toEqual({ series: "visits,orders" });
  });
});

describe("the chart editor's Google queries", () => {
  it("round-trips a breakdown and a filter, leaving out an empty filter", () => {
    const query = {
      api: "ga4",
      metrics: ["activeUsers"],
      over: "time",
      breakdown: "country",
      filter: { dimension: "pagePath", match: "beginsWith", value: "/shop" },
    };
    expect(toQuery("google", fromQuery(query))).toEqual(query);

    const draft = fromQuery({ api: "searchconsole", metrics: ["clicks", "impressions"], over: "total" });
    expect(toQuery("google", { ...draft, googleFilter: { dimension: "page", match: "exact", value: "  " } })).toEqual({
      api: "searchconsole",
      metrics: ["clicks", "impressions"],
      over: "total",
    });
  });

  it("needs a metric, and only one when broken down over time", () => {
    const draft = fromQuery({ api: "ga4", metrics: [], over: "time" });
    expect(ready("google", draft)).toBe(false);
    expect(ready("google", { ...draft, googleMetrics: ["sessions", "activeUsers"] })).toBe(true);
    expect(ready("google", { ...draft, googleMetrics: ["sessions", "activeUsers"], googleBreakdown: "country" })).toBe(
      false,
    );
    expect(
      ready("google", {
        ...draft,
        googleMetrics: ["sessions", "activeUsers"],
        googleBreakdown: "country",
        googleOver: "total",
      }),
    ).toBe(true);
  });
});

describe("the chart editor's Power BI queries", () => {
  it("keeps a builder query as it's sent, and needs a date column over time", () => {
    const query = {
      measures: ["Total Sales"],
      over: "time",
      date: { table: "Date", column: "Date" },
      breakdown: { table: "Product", column: "Category" },
    };
    expect(toQuery("powerbi", fromQuery(query))).toEqual(query);
    expect(ready("powerbi", fromQuery(query))).toBe(true);
    expect(ready("powerbi", fromQuery({ measures: ["Total Sales"], over: "time" }))).toBe(false);
    expect(ready("powerbi", fromQuery({ measures: ["Total Sales"], over: "total" }))).toBe(true);
    expect(ready("powerbi", fromQuery({ measures: [], over: "total" }))).toBe(false);
  });

  it("runs hand-written DAX that starts with EVALUATE or DEFINE", () => {
    expect(ready("powerbi", fromQuery({ dax: "EVALUATE Sales" }))).toBe(true);
    expect(ready("powerbi", fromQuery({ dax: '  define var x = 1 evaluate row("x", x)' }))).toBe(true);
    expect(ready("powerbi", fromQuery({ dax: "SELECT 1" }))).toBe(false);
  });

  it("reads columns written as Table[Column]", () => {
    expect(columnRef("'Date'[Date]")).toEqual({ table: "Date", column: "Date" });
    expect(columnRef("Sales[Order Date]")).toEqual({ table: "Sales", column: "Order Date" });
    expect(columnRef(columnKey({ table: "It's", column: "a]b" }))).toEqual({ table: "It's", column: "a]b" });
    expect(columnRef("nothing")).toBeNull();
  });
});

describe("the chart editor's web analytics queries", () => {
  it("needs events or HogQL for PostHog", () => {
    expect(ready("posthog", fromQuery({ events: ["$pageview"], over: "time" }))).toBe(true);
    expect(ready("posthog", fromQuery({ events: [] }))).toBe(false);
    expect(ready("posthog", fromQuery({ hogql: "SELECT 1" }))).toBe(true);
  });

  it("needs one metric when Plausible or Umami break a chart down over time", () => {
    expect(ready("plausible", fromQuery({ metrics: ["visitors", "pageviews"], over: "time" }))).toBe(true);
    expect(ready("plausible", fromQuery({ metrics: ["visitors", "pageviews"], breakdown: "visit:source" }))).toBe(
      false,
    );
    expect(ready("umami", fromQuery({ metrics: ["visitors", "pageviews"], breakdown: "url", over: "total" }))).toBe(
      true,
    );
    expect(toQuery("umami", fromQuery({ metrics: ["visitors"], over: "total" }))).toEqual({
      metrics: ["visitors"],
      over: "total",
    });
  });
});

describe("the chart editor's SQL queries", () => {
  it("needs a table, a measure and, over time, a date column", () => {
    expect(ready("postgres", fromQuery({ table: "shop.orders", measures: [{ fn: "count" }], over: "total" }))).toBe(
      true,
    );
    expect(ready("postgres", fromQuery({ table: "shop.orders", measures: [{ fn: "count" }], over: "time" }))).toBe(
      false,
    );
    expect(
      ready("mysql", fromQuery({ table: "orders", measures: [{ fn: "count" }], over: "time", date: "created_at" })),
    ).toBe(true);
    expect(ready("sqlserver", fromQuery({ sql: "SELECT 1" }))).toBe(true);
    expect(ready("crux", fromQuery({ metrics: ["largest_contentful_paint"], url: "https://a.example/" }))).toBe(true);
    expect(ready("sentry", fromQuery({ dataset: "errors", metrics: [] }))).toBe(false);
  });

  it("offers sums and averages of number columns only", () => {
    const options = measureOptions([
      { name: "total", description: "shop.orders", kind: "column:number" },
      { name: "status", description: "shop.orders", kind: "column:text" },
    ]);
    expect(options.map((o) => o.label)).toEqual([
      "Count of rows",
      "Sum of total",
      "Average total",
      "Largest total",
      "Smallest total",
      "Distinct total",
      "Distinct status",
    ]);
    expect(measureOf(measureKey({ fn: "sum", column: "a b" }))).toEqual({ fn: "sum", column: "a b" });
    expect(measureOf("count")).toEqual({ fn: "count" });
  });
});

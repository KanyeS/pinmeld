import { describe, expect, it } from "vitest";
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

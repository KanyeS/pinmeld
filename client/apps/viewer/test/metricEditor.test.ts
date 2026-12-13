import { describe, expect, it } from "vitest";
import { fromQuery, ready, toQuery } from "../src/metrics/MetricEditor";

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

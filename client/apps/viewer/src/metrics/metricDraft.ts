/** The chart editor's query, as it holds it while it's edited, and the query each kind of source is sent. */

/** A query as the editor holds it: every kind's fields, of which the source's kind uses some. */
export interface Draft {
  promql: string;
  legend: string;
  series: string[];
  /** Grafana: the data source the query goes to, and the rest of its target (kept as it was when editing one). */
  grafanaUid: string;
  grafanaBase: Record<string, unknown>;
  /** Grafana, edited as JSON: the targets as Grafana sends them. */
  grafanaJson: string;
  grafanaAdvanced: boolean;
  /** Google: which API, its metrics, over time or as totals, broken down by a dimension, and filtered. */
  googleApi: "ga4" | "searchconsole";
  googleMetrics: string[];
  googleOver: "time" | "total";
  googleBreakdown: string;
  googleFilter: { dimension: string; match: "exact" | "contains" | "beginsWith"; value: string };
  /** Every other kind (Power BI, SQL, PostHog...): its query as it's sent, edited in place by the kind's fields. */
  other: Record<string, unknown>;
}

export const EMPTY: Draft = {
  promql: "",
  legend: "",
  series: [],
  grafanaUid: "",
  grafanaBase: {},
  grafanaJson: "",
  grafanaAdvanced: false,
  googleApi: "ga4",
  googleMetrics: [],
  googleOver: "time",
  googleBreakdown: "",
  googleFilter: { dimension: "", match: "exact", value: "" },
  other: {},
};

/** Kinds whose query the editor holds as it's sent (`Draft.other`), and whether one is complete enough to run. */
export const OTHER_KINDS: Record<string, (q: Record<string, unknown>) => boolean> = {
  powerbi: (q) =>
    typeof q.dax === "string"
      ? /^\s*(EVALUATE|DEFINE)\b/i.test(q.dax)
      : Array.isArray(q.measures) &&
        q.measures.length > 0 &&
        (q.over === "total" || (typeof q.date === "object" && q.date !== null)),
  posthog: (q) =>
    typeof q.hogql === "string" ? q.hogql.trim().length > 0 : Array.isArray(q.events) && q.events.length > 0,
  plausible: (q) => metricsReady(q),
  umami: (q) => metricsReady(q),
  "http-json": (q) => typeof q.path === "string" || typeof q.rows === "string",
  postgres: (q) => sqlReady(q),
  mysql: (q) => sqlReady(q),
  sqlserver: (q) => sqlReady(q),
  crux: (q) => metricsReady(q),
  sentry: (q) => metricsReady(q),
  churnzero: (q) =>
    typeof q.entity === "string" &&
    !!q.entity &&
    (q.measure === undefined || q.measure === "count" || (typeof q.field === "string" && !!q.field)) &&
    (q.over !== "time" || (typeof q.dateField === "string" && !!q.dateField)),
};

/** Hand-written SQL, or a table with something to measure (and a date column, over time). */
function sqlReady(q: Record<string, unknown>) {
  if (typeof q.sql === "string") return q.sql.trim().length > 0;
  const n = Array.isArray(q.measures) ? q.measures.length : 0;
  return (
    typeof q.table === "string" &&
    !!q.table &&
    n > 0 &&
    (q.over === "total" || (typeof q.date === "string" && !!q.date))
  );
}

/** A builder query of metrics: one to five, and one when broken down over time. */
function metricsReady(q: Record<string, unknown>) {
  const n = Array.isArray(q.metrics) ? q.metrics.length : 0;
  return n > 0 && n <= 5 && !(q.breakdown && q.over !== "total" && n > 1);
}

function googleQuery(d: Draft): Record<string, unknown> {
  const q: Record<string, unknown> = { api: d.googleApi, metrics: d.googleMetrics, over: d.googleOver };
  if (d.googleBreakdown) q.breakdown = d.googleBreakdown;
  if (d.googleFilter.dimension && d.googleFilter.value.trim())
    q.filter = { ...d.googleFilter, value: d.googleFilter.value.trim() };
  return q;
}

const googleReady = (d: Draft) =>
  d.googleMetrics.length > 0 &&
  d.googleMetrics.length <= 5 &&
  !(d.googleOver === "time" && d.googleBreakdown && d.googleMetrics.length > 1);

/** Grafana data source types whose targets are a query string in `expr` and series names in `legendFormat`. */
export const EXPR_TYPES = new Set(["prometheus", "loki"]);

/** The fields of a Grafana target the form shows; a target with others is edited as JSON. */
const FORM_KEYS = new Set([
  "refId",
  "datasource",
  "expr",
  "legendFormat",
  "range",
  "instant",
  "editorMode",
  "interval",
  "exemplar",
  "format",
  "intervalFactor",
  "step",
  "queryType",
]);

export function grafanaQueries(d: Draft): unknown[] | null {
  if (!d.grafanaAdvanced) {
    if (!d.grafanaUid || !d.promql.trim()) return null;
    const target: Record<string, unknown> = {
      ...d.grafanaBase,
      refId: typeof d.grafanaBase.refId === "string" ? d.grafanaBase.refId : "A",
      datasource: { uid: d.grafanaUid },
      expr: d.promql,
    };
    if (d.legend.trim()) target.legendFormat = d.legend.trim();
    else delete target.legendFormat;
    return [target];
  }
  try {
    const parsed: unknown = JSON.parse(d.grafanaJson);
    return Array.isArray(parsed) && parsed.length > 0 ? parsed : null;
  } catch {
    return null;
  }
}

export function toQuery(kind: string, d: Draft): unknown {
  if (kind in OTHER_KINDS) return d.other;
  if (kind === "sample") return { series: d.series.join(",") };
  if (kind === "grafana") return { queries: grafanaQueries(d) ?? [] };
  if (kind === "google") return googleQuery(d);
  return d.legend.trim() ? { promql: d.promql, legend: d.legend.trim() } : { promql: d.promql };
}

export function fromQuery(query: unknown): Draft {
  const q = (query ?? {}) as Record<string, unknown>;
  const other = { ...q };
  if (q.api === "ga4" || q.api === "searchconsole") return { ...fromGoogle(q), other };
  if (Array.isArray(q.queries)) return { ...fromGrafana(q.queries as Record<string, unknown>[]), other };
  return {
    ...EMPTY,
    other,
    promql: typeof q.promql === "string" ? q.promql : "",
    legend: typeof q.legend === "string" ? q.legend : "",
    series: typeof q.series === "string" ? q.series.split(",").filter(Boolean) : [],
  };
}

function fromGoogle(q: Record<string, unknown>): Draft {
  const f = (q.filter ?? {}) as Record<string, unknown>;
  return {
    ...EMPTY,
    googleApi: q.api === "searchconsole" ? "searchconsole" : "ga4",
    googleMetrics: Array.isArray(q.metrics) ? q.metrics.filter((m): m is string => typeof m === "string") : [],
    googleOver: q.over === "total" ? "total" : "time",
    googleBreakdown: typeof q.breakdown === "string" ? q.breakdown : "",
    googleFilter: {
      dimension: typeof f.dimension === "string" ? f.dimension : "",
      match: f.match === "contains" || f.match === "beginsWith" ? f.match : "exact",
      value: typeof f.value === "string" ? f.value : "",
    },
  };
}

function fromGrafana(targets: Record<string, unknown>[]): Draft {
  const only = targets.length === 1 ? targets[0] : undefined;
  const ds = (only?.datasource ?? {}) as Record<string, unknown>;
  const simple =
    only !== undefined &&
    typeof only.expr === "string" &&
    typeof ds.uid === "string" &&
    Object.keys(only).every((k) => FORM_KEYS.has(k));
  return {
    ...EMPTY,
    promql: simple ? (only.expr as string) : "",
    legend: simple && typeof only.legendFormat === "string" ? only.legendFormat : "",
    grafanaUid: typeof ds.uid === "string" ? ds.uid : "",
    grafanaBase: simple ? only : {},
    grafanaJson: JSON.stringify(targets, null, 2),
    grafanaAdvanced: !simple,
  };
}

export const ready = (kind: string | undefined, d: Draft) =>
  kind !== undefined && kind in OTHER_KINDS
    ? (OTHER_KINDS[kind]?.(d.other) ?? false)
    : kind === "sample"
      ? d.series.length > 0
      : kind === "grafana"
        ? grafanaQueries(d) !== null
        : kind === "google"
          ? googleReady(d)
          : d.promql.trim().length > 0;

/**
 * Turning a data source's answer (a table: a time column, then series; or a label column, then values) into what a chart
 * draws, and the number and time formats it uses. No DOM here, so it's easy to test.
 */

export type ColumnType = "Time" | "Number" | "Text";

export interface ResultColumn {
  name: string;
  type: ColumnType;
  unit?: string | null;
}

export interface QueryResult {
  columns: ResultColumn[];
  rows: unknown[][];
  markers?: { time: number; label: string; url?: string | null }[];
  truncated?: boolean;
}

export type ChartKind = "line" | "area" | "bar" | "stat" | "table";

export const CHART_KINDS: { kind: ChartKind; label: string }[] = [
  { kind: "line", label: "Line" },
  { kind: "area", label: "Area" },
  { kind: "bar", label: "Bars" },
  { kind: "stat", label: "Number" },
  { kind: "table", label: "Table" },
];

/** How a metric is drawn, as saved with it. */
export interface MetricView {
  chart?: ChartKind | undefined;
  /** Shown after values, e.g. ms or %. Overrides what the source says. */
  unit?: string | undefined;
}

export function readView(value: unknown): MetricView {
  if (!value || typeof value !== "object") return {};
  const v = value as Record<string, unknown>;
  return {
    chart: CHART_KINDS.some((k) => k.kind === v.chart) ? (v.chart as ChartKind) : undefined,
    unit: typeof v.unit === "string" && v.unit ? v.unit : undefined,
  };
}

/** The most series a chart colours; past this the rest are left out of the chart (the table has them all). */
export const MAX_SERIES = 8;

export interface Series {
  name: string;
  values: (number | null)[];
  unit?: string | undefined;
  /** Its colour slot, 0-7: fixed by its place in the answer, so a series keeps its colour. */
  slot: number;
}

/** A time series (x = times, ms) or a categorical one (x = labels). */
export interface Plot {
  kind: "time" | "category";
  times: number[];
  labels: string[];
  series: Series[];
  /** How many series weren't drawn. */
  hidden: number;
}

const toNumber = (v: unknown): number | null => (typeof v === "number" && Number.isFinite(v) ? v : null);

/** What the chart draws. Null when the answer has nothing to chart (no numbers). */
export function toPlot(result: QueryResult, unit?: string): Plot | null {
  const [first, ...rest] = result.columns;
  if (!first) return null;
  const numeric = rest.map((c, i) => ({ c, i: i + 1 })).filter(({ c }) => c.type === "Number");
  if (numeric.length === 0) return null;
  const drawn = numeric.slice(0, MAX_SERIES);
  const series = drawn.map(({ c, i }, slot) => ({
    name: c.name,
    unit: unit ?? c.unit ?? undefined,
    slot,
    values: result.rows.map((r) => toNumber(r[i])),
  }));
  if (first.type === "Time") {
    return {
      kind: "time",
      times: result.rows.map((r) => toNumber(r[0]) ?? 0),
      labels: [],
      series,
      hidden: numeric.length - drawn.length,
    };
  }
  return {
    kind: "category",
    times: [],
    labels: result.rows.map((r) => (r[0] == null ? "" : String(r[0]))),
    series,
    hidden: numeric.length - drawn.length,
  };
}

/** The extent of every value drawn, always including 0 for bars and areas (they grow from the baseline). */
export function extent(series: Series[], fromZero: boolean): [number, number] {
  let min = Infinity;
  let max = -Infinity;
  for (const s of series)
    for (const v of s.values)
      if (v !== null) {
        if (v < min) min = v;
        if (v > max) max = v;
      }
  if (min === Infinity) return [0, 1];
  if (fromZero) {
    min = Math.min(0, min);
    max = Math.max(0, max);
  }
  if (min === max) return min === 0 ? [0, 1] : [Math.min(0, min), Math.max(0, max) * 1.1 || 1];
  return [min, max];
}

/** About `count` round ticks covering [min, max], and the rounded range they cover. */
export function niceTicks(min: number, max: number, count = 4): number[] {
  const span = max - min || 1;
  const raw = span / count;
  const power = 10 ** Math.floor(Math.log10(raw));
  const step = [1, 2, 2.5, 5, 10].map((m) => m * power).find((s) => s >= raw) ?? 10 * power;
  const start = Math.floor(min / step) * step;
  const ticks: number[] = [];
  for (let t = start; t <= max + step * 1e-9; t += step) ticks.push(Number(t.toPrecision(12)));
  const last = ticks[ticks.length - 1] ?? start;
  if (last < max) ticks.push(Number((last + step).toPrecision(12)));
  return ticks;
}

/** 1234 → "1.23k", 0.004 → "0.004", with the unit after (a space unless it's % or similar). */
export function formatValue(value: number | null | undefined, unit?: string): string {
  if (value === null || value === undefined || !Number.isFinite(value)) return "–";
  const abs = Math.abs(value);
  let text: string;
  if (abs >= 1e9) text = `${trim(value / 1e9)}B`;
  else if (abs >= 1e6) text = `${trim(value / 1e6)}M`;
  else if (abs >= 1e4) text = `${trim(value / 1e3)}k`;
  else if (abs >= 100) text = String(Math.round(value));
  else if (abs >= 1 || abs === 0) text = trim(value);
  else text = Number(value.toPrecision(2)).toString();
  if (!unit) return text;
  return /^[%°‰]/.test(unit) ? text + unit : `${text} ${unit}`;
}

const trim = (n: number) => Number(n.toFixed(2)).toString();

/** A tick label for a time, as detailed as the span needs. */
export function formatTick(time: number, spanMs: number): string {
  const d = new Date(time);
  if (spanMs <= 2 * 86_400_000) return d.toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" });
  if (spanMs <= 400 * 86_400_000) return d.toLocaleDateString(undefined, { month: "short", day: "numeric" });
  return d.toLocaleDateString(undefined, { year: "numeric", month: "short" });
}

/** A full time, for tooltips. */
export function formatTime(time: number): string {
  return new Date(time).toLocaleString(undefined, {
    month: "short",
    day: "numeric",
    hour: "2-digit",
    minute: "2-digit",
  });
}

/** About `count` evenly spaced times across [from, to], on round boundaries where possible. */
export function timeTicks(from: number, to: number, count = 5): number[] {
  const span = to - from;
  if (span <= 0) return [from];
  const hour = 3_600_000;
  const day = 24 * hour;
  const steps = [
    60_000,
    300_000,
    900_000,
    1_800_000,
    hour,
    2 * hour,
    3 * hour,
    4 * hour,
    6 * hour,
    12 * hour,
    day,
    2 * day,
    3 * day,
    7 * day,
    14 * day,
    30 * day,
    91 * day,
    365 * day,
  ];
  const step = steps.find((s) => span / s <= count) ?? 365 * 86_400_000;
  // Round to the step in local time for day-or-longer steps, so ticks land on midnights.
  const first =
    step >= 86_400_000
      ? startOfLocalDay(from) + (from > startOfLocalDay(from) ? 86_400_000 : 0)
      : Math.ceil(from / step) * step;
  const ticks: number[] = [];
  for (let t = first; t <= to; t += step) ticks.push(t);
  return ticks;
}

function startOfLocalDay(time: number): number {
  const d = new Date(time);
  d.setHours(0, 0, 0, 0);
  return d.getTime();
}

/** The index of the point nearest `x` in a sorted list. */
export function nearestIndex(sorted: number[], x: number): number {
  if (sorted.length === 0) return -1;
  const at = (i: number) => sorted[i] ?? 0;
  let lo = 0;
  let hi = sorted.length - 1;
  while (hi - lo > 1) {
    const mid = (lo + hi) >> 1;
    if (at(mid) <= x) lo = mid;
    else hi = mid;
  }
  return Math.abs(at(hi) - x) < Math.abs(at(lo) - x) ? hi : lo;
}

/** The latest value of a series and how it changed since its first, for the number view. */
export function headline(series: Series): { value: number | null; change: number | null } {
  const present = series.values.filter((v): v is number => v !== null);
  const value = present[present.length - 1];
  const first = present[0];
  if (value === undefined || first === undefined) return { value: null, change: null };
  return { value, change: present.length > 1 && first !== 0 ? (value - first) / Math.abs(first) : null };
}

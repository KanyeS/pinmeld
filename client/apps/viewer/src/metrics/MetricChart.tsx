import { type PointerEvent, useLayoutEffect, useMemo, useRef, useState } from "react";
import {
  type ChartKind,
  extent,
  formatTick,
  formatTime,
  formatValue,
  headline,
  type MetricView,
  nearestIndex,
  niceTicks,
  type Plot,
  type QueryResult,
  type Series,
  timeTicks,
  toPlot,
} from "./chartModel";
import "./metric-chart.css";

const color = (slot: number) => `var(--series-${slot + 1})`;

/** A comment thread on a point of the chart, drawn as a dot there. */
export interface ChartPin {
  id: string;
  /** Unix ms. */
  time: number;
  /** The line it's on; null for the moment as a whole. */
  series: string | null;
  /** Comments in the thread. */
  count: number;
  resolved: boolean;
  /** What the dot's tooltip says. */
  preview: string;
}

/** Comments on the chart's points: dots to open, and (for people who can comment) points to comment on. */
export interface ChartComments {
  pins: ChartPin[];
  onOpen: (pin: ChartPin, at: { x: number; y: number }) => void;
  /** Clicking a point starts a comment on it; absent when the person can't comment. */
  onPick?: ((point: { time: number; series: string | null }, at: { x: number; y: number }) => void) | undefined;
}

/**
 * A data source's answer, drawn: line, area, bars, a single number, or a table. Fills its container's width; hover shows
 * every series' value at that moment. Two or more series get a legend; the table view shows every value.
 */
export function MetricChart({
  result,
  view,
  comments,
}: {
  result: QueryResult;
  view: MetricView;
  comments?: ChartComments | undefined;
}) {
  const plot = useMemo(() => toPlot(result, view.unit), [result, view.unit]);
  const [asTable, setAsTable] = useState(false);
  const kind: ChartKind = view.chart ?? (plot?.kind === "category" ? "bar" : "line");

  if (kind === "table" || asTable) {
    return (
      <div className="metric-chart h-full">
        <ResultTable result={result} unit={view.unit} />
        {kind !== "table" && <ViewToggle table onClick={() => setAsTable(false)} />}
      </div>
    );
  }

  const first = plot?.series[0];
  if (!plot || !first || first.values.every((v) => v === null)) {
    return (
      <div className="metric-chart h-full items-center justify-center text-sm text-muted-foreground">
        No data in this time range.
      </div>
    );
  }

  if (kind === "stat") {
    return (
      <div className="metric-chart h-full">
        <Stat series={first} />
      </div>
    );
  }

  return (
    <div className="metric-chart h-full">
      <XYChart
        plot={plot}
        kind={kind}
        markers={result.markers ?? []}
        comments={plot.kind === "time" ? comments : undefined}
      />
      <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
        {plot.series.length > 1 &&
          plot.series.map((s) => (
            <span key={s.slot} className="flex min-w-0 items-center gap-1.5">
              <span className="metric-chart-swatch" style={{ background: color(s.slot) }} />
              <span className="truncate text-foreground">{s.name}</span>
            </span>
          ))}
        {plot.hidden > 0 && <span>+{plot.hidden} more in the table</span>}
        {result.truncated && <span>Some data was left out.</span>}
        <ViewToggle onClick={() => setAsTable(true)} />
      </div>
    </div>
  );
}

function ViewToggle({ table, onClick }: { table?: boolean; onClick: () => void }) {
  return (
    <button
      type="button"
      className="nodrag ml-auto rounded px-1.5 py-0.5 text-xs text-muted-foreground hover:bg-muted hover:text-foreground"
      onClick={onClick}
    >
      {table ? "Show chart" : "Show table"}
    </button>
  );
}

/** The container's size, kept current. */
function useSize() {
  const ref = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ width: 0, height: 0 });
  useLayoutEffect(() => {
    const el = ref.current;
    if (!el) return;
    setSize({ width: el.clientWidth, height: el.clientHeight });
    const observer = new ResizeObserver(([entry]) => {
      if (entry) setSize({ width: Math.floor(entry.contentRect.width), height: Math.floor(entry.contentRect.height) });
    });
    observer.observe(el);
    return () => observer.disconnect();
  }, []);
  return { ref, ...size };
}

const PAD = { top: 8, right: 8, bottom: 22 };

function XYChart({
  plot,
  kind,
  markers,
  comments,
}: {
  plot: Plot;
  kind: "line" | "area" | "bar";
  markers: NonNullable<QueryResult["markers"]>;
  comments?: ChartComments | undefined;
}) {
  const { ref, width, height } = useSize();
  const [hover, setHover] = useState<number | null>(null);
  const fromZero = kind !== "line";
  const [lo, hi] = extent(plot.series, fromZero);
  const ticks = niceTicks(lo, hi);
  const yMin = ticks[0] ?? lo;
  const yMax = ticks[ticks.length - 1] ?? hi;
  const unit = plot.series[0]?.unit;
  const labelWidth = Math.max(...ticks.map((t) => formatValue(t, unit).length)) * 6.5 + 8;
  const left = Math.min(80, Math.max(28, labelWidth));
  const innerW = Math.max(10, width - left - PAD.right);
  const innerH = Math.max(10, height - PAD.top - PAD.bottom);
  const y = (v: number) => PAD.top + innerH - ((v - yMin) / (yMax - yMin || 1)) * innerH;

  const count = plot.kind === "time" ? plot.times.length : plot.labels.length;
  const t0 = plot.times[0] ?? 0;
  const t1 = plot.times[plot.times.length - 1] ?? 1;
  // Bars sit in bands; lines run edge to edge.
  const band = innerW / Math.max(1, count);
  const x = (i: number) =>
    kind === "bar" || plot.kind === "category"
      ? left + band * (i + 0.5)
      : left + (count <= 1 ? innerW / 2 : (((plot.times[i] ?? t0) - t0) / (t1 - t0 || 1)) * innerW);

  const onMove = (e: PointerEvent<SVGRectElement>) => {
    const box = e.currentTarget.getBoundingClientRect();
    const px = e.clientX - box.left;
    if (kind === "bar" || plot.kind === "category") setHover(Math.min(count - 1, Math.max(0, Math.floor(px / band))));
    else setHover(nearestIndex(plot.times, t0 + (px / innerW) * (t1 - t0)));
  };

  // A comment's dot: at its moment, on its line's value there (or at the top, for the moment as a whole).
  const pinAt = (pin: ChartPin) => {
    if (pin.time < t0 || pin.time > t1) return null;
    const i = nearestIndex(plot.times, pin.time);
    const px = kind === "bar" ? x(i) : left + ((pin.time - t0) / (t1 - t0 || 1)) * innerW;
    const v = pin.series === null ? null : plot.series.find((s) => s.name === pin.series)?.values[i];
    return { x: px, y: v == null ? PAD.top + 8 : y(v) };
  };
  // Clicking a point: the line nearest the pointer at that moment (or the moment as a whole, away from every line).
  const pick = (e: PointerEvent<SVGRectElement>) => {
    if (!comments?.onPick || hover === null) return;
    const py = e.clientY - e.currentTarget.getBoundingClientRect().top + PAD.top;
    let best: { name: string; d: number } | null = null;
    for (const s of plot.series) {
      const v = s.values[hover];
      if (v == null) continue;
      const d = Math.abs(y(v) - py);
      if (!best || d < best.d) best = { name: s.name, d };
    }
    const series = best && (best.d < 30 || plot.series.length === 1) ? best.name : null;
    comments.onPick({ time: plot.times[hover] ?? t0, series }, { x: e.clientX, y: e.clientY });
  };

  const xTicks =
    plot.kind === "time"
      ? timeTicks(t0, t1, Math.max(3, Math.floor(innerW / 80))).map((t) => ({
          at: kind === "bar" ? x(nearestIndex(plot.times, t)) : left + ((t - t0) / (t1 - t0 || 1)) * innerW,
          label: formatTick(t, t1 - t0),
        }))
      : plot.labels
          .map((label, i) => ({ at: x(i), label }))
          .filter((_, i) => i % Math.max(1, Math.ceil(count / Math.max(1, Math.floor(innerW / 70)))) === 0);

  return (
    <div ref={ref} className="relative min-h-[80px] w-full flex-1">
      {width > 0 && height > 0 && (
        <svg
          className="absolute inset-0"
          width={width}
          height={height}
          role="img"
          aria-label={plot.series.map((s) => s.name).join(", ")}
        >
          {ticks.map((t) => (
            <g key={t}>
              <line className="grid" x1={left} x2={left + innerW} y1={y(t)} y2={y(t)} />
              <text className="axis-label" x={left - 6} y={y(t)} dy="0.32em" textAnchor="end">
                {formatValue(t, unit)}
              </text>
            </g>
          ))}
          {xTicks.map((t) => (
            <text key={`${t.at}-${t.label}`} className="axis-label" x={t.at} y={height - 6} textAnchor="middle">
              {t.label}
            </text>
          ))}
          {plot.kind === "time" &&
            markers
              .filter((m) => m.time >= t0 && m.time <= t1)
              .map((m) => {
                const mx = left + ((m.time - t0) / (t1 - t0 || 1)) * innerW;
                return (
                  <line
                    key={`${m.time}-${m.label}`}
                    className="marker-line"
                    x1={mx}
                    x2={mx}
                    y1={PAD.top}
                    y2={PAD.top + innerH}
                  >
                    <title>{m.label}</title>
                  </line>
                );
              })}
          {kind === "bar" ? (
            <Bars plot={plot} x={x} y={y} band={band} baseline={y(Math.max(yMin, Math.min(0, yMax)))} />
          ) : (
            plot.series.map((s) => (
              <Line
                key={s.slot}
                series={s}
                x={x}
                y={y}
                area={kind === "area"}
                baseline={y(Math.max(yMin, Math.min(0, yMax)))}
              />
            ))
          )}
          {hover !== null && kind !== "bar" && (
            <g>
              <line className="crosshair" x1={x(hover)} x2={x(hover)} y1={PAD.top} y2={PAD.top + innerH} />
              {plot.series.map((s) => {
                const v = s.values[hover];
                return v == null ? null : (
                  <circle
                    key={s.slot}
                    cx={x(hover)}
                    cy={y(v)}
                    r={4}
                    fill={color(s.slot)}
                    stroke="var(--chart-surface)"
                    strokeWidth={2}
                  />
                );
              })}
            </g>
          )}
          <rect
            x={left}
            y={PAD.top}
            width={innerW}
            height={innerH}
            fill="transparent"
            className={comments?.onPick ? "nodrag cursor-crosshair" : "nodrag"}
            onPointerMove={onMove}
            onPointerLeave={() => setHover(null)}
            onClick={comments?.onPick ? pick : undefined}
          >
            {comments?.onPick && <title>Click a point to comment on it</title>}
          </rect>
          {comments?.pins.map((pin) => {
            const at = pinAt(pin);
            return at ? (
              // biome-ignore lint/a11y/useSemanticElements: an SVG mark; a <button> can't go in an SVG
              <g
                key={pin.id}
                className={pin.resolved ? "chart-pin nodrag resolved" : "chart-pin nodrag"}
                transform={`translate(${at.x},${at.y})`}
                role="button"
                tabIndex={0}
                aria-label={`Comment: ${pin.preview}`}
                onClick={(e) => comments.onOpen(pin, { x: e.clientX, y: e.clientY })}
                onKeyDown={(e) => {
                  if (e.key !== "Enter") return;
                  const box = e.currentTarget.getBoundingClientRect();
                  comments.onOpen(pin, { x: box.right, y: box.bottom });
                }}
              >
                <circle r={8} />
                <text dy="0.35em" textAnchor="middle">
                  {pin.count}
                </text>
                <title>{pin.preview}</title>
              </g>
            ) : null;
          })}
        </svg>
      )}
      {hover !== null && (
        <Tooltip
          plot={plot}
          index={hover}
          left={Math.min(Math.max(x(hover) + 12, 0), Math.max(0, width - 200))}
          flip={x(hover) > width - 200}
          anchor={x(hover)}
        />
      )}
    </div>
  );
}

/** A series' line, broken where it has no value; filled down to the baseline for an area. */
function Line({
  series,
  x,
  y,
  area,
  baseline,
}: {
  series: Series;
  x: (i: number) => number;
  y: (v: number) => number;
  area: boolean;
  baseline: number;
}) {
  const runs: { i: number; v: number }[][] = [];
  let run: { i: number; v: number }[] = [];
  series.values.forEach((v, i) => {
    if (v === null) {
      if (run.length) runs.push(run);
      run = [];
    } else run.push({ i, v });
  });
  if (run.length) runs.push(run);
  return (
    <g>
      {runs.map((r) => {
        const start = r[0];
        const end = r[r.length - 1];
        if (!start || !end) return null;
        const line = r.map((p, k) => `${k ? "L" : "M"}${x(p.i).toFixed(1)},${y(p.v).toFixed(1)}`).join("");
        return (
          <g key={start.i}>
            {area && (
              <path
                d={`${line}L${x(end.i).toFixed(1)},${baseline}L${x(start.i).toFixed(1)},${baseline}Z`}
                fill={color(series.slot)}
                fillOpacity={0.16}
              />
            )}
            {r.length === 1 ? (
              <circle cx={x(start.i)} cy={y(start.v)} r={2.5} fill={color(series.slot)} />
            ) : (
              <path
                d={line}
                fill="none"
                stroke={color(series.slot)}
                strokeWidth={2}
                strokeLinejoin="round"
                strokeLinecap="round"
              />
            )}
          </g>
        );
      })}
    </g>
  );
}

/** Grouped bars, a 2px gap between neighbours, rounded at the end away from the baseline. */
function Bars({
  plot,
  x,
  y,
  band,
  baseline,
}: {
  plot: Plot;
  x: (i: number) => number;
  y: (v: number) => number;
  band: number;
  baseline: number;
}) {
  const n = plot.series.length;
  const group = Math.max(1, band * 0.78);
  const w = Math.max(1, (group - 2 * (n - 1)) / n);
  return (
    <g>
      {plot.series.map((s, k) =>
        s.values.map((v, i) => {
          if (v === null) return null;
          const left = x(i) - group / 2 + k * (w + 2);
          const top = Math.min(y(v), baseline);
          const h = Math.max(1, Math.abs(y(v) - baseline));
          const r = Math.min(4, w / 2, h);
          const up = y(v) <= baseline;
          const d = up
            ? `M${left},${top + h}V${top + r}Q${left},${top} ${left + r},${top}H${left + w - r}Q${left + w},${top} ${left + w},${top + r}V${top + h}Z`
            : `M${left},${top}V${top + h - r}Q${left},${top + h} ${left + r},${top + h}H${left + w - r}Q${left + w},${top + h} ${left + w},${top + h - r}V${top}Z`;
          return <path key={`${s.slot}-${i}`} d={d} fill={color(s.slot)} />;
        }),
      )}
    </g>
  );
}

function Tooltip({
  plot,
  index,
  left,
  flip,
  anchor,
}: {
  plot: Plot;
  index: number;
  left: number;
  flip: boolean;
  anchor: number;
}) {
  const title = plot.kind === "time" ? formatTime(plot.times[index] ?? 0) : (plot.labels[index] ?? "");
  const rows = [...plot.series].sort((a, b) => (b.values[index] ?? -Infinity) - (a.values[index] ?? -Infinity));
  return (
    <div
      className="metric-chart-tooltip"
      style={flip ? { right: `calc(100% - ${anchor - 12}px)`, top: 4 } : { left, top: 4 }}
    >
      <div className="mb-1 text-muted-foreground">{title}</div>
      {rows.map((s) => (
        <div key={s.slot} className="flex items-center gap-1.5">
          <span className="metric-chart-swatch" style={{ background: color(s.slot) }} />
          <span className="min-w-0 flex-1 truncate">{s.name}</span>
          <span className="font-medium">{formatValue(s.values[index], s.unit)}</span>
        </div>
      ))}
    </div>
  );
}

/** One number, big: the first series' latest value, how it changed over the range, and a sparkline. */
function Stat({ series }: { series: Series }) {
  const { value, change } = headline(series);
  const { ref, width } = useSize();
  const [lo, hi] = extent([series], false);
  const h = 36;
  const points = series.values
    .map((v, i) =>
      v === null
        ? null
        : `${((i / Math.max(1, series.values.length - 1)) * width).toFixed(1)},${(h - ((v - lo) / (hi - lo || 1)) * (h - 4) - 2).toFixed(1)}`,
    )
    .filter(Boolean)
    .join(" ");
  return (
    <div className="flex h-full flex-col justify-center gap-1">
      <div className="font-heading text-4xl font-semibold leading-none">{formatValue(value, series.unit)}</div>
      <div className="text-sm text-muted-foreground">
        {series.name}
        {change !== null && (
          <span className="ml-2">
            {change >= 0 ? "▲" : "▼"} {Math.abs(change * 100).toFixed(Math.abs(change) < 0.1 ? 1 : 0)}% over the range
          </span>
        )}
      </div>
      <div ref={ref} className="w-full">
        {width > 0 && (
          <svg width={width} height={h} aria-hidden>
            <polyline points={points} fill="none" stroke={color(0)} strokeWidth={2} strokeLinejoin="round" />
          </svg>
        )}
      </div>
    </div>
  );
}

/** Every value, as a table: the chart's accessible twin. */
export function ResultTable({ result, unit }: { result: QueryResult; unit?: string | undefined }) {
  const rows = result.rows.slice(-500).reverse();
  return (
    <div className="nowheel min-h-0 flex-1 overflow-auto rounded border text-xs">
      <table className="w-full border-collapse">
        <thead className="sticky top-0 bg-muted">
          <tr>
            {result.columns.map((c) => (
              <th key={c.name} className="px-2 py-1 text-left font-medium whitespace-nowrap">
                {c.type === "Time" ? "Time" : c.name}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {rows.map((row, i) => (
            <tr key={i} className="border-t">
              {result.columns.map((c, k) => (
                <td
                  key={c.name}
                  className={c.type === "Number" ? "px-2 py-0.5 text-right" : "px-2 py-0.5 whitespace-nowrap"}
                >
                  {c.type === "Time" && typeof row[k] === "number"
                    ? formatTime(row[k] as number)
                    : c.type === "Number"
                      ? formatValue(row[k] as number | null, unit ?? c.unit ?? undefined)
                      : String(row[k] ?? "")}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
      {result.rows.length > 500 && (
        <p className="p-2 text-muted-foreground">The latest 500 of {result.rows.length} rows.</p>
      )}
    </div>
  );
}

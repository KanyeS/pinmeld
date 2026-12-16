import { formatTime, formatValue, type QueryResult, toPlot } from "./chartModel";

/** The most rows an exported chart's table has: enough to see the shape, few enough to read. */
export const EXPORT_ROWS = 12;

/** Text for a Markdown table's cell: backslashes and pipes escaped (backslashes first), on one line. */
const cell = (text: string) => text.replace(/\\/g, "\\\\").replace(/\|/g, "\\|").replace(/\n/g, " ");

/**
 * A chart as Markdown for exports, which every format and tool reads: its name and what it covers, then a short table
 * of its numbers (a time series is sampled evenly, always keeping the last point).
 */
export function chartMarkdown(title: string, caption: string, result: QueryResult, unit?: string): string {
  const heading = `**${cell(title)}** · ${cell(caption)}`;
  const plot = toPlot(result, unit);
  if (!plot || plot.series.length === 0 || result.rows.length === 0)
    return `${heading}\n\n_No data in this time range._`;
  const count = plot.kind === "time" ? plot.times.length : plot.labels.length;
  const picks = sample(count, EXPORT_ROWS);
  const header = `| ${plot.kind === "time" ? "Time" : cell(result.columns[0]?.name ?? "")} | ${plot.series.map((s) => cell(s.name)).join(" | ")} |`;
  const rule = `|${" --- |".repeat(plot.series.length + 1)}`;
  const rows = picks.map((i) => {
    const first = plot.kind === "time" ? formatTime(plot.times[i] ?? 0) : (plot.labels[i] ?? "");
    return `| ${cell(first)} | ${plot.series.map((s) => cell(formatValue(s.values[i], s.unit))).join(" | ")} |`;
  });
  const more = picks.length < count ? `\n\n_${picks.length} of ${count} points._` : "";
  return `${heading}\n\n${header}\n${rule}\n${rows.join("\n")}${more}`;
}

/** Up to `most` indexes of `count`, evenly spread, the first and last included. */
export function sample(count: number, most: number): number[] {
  if (count <= most) return Array.from({ length: count }, (_, i) => i);
  const picks = new Set<number>();
  for (let k = 0; k < most; k++) picks.add(Math.round((k * (count - 1)) / (most - 1)));
  return [...picks].sort((a, b) => a - b);
}

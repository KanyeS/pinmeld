import { formatValue, headline, readView, toPlot } from "./chartModel";
import { metricsApi, rangeName } from "./metricsApi";

/**
 * A chart card for a board export: its name, range, latest value and lines. Null if the chart can't be read (deleted,
 * not shared, failing): the export then says so on the card.
 */
export async function chartCardItem(
  metricId: string,
  range: string,
): Promise<{ title: string; meta: string; body: string; chart: (number | null)[][] } | null> {
  try {
    const [metric, result] = await Promise.all([metricsApi.metric(metricId), metricsApi.query(metricId, range)]);
    const plot = toPlot(result, readView(metric.view).unit);
    const first = plot?.series[0];
    const latest = first ? headline(first).value : null;
    return {
      title: metric.name,
      meta: rangeName(range),
      body:
        first && latest !== null
          ? `Now ${formatValue(latest, first.unit)}${plot.series.length > 1 ? ` (${first.name})` : ""}`
          : "",
      chart: plot?.kind === "time" ? plot.series.map((s) => s.values) : [],
    };
  } catch {
    return null;
  }
}

import type { WikiLink } from "@pinmeld/docs/docMarkdown";
import { api } from "@/lib/api";
import { dateTime } from "@/lib/format";
import { queryClient } from "@/lib/query";
import { chartMarkdown } from "./chartExport";
import { readView } from "./chartModel";
import { metricQueries, metricsApi, rangeName, type Space } from "./metricsApi";

/**
 * Looks up a doc's charts for an export: live ones' numbers now, frozen ones' as they were. Returns each link's
 * Markdown, or null for one that can't be shown (deleted, not shared, failing): the export then keeps its name.
 */
export async function loadDocCharts(
  space: Space,
  docId: string,
  links: WikiLink[],
): Promise<(link: WikiLink) => string | null> {
  const found = new Map<string, string | null>();
  const metrics = links.some((l) => l.metric)
    ? await queryClient.fetchQuery(metricQueries.metrics(space)).catch(() => [])
    : [];
  await Promise.all(
    links.map(async (link) => {
      const key = keyOf(link);
      if (!key || found.has(key)) return;
      found.set(key, null);
      try {
        if (link.snapshotId) {
          const snapshot = await api.get("/api/metric-snapshots/{id}", {
            params: { path: { id: link.snapshotId }, query: { docId } },
          });
          const caption = `frozen ${dateTime(snapshot.takenAt)}`;
          found.set(
            key,
            chartMarkdown(link.alias ?? snapshot.name, caption, snapshot.result, readView(snapshot.view).unit),
          );
          return;
        }
        const metric = metrics.find((m) => m.name.toLowerCase() === link.metric?.toLowerCase());
        if (!metric) return;
        const range = link.range ?? metric.defaultRange;
        const result = await metricsApi.query(metric.id, range);
        const caption = `${rangeName(range)}, as of ${dateTime(result.fetchedAt)}`;
        found.set(key, chartMarkdown(link.alias ?? metric.name, caption, result, readView(metric.view).unit));
      } catch {
        // Left as its name.
      }
    }),
  );
  return (link) => {
    const key = keyOf(link);
    return key ? (found.get(key) ?? null) : null;
  };
}

const keyOf = (link: WikiLink) =>
  link.snapshotId
    ? `s:${link.snapshotId}|${link.alias ?? ""}`
    : link.metric
      ? `m:${link.metric.toLowerCase()}@${link.range ?? ""}|${link.alias ?? ""}`
      : null;

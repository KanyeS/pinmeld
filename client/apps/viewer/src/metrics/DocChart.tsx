import { QueryClientProvider, useMutation, useQuery } from "@tanstack/react-query";
import { Snowflake } from "lucide-react";
import { useMemo } from "react";
import { createRoot, type Root } from "react-dom/client";
import { api } from "@/lib/api";
import { dateTime } from "@/lib/format";
import { queryClient } from "@/lib/query";
import { useChartComments } from "./ChartComments";
import { readView } from "./chartModel";
import { MetricChart } from "./MetricChart";
import { type MetricSnapshot, metricQueries, metricsApi, rangeName, type Space } from "./metricsApi";

/** What a doc's charts need from the doc they're in. */
export interface DocChartContext {
  space: Space;
  /** The doc, so people who read it through a share from another organisation can see its frozen charts. */
  docId?: string;
  /** Set when the person can change the doc: live charts then offer to freeze. */
  freeze?: ((raw: string, snapshotId: string) => void) | undefined;
}

/**
 * Draws the charts in a rendered doc: `![[metric:Name@7d]]` live (found by name in the doc's space) and
 * `![[snapshot:id]]` frozen. Returns a function that takes them down again.
 */
export function mountDocCharts(root: HTMLElement, context: DocChartContext): () => void {
  const mounted: Root[] = [];
  for (const el of root.querySelectorAll<HTMLElement>(".doc-metric-embed")) {
    const name = el.dataset.metric;
    const snapshotId = el.dataset.snapshotId;
    const host = document.createElement("div");
    el.replaceChildren(host);
    const chart = createRoot(host);
    mounted.push(chart);
    chart.render(
      <QueryClientProvider client={queryClient}>
        {name ? (
          <LiveDocChart
            name={name}
            range={el.dataset.range || undefined}
            raw={el.dataset.raw ?? ""}
            context={context}
          />
        ) : (
          <SnapshotDocChart id={snapshotId ?? ""} docId={context.docId} />
        )}
      </QueryClientProvider>,
    );
  }
  return () => {
    // After this render: React doesn't like a root unmounted while it's rendering.
    queueMicrotask(() => {
      for (const chart of mounted) chart.unmount();
    });
  };
}

function LiveDocChart({
  name,
  range,
  raw,
  context,
}: {
  name: string;
  range?: string | undefined;
  raw: string;
  context: DocChartContext;
}) {
  const metrics = useQuery(metricQueries.metrics(context.space));
  const metric = metrics.data?.find((m) => m.name.toLowerCase() === name.toLowerCase());
  const shown = range ?? metric?.defaultRange ?? "7d";
  const result = useQuery({ ...metricQueries.result(metric?.id ?? "", shown), enabled: !!metric });
  const view = useMemo(() => readView(metric?.view), [metric?.view]);
  const { comments, popover } = useChartComments(metric?.id, !!metric?.canEdit);
  const freeze = useMutation({
    mutationFn: () => metricsApi.snapshot(metric?.id ?? "", shown),
    onSuccess: (snapshot) => context.freeze?.(raw, snapshot.id),
  });

  return (
    <div className="flex flex-col gap-2">
      <div className="flex items-center gap-2">
        <span className="min-w-0 flex-1 truncate font-medium" title={metric?.description ?? undefined}>
          {metric?.name ?? name}
        </span>
        <span className="text-xs text-muted-foreground">{rangeName(shown)}</span>
        {context.freeze && metric && (
          <button
            type="button"
            className="flex items-center gap-1 rounded px-1.5 py-0.5 text-xs text-muted-foreground hover:bg-muted hover:text-foreground disabled:opacity-50"
            title="Keep these numbers in the doc for good, and stop updating them"
            disabled={freeze.isPending || !result.data}
            onClick={() => freeze.mutate()}
          >
            <Snowflake className="size-3.5" />
            {freeze.isPending ? "Freezing…" : "Freeze"}
          </button>
        )}
      </div>
      {freeze.error && <p className="text-xs text-destructive">{freeze.error.message}</p>}
      {metrics.isSuccess && !metric ? (
        <p className="text-sm text-muted-foreground">
          There's no chart called “{name}” in this space. Make one on a board, or check the name.
        </p>
      ) : result.data ? (
        <MetricChart result={result.data} view={view} comments={comments} />
      ) : result.error || metrics.error ? (
        <p className="text-sm text-destructive">{(result.error ?? metrics.error)?.message}</p>
      ) : (
        <p className="text-sm text-muted-foreground">Loading…</p>
      )}
      {popover}
    </div>
  );
}

const snapshotQuery = (id: string, docId?: string) => ({
  queryKey: ["metric-snapshot", id, docId ?? null],
  queryFn: () => api.get("/api/metric-snapshots/{id}", { params: { path: { id }, query: docId ? { docId } : {} } }),
  staleTime: Infinity,
  retry: false,
});

function SnapshotDocChart({ id, docId }: { id: string; docId?: string | undefined }) {
  const snapshot = useQuery(snapshotQuery(id, docId));
  if (snapshot.error) return <p className="text-sm text-muted-foreground">This frozen chart can't be shown.</p>;
  if (!snapshot.data) return <p className="text-sm text-muted-foreground">Loading…</p>;
  return <FrozenChart snapshot={snapshot.data} />;
}

/** A frozen chart: its numbers as they were, and when. For guests too (share links carry them). */
export function FrozenChart({ snapshot }: { snapshot: MetricSnapshot }) {
  const view = useMemo(() => readView(snapshot.view), [snapshot.view]);
  return (
    <div className="flex flex-col gap-2">
      <div className="flex items-center gap-2">
        <span className="min-w-0 flex-1 truncate font-medium">{snapshot.name}</span>
        <span
          className="flex items-center gap-1 text-xs text-muted-foreground"
          title="Frozen: these numbers don't change"
        >
          <Snowflake className="size-3.5" />
          {dateTime(snapshot.takenAt)}
        </span>
      </div>
      <MetricChart result={snapshot.result} view={view} />
    </div>
  );
}

/** Draws a shared doc's frozen charts from what its share link sent. */
export function mountSharedCharts(root: HTMLElement, snapshots: MetricSnapshot[]): () => void {
  const mounted: Root[] = [];
  for (const el of root.querySelectorAll<HTMLElement>(".doc-metric-embed[data-snapshot-id]")) {
    const snapshot = snapshots.find((s) => s.id.toLowerCase() === el.dataset.snapshotId);
    if (!snapshot) {
      el.textContent = "A chart that isn't shared.";
      continue;
    }
    const host = document.createElement("div");
    el.replaceChildren(host);
    const chart = createRoot(host);
    mounted.push(chart);
    chart.render(<FrozenChart snapshot={snapshot} />);
  }
  return () => {
    queueMicrotask(() => {
      for (const chart of mounted) chart.unmount();
    });
  };
}

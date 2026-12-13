import { Button } from "@pinmeld/ui/components/button";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { useQuery } from "@tanstack/react-query";
import { LayoutDashboard } from "lucide-react";
import { useEffect, useState } from "react";
import { ErrorText } from "@/components/Layout";
import { type GrafanaDashboard, type GrafanaImport, metricQueries, metricsApi, type Space } from "./metricsApi";

/**
 * Picks a dashboard from a Grafana shared with the space, and imports it as a board of charts in `folder`. Shows nothing
 * unless the space has a Grafana source.
 */
export function GrafanaImportPicker({
  space,
  folder,
  busy,
  setBusy,
  onImported,
}: {
  space: Space;
  folder: string;
  busy: boolean;
  setBusy: (message: string | null) => void;
  onImported: (result: GrafanaImport) => void;
}) {
  const usable = useQuery(metricQueries.usable(space));
  const grafanas = (usable.data ?? []).filter((s) => s.kind === "grafana");
  const [sourceId, setSourceId] = useState("");
  const [search, setSearch] = useState("");
  const [typed, setTyped] = useState("");
  const [error, setError] = useState<Error | null>(null);
  useEffect(() => {
    const first = grafanas[0];
    if (!sourceId && first) setSourceId(first.id);
  }, [sourceId, grafanas]);
  useEffect(() => {
    const timer = setTimeout(() => setSearch(typed.trim()), 300);
    return () => clearTimeout(timer);
  }, [typed]);
  const dashboards = useQuery({
    queryKey: ["data-sources", space.orgId, "dashboards", space.projectId, sourceId, search],
    queryFn: () => metricsApi.dashboards(space, sourceId, search),
    enabled: !!sourceId,
    staleTime: 60_000,
    placeholderData: (previous) => previous,
  });

  if (grafanas.length === 0) return null;

  const pick = async (dashboard: GrafanaDashboard) => {
    setError(null);
    setBusy(`Importing “${dashboard.title}” from Grafana…`);
    try {
      onImported(await metricsApi.importDashboard(space, sourceId, dashboard.uid, folder));
    } catch (e) {
      setError(e as Error);
    } finally {
      setBusy(null);
    }
  };

  return (
    <section className="space-y-2 border-t pt-3">
      <h3 className="text-sm font-medium">Or a Grafana dashboard</h3>
      <p className="text-xs text-muted-foreground">
        It becomes a board: each panel a live chart where it was, asking Grafana as the panel did.
      </p>
      <div className="flex gap-2">
        {grafanas.length > 1 && (
          <NativeSelect
            aria-label="Grafana"
            value={sourceId}
            onChange={(e) => setSourceId(e.target.value)}
            className="w-40"
          >
            {grafanas.map((g) => (
              <NativeSelectOption key={g.id} value={g.id}>
                {g.name}
              </NativeSelectOption>
            ))}
          </NativeSelect>
        )}
        <Input
          aria-label="Find a dashboard"
          placeholder="Find a dashboard"
          value={typed}
          onChange={(e) => setTyped(e.target.value)}
        />
      </div>
      <ul className="max-h-48 space-y-0.5 overflow-y-auto">
        {dashboards.data?.map((d) => (
          <li key={d.uid}>
            <Button
              type="button"
              variant="ghost"
              disabled={busy}
              className="h-auto w-full justify-start gap-2 px-2 py-1.5 text-left font-normal"
              onClick={() => void pick(d)}
            >
              <LayoutDashboard className="size-4 shrink-0 text-muted-foreground" />
              <span className="truncate">{d.title}</span>
              {d.folder && <span className="ml-auto shrink-0 text-xs text-muted-foreground">{d.folder}</span>}
            </Button>
          </li>
        ))}
        {dashboards.data?.length === 0 && (
          <li className="px-2 py-1 text-sm text-muted-foreground">No dashboards{search ? " match" : ""}.</li>
        )}
      </ul>
      <ErrorText error={error ?? dashboards.error ?? usable.error} />
    </section>
  );
}

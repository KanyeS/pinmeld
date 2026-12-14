import type { SiteMapChecksResponse } from "@pinmeld/api";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { ListChecks } from "lucide-react";
import { useMemo } from "react";
import { ErrorText } from "@/components/Layout";
import { openItems } from "./checklists";
import { siteMapApi } from "./siteMapApi";
import type { Route } from "./siteMapModel";

/** How many open items an element shows before "and n more". */
const SHOWN_PER_ELEMENT = 4;

/**
 * The map's checklists at a glance: how many items are ticked, whether ticks reset with each run, and what's still to
 * check, by page and element.
 */
export function ChecklistReport({
  docId,
  data,
  routes,
  onShowRoute,
}: {
  docId: string;
  data: SiteMapChecksResponse | undefined;
  routes: Map<string, Route>;
  onShowRoute: (route: string) => void;
}) {
  const client = useQueryClient();
  const settings = useMutation({
    mutationFn: (resetEachRun: boolean) => siteMapApi.setCheckSettings(docId, resetEachRun),
    onSuccess: () => client.invalidateQueries({ queryKey: ["sitemaps", docId, "checks"] }),
  });
  const open = useMemo(() => openItems(data?.checks ?? []), [data]);
  if (!data) return null;
  const total = data.checks.length;
  const done = data.checks.filter((c) => c.done).length;

  return (
    <section className="flex flex-col gap-2">
      <div className="flex flex-wrap items-center gap-x-4 gap-y-1">
        <h2 className="flex items-center gap-1.5 font-semibold">
          <ListChecks className="size-4" />
          Checklists
        </h2>
        {total > 0 && (
          <span className="text-sm text-muted-foreground">
            {done} of {total} ticked{data.resetEachRun ? " on this run" : ""}
          </span>
        )}
        {data.canEdit && (
          <label className="ml-auto flex cursor-pointer items-center gap-2 text-sm">
            <Checkbox
              checked={data.resetEachRun}
              disabled={settings.isPending}
              onCheckedChange={(v) => settings.mutate(v)}
            />
            Untick everything for each new run
          </label>
        )}
      </div>
      <p className="text-xs text-muted-foreground">
        {data.resetEachRun
          ? "Each run starts with nothing ticked, so the checklists are gone through again; earlier runs keep their ticks."
          : "Ticks stay until someone unticks them, whatever runs come after."}
        {total === 0 &&
          " To start one, open a page in the Diagram tab and click any element in its layout, or choose it under Checklists."}
      </p>
      <ErrorText error={settings.error} />

      {total > 0 && open.length === 0 && <p className="text-sm">Everything is ticked.</p>}
      {open.length > 0 && (
        <ul className="flex flex-col gap-2 text-sm">
          {open.map((g) => (
            <li key={`${g.route} ${g.selector}`} className="rounded border p-2">
              <div className="flex flex-wrap items-baseline gap-x-2">
                {routes.has(g.route) ? (
                  <button
                    type="button"
                    className="font-mono text-xs text-primary hover:underline"
                    onClick={() => onShowRoute(g.route)}
                  >
                    {g.route}
                  </button>
                ) : (
                  <span className="font-mono text-xs text-muted-foreground" title="Not in this run">
                    {g.route}
                  </span>
                )}
                <span className="font-medium">{g.name}</span>
                <span className="ml-auto text-xs text-muted-foreground tabular-nums">
                  {g.total - g.items.length}/{g.total}
                </span>
              </div>
              <ul className="mt-1 list-disc pl-5 text-muted-foreground">
                {g.items.slice(0, SHOWN_PER_ELEMENT).map((c) => (
                  <li key={c.id}>{c.text}</li>
                ))}
                {g.items.length > SHOWN_PER_ELEMENT && (
                  <li className="list-none">and {g.items.length - SHOWN_PER_ELEMENT} more</li>
                )}
              </ul>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

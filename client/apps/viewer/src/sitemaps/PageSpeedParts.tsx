import type { SiteMapAuditResponse, SiteMapPageResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { cn } from "@pinmeld/ui/lib/utils";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Gauge, Search as SearchIcon } from "lucide-react";
import { ErrorText } from "@/components/Layout";
import { ApiError } from "@/lib/api";
import { formatBytes, timeAgo } from "@/lib/format";
import { useMe } from "@/lib/me";
import { formatValue } from "@/metrics/chartModel";
import type { PanelContext } from "./panelContext";
import { siteMapApi, siteMapQueries } from "./siteMapApi";

/** How a page did in Google's eyes: how fast it loaded, its search results, and its PageSpeed audits. */

export function Timing({ page }: { page: SiteMapPageResponse }) {
  const t = page.timing!;
  const ms = (v: number | null | undefined) => (typeof v === "number" ? `${(v / 1000).toFixed(2)} s` : "—");
  return (
    <section>
      <h3 className="mb-1 font-medium">How it loaded in the crawl</h3>
      <dl className="grid grid-cols-2 gap-x-3 gap-y-0.5 text-xs">
        <dt className="text-muted-foreground">First byte</dt>
        <dd>{ms(t.ttfb)}</dd>
        <dt className="text-muted-foreground">Content ready</dt>
        <dd>{ms(t.dcl)}</dd>
        <dt className="text-muted-foreground">Fully loaded</dt>
        <dd>{ms(t.load)}</dd>
        <dt className="text-muted-foreground">Transferred</dt>
        <dd>
          {typeof t.bytes === "number" ? formatBytes(t.bytes) : "—"} in {t.requests} requests
        </dd>
      </dl>
      <p className="mt-1 text-xs text-muted-foreground">
        Measured in the browser that mapped it, so its connection counts too.
      </p>
    </section>
  );
}

const SCORE_NAMES = [
  ["performance", "Performance"],
  ["accessibility", "Accessibility"],
  ["bestPractices", "Best practices"],
  ["seo", "SEO"],
] as const;

function scoreColour(score: number | null | undefined): string {
  if (typeof score !== "number") return "text-muted-foreground";
  return score >= 90
    ? "text-green-600 dark:text-green-400"
    : score >= 50
      ? "text-amber-600 dark:text-amber-400"
      : "text-red-600 dark:text-red-400";
}

/**
 * Google search over the last 28 days, from a Search Console property shared with the map's space: clicks,
 * impressions, and the searches people clicked it from. Shows nothing when no property covers the site.
 */
export function Search({ page, context }: { page: SiteMapPageResponse; context: PanelContext }) {
  const { me } = useMe();
  const search = useQuery({
    ...siteMapQueries.search(context.docId, page.url),
    enabled: me.features.dataSources === true,
  });
  if (!me.features.dataSources || (search.error instanceof ApiError && search.error.status === 404)) return null;
  const s = search.data;
  const n = (v: number | null | undefined, unit?: string) => (typeof v === "number" ? formatValue(v, unit) : "—");
  return (
    <section>
      <h3 className="mb-1 flex items-center gap-1.5 font-medium">
        <SearchIcon className="size-4" /> Google search
      </h3>
      {search.isPending && <p className="text-xs text-muted-foreground">Asking Search Console…</p>}
      <ErrorText error={search.error} />
      {s && (
        <>
          <div className="grid grid-cols-4 gap-2 text-center">
            {[
              ["Clicks", n(s.clicks)],
              ["Impressions", n(s.impressions)],
              ["Click rate", n(s.ctr, "%")],
              ["Position", typeof s.position === "number" ? s.position.toFixed(1) : "—"],
            ].map(([label, value]) => (
              <div key={label}>
                <div className="text-lg font-semibold">{value}</div>
                <div className="text-xs text-muted-foreground">{label}</div>
              </div>
            ))}
          </div>
          {s.queries.length > 0 && (
            <table className="mt-2 w-full text-xs">
              <thead className="text-left text-muted-foreground">
                <tr>
                  <th className="py-0.5 pr-2 font-medium">Searched for</th>
                  <th className="py-0.5 pr-2 text-right font-medium">Clicks</th>
                  <th className="py-0.5 text-right font-medium">Position</th>
                </tr>
              </thead>
              <tbody>
                {s.queries.map((q) => (
                  <tr key={q.query} className="border-t">
                    <td className="max-w-0 truncate py-0.5 pr-2" title={q.query}>
                      {q.query}
                    </td>
                    <td className="py-0.5 pr-2 text-right tabular-nums">{n(q.clicks)}</td>
                    <td className="py-0.5 text-right tabular-nums">
                      {typeof q.position === "number" ? q.position.toFixed(1) : "—"}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
          <p className="mt-1 text-xs text-muted-foreground">
            The last 28 days, from {s.source} (Search Console). Its numbers arrive two or three days late.
          </p>
        </>
      )}
    </section>
  );
}

/** PageSpeed Insights: Google runs Lighthouse on the public page. */
export function Audits({ page, context }: { page: SiteMapPageResponse; context: PanelContext }) {
  const client = useQueryClient();
  const audits = useQuery(siteMapQueries.audits(context.docId));
  const run = useMutation({
    mutationFn: (strategy: "mobile" | "desktop") => siteMapApi.audit(context.docId, page.url, strategy),
    onSuccess: () => client.invalidateQueries({ queryKey: siteMapQueries.audits(context.docId).queryKey }),
  });
  const latest = (strategy: string) => audits.data?.find((a) => a.url === page.url && a.strategy === strategy);
  const shown = [latest("mobile"), latest("desktop")].filter((a): a is SiteMapAuditResponse => !!a);

  return (
    <section>
      <h3 className="mb-1 flex items-center gap-1.5 font-medium">
        <Gauge className="size-4" /> Full audit
      </h3>
      {shown.map((a) => (
        <AuditResult key={a.id} audit={a} />
      ))}
      {context.canRun ? (
        <div className="flex flex-wrap items-center gap-2">
          {(["mobile", "desktop"] as const).map((s) => (
            <Button key={s} size="sm" variant="outline" disabled={run.isPending} onClick={() => run.mutate(s)}>
              {run.isPending && run.variables === s && <Spinner data-icon="inline-start" />}
              {latest(s) ? `Audit ${s} again` : `Audit ${s}`}
            </Button>
          ))}
        </div>
      ) : (
        shown.length === 0 && <p className="text-xs text-muted-foreground">Not audited yet.</p>
      )}
      {run.isPending && <p className="mt-1 text-xs text-muted-foreground">Lighthouse takes up to a minute…</p>}
      <ErrorText error={run.error} />
      <p className="mt-1 text-xs text-muted-foreground">
        PageSpeed Insights: Google loads the page itself, so it works only for public pages.
      </p>
    </section>
  );
}

function AuditResult({ audit }: { audit: SiteMapAuditResponse }) {
  const ms = (v: number | null | undefined) => (typeof v === "number" ? `${(v / 1000).toFixed(1)} s` : "—");
  return (
    <div className="mb-2 rounded border p-2 text-xs">
      <p className="mb-1 text-muted-foreground">
        {audit.strategy === "mobile" ? "Mobile" : "Desktop"} · {timeAgo(audit.createdAt)} by{" "}
        {audit.requestedBy.displayName}
      </p>
      <div className="grid grid-cols-4 gap-1 text-center">
        {SCORE_NAMES.map(([key, name]) => (
          <div key={key}>
            <div className={cn("text-lg font-semibold", scoreColour(audit.scores[key]))}>
              {audit.scores[key] ?? "—"}
            </div>
            <div className="text-[0.65rem] leading-tight text-muted-foreground">{name}</div>
          </div>
        ))}
      </div>
      <p className="mt-1">
        LCP {ms(audit.lab.lcpMs)} · CLS {audit.lab.cls?.toFixed(3) ?? "—"} · TBT{" "}
        {typeof audit.lab.tbtMs === "number" ? `${Math.round(audit.lab.tbtMs)} ms` : "—"}
      </p>
      {audit.field && (
        <p className="text-muted-foreground">
          Real visitors: LCP {ms(audit.field.lcpMs)} · INP{" "}
          {typeof audit.field.inpMs === "number" ? `${audit.field.inpMs} ms` : "—"} · CLS{" "}
          {audit.field.cls?.toFixed(2) ?? "—"}
          {audit.field.overall && ` (${audit.field.overall.toLowerCase()})`}
        </p>
      )}
    </div>
  );
}

import type { SiteMapFindingResponse, SiteMapRunDetailResponse, SiteMapRunResponse } from "@pinmeld/api";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { AlertTriangle, ExternalLink, Info, XCircle } from "lucide-react";
import { type ReactNode, useId, useMemo, useState } from "react";
import { ErrorText, Loading } from "@/components/Layout";
import { dateTime } from "@/lib/format";
import { siteMapQueries } from "./siteMapApi";
import { buildReport, compareRuns, type Route, type Severity } from "./siteMapModel";

const SEVERITY_ICONS: Record<Severity, ReactNode> = {
  error: <XCircle className="size-4 shrink-0 text-destructive" />,
  warning: <AlertTriangle className="size-4 shrink-0 text-amber-500" />,
  info: <Info className="size-4 shrink-0 text-muted-foreground" />,
};

/** Where a finding's pages are: on them, or linking to it. */
const LINKED_FROM = new Set(["broken", "deep", "leaves"]);

/**
 * The whole run at a glance: how many problems of each kind, the accessibility rules broken most widely, the pages
 * with most problems and the slowest; then every finding.
 */
export function SiteMapReport({
  detail,
  routes,
  onShow,
  checklists,
}: {
  detail: SiteMapRunDetailResponse;
  routes: Map<string, Route>;
  /** Shows a page's route in the diagram. */
  onShow: (url: string) => void;
  /** The map's checklists, after the numbers. */
  checklists?: ReactNode;
}) {
  const report = useMemo(() => buildReport(detail, routes), [detail, routes]);
  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <section className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-6">
        <Stat label="Pages" value={report.pages} />
        <Stat label="Routes" value={report.routes} />
        <Stat label="Errors" value={report.bySeverity.error} tone={report.bySeverity.error > 0 ? "error" : undefined} />
        <Stat
          label="Warnings"
          value={report.bySeverity.warning}
          tone={report.bySeverity.warning > 0 ? "warning" : undefined}
        />
        <Stat label="Checked by axe-core" value={`${report.checked}/${report.checked + report.unchecked}`} />
        <Stat
          label="Typical load"
          value={report.medianLoad === null ? "—" : `${(report.medianLoad / 1000).toFixed(1)} s`}
        />
      </section>

      {checklists}

      {report.rules.length > 0 && (
        <section>
          <h2 className="mb-2 font-semibold">Accessibility rules broken</h2>
          <table className="w-full text-sm">
            <thead className="text-left text-muted-foreground">
              <tr>
                <th className="py-1 pr-3 font-medium">Rule</th>
                <th className="py-1 pr-3 font-medium">Severity</th>
                <th className="py-1 font-medium">Pages</th>
              </tr>
            </thead>
            <tbody>
              {report.rules.map((f) => (
                <tr key={`${f.rule ?? f.title}${f.siteWide ? "|site-wide" : ""}`} className="border-t align-top">
                  <td className="py-1.5 pr-3">
                    {f.link ? (
                      <a href={f.link} target="_blank" rel="noopener noreferrer" className="hover:underline">
                        {f.title}
                      </a>
                    ) : (
                      f.title
                    )}
                    <span className="block font-mono text-xs text-muted-foreground">
                      {f.rule}
                      {f.siteWide && (
                        <span
                          className="ml-1.5 font-sans"
                          title="The same elements on most pages: a shared header, footer or pop-up. Fixing it once fixes every page."
                        >
                          · site-wide
                        </span>
                      )}
                    </span>
                  </td>
                  <td className="py-1.5 pr-3">
                    <span className="inline-flex items-center gap-1">
                      {SEVERITY_ICONS[f.severity]}
                      {f.detail?.split(":")[0]}
                    </span>
                  </td>
                  <td className="py-1.5">{f.pages.length}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </section>
      )}

      <div className="grid gap-6 md:grid-cols-2">
        {report.worst.length > 0 && (
          <section>
            <h2 className="mb-2 font-semibold">Pages with the most problems</h2>
            <ul className="flex flex-col gap-1 text-sm">
              {report.worst.map(({ page, counts }) => (
                <li key={page.url} className="flex items-center gap-2">
                  <button
                    type="button"
                    className="min-w-0 flex-1 truncate text-left text-primary hover:underline"
                    onClick={() => onShow(page.url)}
                  >
                    {page.url}
                  </button>
                  <span className="shrink-0 text-xs text-muted-foreground">
                    {counts.error > 0 && `${counts.error} ${counts.error === 1 ? "error" : "errors"}`}
                    {counts.error > 0 && counts.warning > 0 && ", "}
                    {counts.warning > 0 && `${counts.warning} ${counts.warning === 1 ? "warning" : "warnings"}`}
                  </span>
                </li>
              ))}
            </ul>
          </section>
        )}
        {report.slowest.length > 0 && (
          <section>
            <h2 className="mb-2 font-semibold">Slowest to load</h2>
            <ul className="flex flex-col gap-1 text-sm">
              {report.slowest.map((page) => (
                <li key={page.url} className="flex items-center gap-2">
                  <button
                    type="button"
                    className="min-w-0 flex-1 truncate text-left text-primary hover:underline"
                    onClick={() => onShow(page.url)}
                  >
                    {page.url}
                  </button>
                  <span className="shrink-0 text-xs text-muted-foreground">
                    {((page.timing?.load ?? 0) / 1000).toFixed(1)} s
                  </span>
                </li>
              ))}
            </ul>
            <p className="mt-1 text-xs text-muted-foreground">
              Timed in the browser that mapped the site. Run a full audit from a page's panel for Lighthouse's scores.
            </p>
          </section>
        )}
      </div>

      <section>
        <h2 className="mb-2 font-semibold">Everything found ({detail.findings.length})</h2>
        <Findings findings={detail.findings} onShow={onShow} />
      </section>
    </div>
  );
}

function Stat({ label, value, tone }: { label: string; value: ReactNode; tone?: "error" | "warning" | undefined }) {
  return (
    <div className="rounded-lg border p-3">
      <div
        className={cn(
          "text-2xl font-semibold",
          tone === "error" && "text-destructive",
          tone === "warning" && "text-amber-600 dark:text-amber-400",
        )}
      >
        {value}
      </div>
      <div className="text-xs text-muted-foreground">{label}</div>
    </div>
  );
}

export function Findings({ findings, onShow }: { findings: SiteMapFindingResponse[]; onShow?: (url: string) => void }) {
  if (findings.length === 0) return <p className="text-sm text-muted-foreground">No problems found.</p>;
  return (
    <ul className="flex flex-col gap-2">
      {findings.map((f, i) => (
        <li key={i} className="flex gap-2 rounded border p-3 text-sm">
          {SEVERITY_ICONS[f.severity]}
          <div className="min-w-0 flex-1">
            <p className="font-medium">
              {f.siteWide && (
                <span
                  className="mr-1.5 rounded bg-muted px-1.5 py-0.5 text-xs font-normal text-muted-foreground"
                  title="The same elements on most pages: a shared header, footer or pop-up. Fixing it once fixes every page."
                >
                  Site-wide
                </span>
              )}
              {f.title}
            </p>
            {f.url && (
              <span className="flex items-center gap-1">
                {onShow && f.kind !== "sitemap" ? (
                  <button
                    type="button"
                    className="min-w-0 truncate text-left text-primary hover:underline"
                    onClick={() => onShow(f.url!)}
                  >
                    {f.url}
                  </button>
                ) : (
                  <span className="min-w-0 truncate">{f.url}</span>
                )}
                <a
                  href={f.url}
                  target="_blank"
                  rel="noopener noreferrer"
                  aria-label="Open the page"
                  className="text-muted-foreground hover:text-foreground"
                >
                  <ExternalLink className="size-3.5" />
                </a>
              </span>
            )}
            {f.detail && <p className="text-muted-foreground">{f.detail}</p>}
            {f.link && (
              <a href={f.link} target="_blank" rel="noopener noreferrer" className="text-primary hover:underline">
                How to fix it
              </a>
            )}
            {f.pages.length > 0 && (
              <details className="mt-1 text-muted-foreground">
                <summary className="cursor-pointer">
                  {LINKED_FROM.has(f.kind) ? "Linked from" : "On"} {f.pages.length}{" "}
                  {f.pages.length === 1 ? "page" : "pages"}
                </summary>
                <ul className="mt-1">
                  {f.pages.map((p) => (
                    <li key={p} className="truncate">
                      {p}
                    </li>
                  ))}
                </ul>
              </details>
            )}
          </div>
        </li>
      ))}
    </ul>
  );
}

/** What changed since an earlier run: routes that appeared or went, pages that broke or were fixed, problems new and gone. */
export function RunCompare({
  docId,
  detail,
  runs,
}: {
  docId: string;
  detail: SiteMapRunDetailResponse;
  runs: SiteMapRunResponse[];
}) {
  const id = useId();
  const earlier = runs.filter((r) => r.startedAt < detail.run.startedAt && r.status !== "running");
  const [chosen, setChosen] = useState<string | null>(null);
  const otherId = chosen ?? earlier[0]?.id ?? null;
  const other = useQuery({ ...siteMapQueries.run(docId, otherId ?? ""), enabled: otherId !== null });
  const diff = useMemo(() => (other.data ? compareRuns(other.data, detail) : null), [other.data, detail]);

  if (earlier.length === 0)
    return <p className="text-sm text-muted-foreground">There's no earlier run to compare this one with.</p>;
  return (
    <div className="flex max-w-5xl flex-col gap-4 text-sm">
      <div className="flex flex-wrap items-center gap-2">
        <label htmlFor={`${id}-run`}>Compared with</label>
        <NativeSelect
          id={`${id}-run`}
          value={otherId ?? ""}
          onChange={(e) => setChosen(e.target.value)}
          className="w-auto"
        >
          {earlier.map((r) => (
            <NativeSelectOption key={r.id} value={r.id}>
              {dateTime(r.startedAt)} · {r.pageCount} pages
            </NativeSelectOption>
          ))}
        </NativeSelect>
      </div>
      <ErrorText error={other.error} />
      {!diff ? (
        <Loading />
      ) : (
        <div className="grid gap-6 md:grid-cols-2">
          <Changes title="New routes" items={diff.routesAdded} mono />
          <Changes title="Routes no longer reached" items={diff.routesGone} mono />
          <Changes title="Newly broken" items={diff.newlyBroken.map((p) => `${p.url} (${p.error ?? p.status})`)} />
          <Changes title="Fixed" items={diff.fixed.map((p) => p.url)} />
          <section className="md:col-span-2">
            <h2 className="mb-2 font-semibold">New problems ({diff.newFindings.length})</h2>
            <Findings findings={diff.newFindings} />
          </section>
          <section className="md:col-span-2">
            <h2 className="mb-2 font-semibold">Problems gone ({diff.resolvedFindings.length})</h2>
            <Findings findings={diff.resolvedFindings} />
          </section>
        </div>
      )}
    </div>
  );
}

function Changes({ title, items, mono = false }: { title: string; items: string[]; mono?: boolean }) {
  return (
    <section>
      <h2 className="mb-1 font-semibold">
        {title} ({items.length})
      </h2>
      {items.length === 0 ? (
        <p className="text-muted-foreground">None.</p>
      ) : (
        <ul className={cn("flex flex-col gap-0.5", mono && "font-mono text-xs")}>
          {items.slice(0, 100).map((i) => (
            <li key={i} className="truncate">
              {i}
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

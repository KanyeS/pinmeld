import type { SiteMapPageResponse, SiteMapRunDetailResponse, SiteMapRunResponse } from "@pinmeld/api";
import { Badge } from "@pinmeld/ui/components/badge";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuTrigger,
} from "@pinmeld/ui/components/dropdown-menu";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@pinmeld/ui/components/tabs";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { Download, ExternalLink, Network, RefreshCw, Trash2 } from "lucide-react";
import { useMemo, useState } from "react";
import { ConfirmButton } from "@/components/ConfirmButton";
import { ErrorText, Loading } from "@/components/Layout";
import { usePageTour } from "@/components/tour/usePageTour";
import { TitleRow } from "@/docs/doc-view/DocHeader";
import { save } from "@/docs/doc-view/docExports";
import { docsApi } from "@/lib/docsApi";
import { dateTime } from "@/lib/format";
import { queries } from "@/lib/queries";
import { navigate } from "@/lib/router";
import { useDocVisit } from "../docs/DocActivity";
import { ChecklistReport } from "./ChecklistReport";
import { countByRoute } from "./checklists";
import { OpenMapperButton } from "./OpenMapper";
import { PagePanel } from "./PagePanel";
import { PopupButtons } from "./Popups";
import type { PanelContext } from "./panelContext";
import { ScreenshotSwitch } from "./Screenshots";
import { ServerRunsButton, StopServerRunButton } from "./ServerRuns";
import { SiteMapDiagram } from "./SiteMapDiagram";
import { RunCompare, SiteMapReport } from "./SiteMapReport";
import { siteMapQueries } from "./siteMapApi";
import { SITE_MAP_EXPORTS, siteMapFile } from "./siteMapExport";
import { buildRoutes, countIssues, HEALTH_COLORS, HEALTH_LABELS, type Health, type Route, tally } from "./siteMapModel";

const STATUS_LABELS: Record<SiteMapRunResponse["status"], string> = {
  queued: "waiting for the server",
  running: "running",
  done: "done",
  stopped: "stopped",
  failed: "failed",
};

/**
 * A site map: the pages of a site reachable by following its links, as the extension found them in someone's browser.
 * Shows a run as a diagram of its pages' skeletons with their problems outlined, a report, what changed since an
 * earlier run, and its pages.
 */
export function SiteMapView({ orgId, docId }: { orgId: string; docId: string }) {
  const info = useQuery(queries.doc(docId));
  useDocVisit(docId); // counts in the doc's activity, shown on the graph
  const map = useQuery(siteMapQueries.map(docId));
  const [chosenRun, setChosenRun] = useState<string | null>(null);
  const [error, setError] = useState<Error | null>(null);
  const runId = chosenRun ?? map.data?.runs[0]?.id ?? null;
  const run = useQuery({ ...siteMapQueries.run(docId, runId ?? ""), enabled: runId !== null });
  usePageTour("sitemap", !!info.data && !!map.data);

  if (info.error || map.error) return <ErrorText error={info.error ?? map.error} />;
  if (!info.data || !map.data)
    return (
      <div className="p-6 xl:col-span-2">
        <Loading />
      </div>
    );

  const remove = async () => {
    try {
      await docsApi.delete(info.data.id, info.data.version);
      navigate(`/orgs/${orgId}/docs`);
    } catch (e) {
      setError(e as Error);
    }
  };

  return (
    <main className="w-full px-6 py-6 xl:col-span-2">
      <header className="flex flex-wrap items-center gap-2">
        <div className="min-w-0 flex-1 [&_.doc-title-input]:text-xl [&>div]:mt-0">
          <TitleRow info={info.data} canEdit={map.data.canRun && !!info.data.canManage} onError={setError} />
        </div>
        {map.data.startUrl && (
          <a
            href={map.data.startUrl}
            target="_blank"
            rel="noopener noreferrer"
            className="inline-flex items-center gap-1 text-sm text-muted-foreground hover:text-foreground"
          >
            {map.data.startUrl}
            <ExternalLink className="size-3.5" />
          </a>
        )}
        {map.data.canRun && map.data.startUrl && (
          <span className="contents" data-tour="sitemap-again">
            <OpenMapperButton
              link={{
                url: map.data.startUrl,
                orgId,
                map: { docId, title: info.data.title },
                projectId: info.data.projectId ?? null,
              }}
              label="Run again"
              icon={<RefreshCw data-icon="inline-start" />}
              title="Run this map again"
              firefoxHint={
                <>
                  In this browser, open {map.data.startUrl}, then choose <strong>Map this site</strong> in the Pinmeld
                  extension's menu and pick this map.
                </>
              }
            >
              <p>
                The Pinmeld extension maps {map.data.startUrl} again, as a new run of this map. The runs before it are
                kept, so the <strong>Changes</strong> tab shows what's different: routes added and gone, pages newly
                broken or fixed, and problems new and resolved.
              </p>
            </OpenMapperButton>
          </span>
        )}
        {map.data.canRun && map.data.startUrl && (
          <span className="contents" data-tour="sitemap-server">
            <ServerRunsButton docId={docId} />
          </span>
        )}
        {map.data.canRun && (
          <ScreenshotSwitch docId={docId} on={map.data.takeScreenshots ?? false} hide={map.data.screenshotHide} />
        )}
        {map.data.canRun && <PopupButtons docId={docId} selectors={map.data.dismissSelectors ?? []} />}
        {info.data.canManage && (
          <ConfirmButton
            title={`Delete "${info.data.title}"?`}
            description="Its runs are deleted with it. You can restore it from Deleted docs at the bottom of the sidebar."
            confirmLabel="Delete site map"
            onConfirm={() => void remove()}
          >
            <Trash2 />
          </ConfirmButton>
        )}
      </header>
      <ErrorText error={error} />

      {map.data.runs.length === 0 ? (
        <HowToRun canRun={map.data.canRun} empty />
      ) : (
        <>
          <div className="mt-3 flex flex-wrap items-center gap-2 text-sm">
            <NativeSelect
              aria-label="Run"
              value={runId ?? ""}
              onChange={(e) => setChosenRun(e.target.value)}
              className="w-auto"
            >
              {map.data.runs.map((r, i) => (
                <NativeSelectOption key={r.id} value={r.id}>
                  {i === 0 ? "Latest: " : ""}
                  {dateTime(r.startedAt)} · {r.pageCount} pages · {STATUS_LABELS[r.status]}
                  {r.onServer ? " · on the server" : ""}
                </NativeSelectOption>
              ))}
            </NativeSelect>
            {run.data && <RunLine run={run.data.run} docId={docId} canStop={map.data.canRun} />}
          </div>
          <ErrorText error={run.error} />
          {run.data?.run.status === "queued" ? (
            <p className="mt-6 text-sm text-muted-foreground">
              Waiting for the server's crawler to start this run. It maps one site at a time, so it may be finishing
              another.
            </p>
          ) : run.data ? (
            <RunDetail
              key={run.data.run.id}
              detail={run.data}
              runs={map.data.runs}
              context={{
                orgId,
                docId,
                mapTitle: info.data.title,
                projectId: info.data.projectId ?? null,
                featureId: info.data.featureId ?? null,
                canComment: info.data.canEdit,
                canRun: map.data.canRun,
                rules: map.data.routeRules,
              }}
            />
          ) : (
            <div className="mt-6">
              <Loading />
            </div>
          )}
          {map.data.canRun && <HowToRun canRun />}
        </>
      )}
    </main>
  );
}

function RunLine({ run, docId, canStop }: { run: SiteMapRunResponse; docId: string; canStop: boolean }) {
  const going = run.status === "running" || run.status === "queued";
  return (
    <span className="flex flex-wrap items-center gap-2 text-muted-foreground">
      {going && <Spinner />}
      {run.onServer ? <>on the server, for {run.startedBy.displayName}</> : <>by {run.startedBy.displayName}</>}
      {run.onServer && <Badge variant="secondary">server</Badge>}
      {run.capped && <Badge variant="secondary">stopped at {run.maxPages} pages</Badge>}
      {run.note && <span>· {run.note}</span>}
      {run.onServer && going && canStop && <StopServerRunButton docId={docId} run={run} />}
    </span>
  );
}

function HowToRun({ canRun, empty = false }: { canRun: boolean; empty?: boolean }) {
  return (
    <p className={cn("text-sm text-muted-foreground", empty ? "mt-6" : "mt-6 border-t pt-3")}>
      {empty ? "Nothing mapped yet. " : ""}
      {canRun
        ? "To map the site again, use Run again above, or open the site, click the Pinmeld toolbar button and choose Map this site. Pinmeld follows the site's links in your browser, signed in as you, and the Changes tab compares the runs. On the server runs it from Pinmeld's server instead, now or on a schedule."
        : "Someone who can edit this map runs it from the Pinmeld extension."}
    </p>
  );
}

const TABS = ["diagram", "report", "changes", "pages"];

function RunDetail({
  detail,
  runs,
  context,
}: {
  detail: SiteMapRunDetailResponse;
  runs: SiteMapRunResponse[];
  context: Omit<PanelContext, "runId" | "groups" | "startUrl">;
}) {
  const routes = useMemo(() => buildRoutes(detail), [detail]);
  const counts = tally(routes);
  // A link can open a tab: the extension's "See what changed" after a run goes to ?tab=changes.
  const [tab, setTab] = useState(() => {
    const asked = new URLSearchParams(window.location.search).get("tab");
    return asked && TABS.includes(asked) ? asked : "diagram";
  });
  const [selected, setSelected] = useState<string | null>(
    () => [...routes.values()].find((r) => r.isStart)?.route ?? null,
  );
  const [focusSeq, setFocusSeq] = useState(0);
  // The start page's panel shows at first, but its links are lit only once someone picks a card.
  const [picked, setPicked] = useState(false);
  const select = (route: string | null) => {
    setSelected(route);
    setPicked(true);
  };
  const jump = (route: string) => {
    select(route);
    setFocusSeq((n) => n + 1);
  };
  const show = (url: string) => {
    const page = detail.pages.find((p) => p.url === url);
    if (!page) return;
    setTab("diagram");
    jump(page.route);
  };
  const problems = detail.findings.filter((f) => f.severity !== "info").length;
  const checks = useQuery(siteMapQueries.checks(context.docId, detail.run.id));
  const checkCounts = useMemo(() => countByRoute(checks.data?.checks ?? []), [checks.data]);
  const showRoute = (route: string) => {
    if (!routes.has(route)) return;
    setTab("diagram");
    jump(route);
  };

  return (
    <Tabs value={tab} onValueChange={(v) => setTab(String(v))} className="mt-4">
      <div className="mb-3 flex flex-wrap items-center gap-2">
        <TabsList variant="line">
          <TabsTrigger value="diagram">
            <Network data-icon="inline-start" />
            Diagram
          </TabsTrigger>
          <TabsTrigger value="report">Report {detail.findings.length > 0 && `(${problems})`}</TabsTrigger>
          <TabsTrigger value="changes">Changes</TabsTrigger>
          <TabsTrigger value="pages">Pages ({detail.pages.length})</TabsTrigger>
        </TabsList>
        <ExportMenu detail={detail} routes={routes} title={context.mapTitle} />
      </div>

      <TabsContent value="diagram">
        <Legend counts={counts} total={routes.size} />
        <div className="mt-2 grid gap-4 lg:grid-cols-[1fr_24rem]">
          <SiteMapDiagram
            routes={routes}
            selected={selected}
            highlight={picked}
            focusSeq={focusSeq}
            onSelect={select}
            checks={checkCounts}
          />
          <PagePanel
            route={selected ? (routes.get(selected) ?? null) : null}
            routes={routes}
            context={{ ...context, runId: detail.run.id, groups: detail.run.groups, startUrl: detail.run.startUrl }}
            onSelect={jump}
          />
        </div>
      </TabsContent>

      <TabsContent value="report">
        <SiteMapReport
          detail={detail}
          routes={routes}
          onShow={show}
          checklists={
            <ChecklistReport docId={context.docId} data={checks.data} routes={routes} onShowRoute={showRoute} />
          }
        />
      </TabsContent>

      <TabsContent value="changes">
        <RunCompare docId={context.docId} detail={detail} runs={runs} />
      </TabsContent>

      <TabsContent value="pages">
        <PagesList detail={detail} onShow={show} />
      </TabsContent>
    </Tabs>
  );
}

/** Downloads the run: a sitemap.xml for search engines, its pages or problems as CSV, a Mermaid diagram, or all of it. */
function ExportMenu({
  detail,
  routes,
  title,
}: {
  detail: SiteMapRunDetailResponse;
  routes: Map<string, Route>;
  title: string;
}) {
  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        className="ml-auto inline-flex items-center gap-1.5 rounded-md border px-2.5 py-1 text-sm hover:bg-muted"
        aria-label="Export this run"
      >
        <Download className="size-3.5" aria-hidden />
        Export
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="w-72">
        <DropdownMenuLabel>Export this run</DropdownMenuLabel>
        {SITE_MAP_EXPORTS.map((e) => (
          <DropdownMenuItem
            key={e.format}
            onClick={() => {
              const file = siteMapFile(e.format, detail, routes, title);
              save(new Blob([file.text], { type: `${file.type};charset=utf-8` }), file.name);
            }}
          >
            <span className="flex flex-col">
              <span>{e.label}</span>
              <span className="text-xs text-muted-foreground">{e.hint}</span>
            </span>
          </DropdownMenuItem>
        ))}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

function Legend({ counts, total }: { counts: Record<Health, number>; total: number }) {
  return (
    <p className="flex flex-wrap items-center gap-x-4 gap-y-1 text-sm text-muted-foreground">
      <span>{total} routes</span>
      {(Object.keys(counts) as Health[])
        .filter((h) => counts[h] > 0)
        .map((h) => (
          <span key={h} className="inline-flex items-center gap-1.5">
            <span aria-hidden className="size-2.5 rounded-full" style={{ background: HEALTH_COLORS[h] }} />
            {HEALTH_LABELS[h]}: {counts[h]}
          </span>
        ))}
    </p>
  );
}

function PagesList({ detail, onShow }: { detail: SiteMapRunDetailResponse; onShow: (url: string) => void }) {
  return (
    <div className="overflow-x-auto">
      <table className="w-full text-sm">
        <thead className="text-left text-muted-foreground">
          <tr>
            <th className="py-1 pr-3 font-medium">Page</th>
            <th className="py-1 pr-3 font-medium">Route</th>
            <th className="py-1 pr-3 font-medium">Clicks</th>
            <th className="py-1 pr-3 font-medium">Status</th>
            <th className="py-1 pr-3 font-medium">Problems</th>
            <th className="py-1 pr-3 font-medium">Load</th>
            <th className="py-1 font-medium">Links</th>
          </tr>
        </thead>
        <tbody>
          {detail.pages.map((p) => (
            <tr key={p.url} className="border-t align-top">
              <td className="max-w-md py-1.5 pr-3">
                <button
                  type="button"
                  className="block max-w-full truncate text-left hover:underline"
                  onClick={() => onShow(p.url)}
                >
                  {p.title || p.url}
                </button>
                <span className="block truncate text-xs text-muted-foreground">{p.url}</span>
              </td>
              <td className="py-1.5 pr-3 font-mono text-xs">{p.route}</td>
              <td className="py-1.5 pr-3">{p.depth}</td>
              <td className={cn("py-1.5 pr-3", (p.error || (p.status ?? 0) >= 400) && "text-destructive")}>
                {p.error ? "Didn't load" : (p.status ?? "—")}
              </td>
              <td className="py-1.5 pr-3">
                <ProblemCount page={p} />
              </td>
              <td className="py-1.5 pr-3">
                {typeof p.timing?.load === "number" ? `${(p.timing.load / 1000).toFixed(1)} s` : "—"}
              </td>
              <td className="py-1.5">{p.links.length}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function ProblemCount({ page }: { page: SiteMapPageResponse }) {
  const c = countIssues(page);
  if (c.error + c.warning === 0) return <span className="text-muted-foreground">—</span>;
  return (
    <span>
      {c.error > 0 && (
        <span className="text-destructive">
          {c.error} {c.error === 1 ? "error" : "errors"}
        </span>
      )}
      {c.error > 0 && c.warning > 0 && ", "}
      {c.warning > 0 && (
        <span className="text-amber-600 dark:text-amber-400">
          {c.warning} {c.warning === 1 ? "warning" : "warnings"}
        </span>
      )}
    </span>
  );
}

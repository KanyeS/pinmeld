import type { SiteMapAuditResponse, SiteMapPageResponse, SiteMapRouteRule } from "@pinmeld/api";
import { elementOnPageUrl } from "@pinmeld/overlay";
import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuTrigger,
} from "@pinmeld/ui/components/dropdown-menu";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { cn } from "@pinmeld/ui/lib/utils";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Crosshair, ExternalLink, Gauge, MessageSquarePlus, Search as SearchIcon } from "lucide-react";
import { useMemo, useState } from "react";
import { useMe } from "@/App";
import { ErrorText } from "@/components/Layout";
import { ApiError } from "@/lib/api";
import { formatBytes, timeAgo } from "@/lib/format";
import { formatValue } from "@/metrics/chartModel";
import { PageChecklists } from "./Checklists";
import { bySelector, type CheckTarget, countBySelector, targetOf } from "./checklists";
import { type CommentTarget, IssueCommentDialog } from "./IssueCommentDialog";
import { PageScreenshot } from "./Screenshots";
import { SkeletonView } from "./Skeleton";
import { siteMapApi, siteMapQueries } from "./siteMapApi";
import {
  DEEP_CLICKS,
  HEALTH_LABELS,
  lastPart,
  type PageIssue,
  pageAddresses,
  pageIssues,
  type Route,
  SEVERITY_COLORS,
} from "./siteMapModel";

export interface PanelContext {
  orgId: string;
  docId: string;
  runId: string;
  mapTitle: string;
  /** The map's product, where comments go by default; null when the map is in General. */
  projectId: string | null;
  featureId: string | null;
  /** Commenters and above: they comment and say which pages are one route. */
  canComment: boolean;
  /** Whether they can run the map, and audit its pages (not in the demo). */
  canRun: boolean;
  /** People's rules for which parts of the site's addresses are slugs. */
  rules: SiteMapRouteRule[];
  /** The routes the run learned are followed by a slug. */
  groups: string[];
  /** The run's start address, as it was given (with its query, if it had one). */
  startUrl: string;
}

/** The chosen route: its page drawn large with its problems, how it loaded, its audits, and where it links. */
export function PagePanel({
  route,
  routes,
  context,
  onSelect,
}: {
  route: Route | null;
  routes: Map<string, Route>;
  context: PanelContext;
  onSelect: (route: string) => void;
}) {
  if (!route)
    return (
      <aside className="text-sm text-muted-foreground">
        Click a page in the diagram to see its layout and problems. Drag to move around, scroll to zoom. Red outlines
        are errors, amber warnings.
      </aside>
    );
  return <RoutePanel key={route.route} route={route} routes={routes} context={context} onSelect={onSelect} />;
}

function RoutePanel({
  route,
  routes,
  context,
  onSelect,
}: {
  route: Route;
  routes: Map<string, Route>;
  context: PanelContext;
  onSelect: (route: string) => void;
}) {
  const [url, setUrl] = useState(route.shown?.url ?? null);
  const listed = route.pages.find((p) => p.url === url) ?? route.shown;
  // Pages other than the one shown for the route come without their skeleton: fetch it.
  const full = useQuery({
    ...siteMapQueries.page(context.docId, context.runId, listed?.url ?? ""),
    enabled: !!listed && !listed.skeleton && !listed.error,
  });
  const page = full.data ?? listed;
  const addresses = useMemo(
    () => (page ? pageAddresses(page.url, routes.values(), context.startUrl) : []),
    [page, routes, context.startUrl],
  );

  return (
    <aside className="flex max-h-[70vh] flex-col gap-3 overflow-y-auto pr-1 text-sm">
      <div>
        <h2 className="font-mono text-base font-semibold break-all">{route.route}</h2>
        <p className="text-muted-foreground">
          {HEALTH_LABELS[route.health]}
          {route.depth !== null &&
            ` · ${route.depth === 0 ? "the start page" : `${route.depth} clicks from the start`}`}
          {route.depth !== null && route.depth > DEEP_CLICKS && " (hard to find)"}
        </p>
      </div>
      {context.canComment && <RouteGrouping route={route.route} context={context} />}
      {route.pages.length > 1 && (
        <NativeSelect aria-label="Page" value={url ?? ""} onChange={(e) => setUrl(e.target.value)}>
          {route.pages.map((p) => (
            <NativeSelectOption key={p.url} value={p.url}>
              {p.url}
            </NativeSelectOption>
          ))}
        </NativeSelect>
      )}
      {page ? (
        <PageDetail route={route.route} page={page} addresses={addresses} loading={full.isLoading} context={context} />
      ) : (
        <p className="text-muted-foreground">
          Linked to, but not opened: the crawl opens a few pages of each route, and stops at its page limit.
        </p>
      )}
      <RouteLinks title="Links to" list={route.out} routes={routes} onSelect={onSelect} />
      <RouteLinks title="Linked from" list={route.in} routes={routes} onSelect={onSelect} />
    </aside>
  );
}

/**
 * Whether the pages under this route's parent are one route or each their own, and a way to change it: kept as a rule on
 * the map, so it applies to every run, this one included, and to the next crawl's limits.
 */
function RouteGrouping({ route, context }: { route: string; context: PanelContext }) {
  const queryClient = useQueryClient();
  const save = useMutation({
    mutationFn: (rules: SiteMapRouteRule[]) => siteMapApi.setRouteRules(context.docId, rules),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ["sitemaps", context.docId] }),
  });
  const last = lastPart(route);
  if (!last) return null;
  const { parent, placeholder } = last;
  const rule = context.rules.find((r) => r.parent === parent);
  const shown = parent === "/" ? "/" : `${parent}/`;
  const set = (group: boolean | null) =>
    save.mutate([...context.rules.filter((r) => r.parent !== parent), ...(group === null ? [] : [{ parent, group }])]);

  let text: string;
  let action: { label: string; group: boolean | null };
  if (rule) {
    text = rule.group
      ? `The pages under ${shown} are one route, by a rule on this map.`
      : `The pages under ${shown} are each their own route, by a rule on this map.`;
    action = { label: "Undo", group: null };
  } else if (placeholder) {
    text = context.groups.includes(parent)
      ? `Grouped because many addresses under ${shown} differ only here.`
      : `Grouped because this part of the address looks like an id.`;
    action = { label: "Show separately", group: false };
  } else {
    text = "";
    action = { label: `Group ${shown}… as one route`, group: true };
  }

  return (
    <div className="flex flex-wrap items-center gap-x-2 gap-y-1 text-xs text-muted-foreground">
      {text && <span>{text}</span>}
      <Button
        variant="outline"
        size="xs"
        disabled={save.isPending}
        onClick={() => set(action.group)}
        title={
          action.group === true
            ? `Treat the part after ${shown} as a slug: its pages become one route, and the next crawl opens only a few of them.`
            : undefined
        }
      >
        {save.isPending && <Spinner data-icon="inline-start" />}
        {action.label}
      </Button>
      <ErrorText error={save.error} />
    </div>
  );
}

function PageDetail({
  route,
  page,
  addresses,
  loading,
  context,
}: {
  route: string;
  page: SiteMapPageResponse;
  /** The full addresses the page was found at, when links to it had a query. */
  addresses: string[];
  loading: boolean;
  context: PanelContext;
}) {
  const issues = pageIssues(page);
  const [selected, setSelected] = useState<string | null>(null);
  const [commenting, setCommenting] = useState<CommentTarget | null>(null);
  const checks = useQuery(siteMapQueries.checks(context.docId, context.runId));
  const [picked, setPicked] = useState<CheckTarget | null>(null);
  const marks = useMemo(() => countBySelector(bySelector(checks.data?.checks ?? [], route)), [checks.data, route]);
  const [view, setView] = useState<"layout" | "screenshot">("layout");

  return (
    <>
      <div>
        <a
          href={page.url}
          target="_blank"
          rel="noopener noreferrer"
          className="inline-flex max-w-full items-center gap-1 font-medium hover:underline"
        >
          <span className="truncate">{page.title || page.url}</span>
          <ExternalLink className="size-3.5 shrink-0" />
        </a>
        <p className="text-xs text-muted-foreground">
          {page.error ?? (page.status ? `HTTP ${page.status}` : "Loaded")}
          {page.finalUrl && ` · went to ${page.finalUrl}`}
        </p>
      </div>

      {page.screenshot && (
        <fieldset className="flex gap-1" aria-label="Show the page as">
          {(["layout", "screenshot"] as const).map((v) => (
            <Button
              key={v}
              size="xs"
              variant={view === v ? "secondary" : "ghost"}
              aria-pressed={view === v}
              onClick={() => setView(v)}
            >
              {v === "layout" ? "Layout" : "Screenshot"}
            </Button>
          ))}
        </fieldset>
      )}

      {page.screenshot && view === "screenshot" ? (
        <PageScreenshot docId={context.docId} runId={context.runId} url={page.url} size={page.screenshot} />
      ) : page.skeleton ? (
        <div className="max-h-[28rem] shrink-0 overflow-y-auto rounded-md border bg-muted/30 p-1">
          <SkeletonView
            skeleton={page.skeleton}
            issues={issues}
            selected={selected}
            label={`Layout of ${page.url}`}
            checks={marks}
            picked={picked?.selector ?? null}
            onPick={
              checks.data?.canEdit || marks.size > 0
                ? (block) => {
                    const target = targetOf(block);
                    if (target && (checks.data?.canEdit || marks.has(target.selector)))
                      setPicked(picked?.selector === target.selector ? null : target);
                  }
                : undefined
            }
          />
        </div>
      ) : loading ? (
        <Spinner />
      ) : null}

      {page.axeError && (
        <p className="rounded-md bg-amber-500/10 p-2 text-xs">
          axe-core couldn't check this page ({page.axeError}), so only the skeleton's own checks are listed.
        </p>
      )}

      <section>
        <h3 className="mb-1 font-medium">Problems ({issues.length})</h3>
        {issues.length === 0 ? (
          <p className="text-muted-foreground">{page.error ? "The page didn't load." : "None found."}</p>
        ) : (
          <ul className="flex flex-col gap-1">
            {issues.map((issue) => (
              <IssueItem
                key={issue.key}
                issue={issue}
                selected={selected === issue.key}
                onSelect={() => setSelected(selected === issue.key ? null : issue.key)}
                pageUrl={page.finalUrl ?? page.url}
                addresses={page.finalUrl ? [] : addresses}
                onComment={
                  context.canComment
                    ? (element) => setCommenting({ page, issue, element, width: page.skeleton?.w ?? 1280 })
                    : null
                }
              />
            ))}
          </ul>
        )}
      </section>

      {!page.error && (
        <PageChecklists
          docId={context.docId}
          route={route}
          page={page}
          data={checks.data}
          onRun={context.runId}
          picked={picked}
          onPick={setPicked}
        />
      )}
      <ErrorText error={checks.error} />

      {page.timing && <Timing page={page} />}
      {!page.error && <Search page={page} context={context} />}
      {!page.error && <Audits page={page} context={context} />}

      {commenting && <IssueCommentDialog target={commenting} context={context} onClose={() => setCommenting(null)} />}
    </>
  );
}

function IssueItem({
  issue,
  selected,
  onSelect,
  pageUrl,
  addresses,
  onComment,
}: {
  issue: PageIssue;
  selected: boolean;
  onSelect: () => void;
  pageUrl: string;
  addresses: string[];
  onComment: ((element: number) => void) | null;
}) {
  const located = issue.elements.some((e) => e.box);
  return (
    <li className={cn("rounded border p-2", selected && "border-primary bg-primary/5")}>
      <div className="flex items-start gap-2">
        <span
          aria-hidden
          className="mt-1.5 size-2 shrink-0 rounded-full"
          style={{ background: SEVERITY_COLORS[issue.severity] }}
        />
        <button
          type="button"
          className="min-w-0 flex-1 text-left"
          onClick={onSelect}
          aria-pressed={selected}
          title={located ? "Show it in the layout" : undefined}
        >
          <span className="block font-medium">{issue.title}</span>
          <span className="block text-xs text-muted-foreground">
            {issue.severity === "error" ? "Error" : issue.severity === "warning" ? "Warning" : "Note"} · {issue.detail}
          </span>
        </button>
        {onComment && (
          <Button
            variant="ghost"
            size="icon"
            className="size-7 shrink-0"
            aria-label="Comment on this"
            title="Comment on this"
            onClick={() => onComment(0)}
          >
            <MessageSquarePlus />
          </Button>
        )}
      </div>
      {selected && (
        <div className="mt-1.5 flex flex-col gap-1 pl-4 text-xs">
          {issue.link && (
            <a href={issue.link} target="_blank" rel="noopener noreferrer" className="text-primary hover:underline">
              How to fix it
            </a>
          )}
          {issue.elements.slice(0, 5).map((e, i) => (
            <div key={i} className="flex items-center gap-1">
              <code className="min-w-0 flex-1 truncate rounded bg-muted px-1 py-0.5" title={e.text}>
                {e.selector ?? e.text}
              </code>
              {e.selector && <GoTo selector={e.selector} pageUrl={pageUrl} addresses={addresses} />}
              {onComment && e.selector && (
                <Button variant="link" size="xs" onClick={() => onComment(i)}>
                  Comment
                </Button>
              )}
            </div>
          ))}
        </div>
      )}
    </li>
  );
}

const GO_TO_HINT = "Opens the page, scrolled to this element and outlined (with the Pinmeld extension)";

/**
 * Opens the live page at the element. A page kept without its query but found with one (`/watch?v=…`) is offered at
 * each address it was found at: the element may be on some of them only.
 */
function GoTo({ selector, pageUrl, addresses }: { selector: string; pageUrl: string; addresses: string[] }) {
  if (addresses.length <= 1) {
    return (
      <Button
        variant="link"
        size="xs"
        render={
          <a href={elementOnPageUrl(addresses[0] ?? pageUrl, selector)} target="_blank" rel="noopener noreferrer" />
        }
        title={GO_TO_HINT}
      >
        <Crosshair />
        Go to
      </Button>
    );
  }
  return (
    <DropdownMenu>
      <DropdownMenuTrigger render={<Button variant="link" size="xs" title={GO_TO_HINT} />}>
        <Crosshair />
        Go to…
      </DropdownMenuTrigger>
      <DropdownMenuContent className="max-w-96">
        <DropdownMenuLabel>Found at {addresses.length} addresses</DropdownMenuLabel>
        {addresses.map((address) => (
          <DropdownMenuItem
            key={address}
            render={<a href={elementOnPageUrl(address, selector)} target="_blank" rel="noopener noreferrer" />}
          >
            <span className="truncate font-mono text-xs" title={address}>
              {shortAddress(address)}
            </span>
          </DropdownMenuItem>
        ))}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

/** An address without its origin: the path and query are what tell a page's addresses apart. */
function shortAddress(address: string): string {
  const url = new URL(address);
  return url.pathname + url.search + url.hash;
}

function Timing({ page }: { page: SiteMapPageResponse }) {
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
function Search({ page, context }: { page: SiteMapPageResponse; context: PanelContext }) {
  const { me } = useMe();
  const search = useQuery({ ...siteMapQueries.search(context.docId, page.url), enabled: me.features.dataSources });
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
function Audits({ page, context }: { page: SiteMapPageResponse; context: PanelContext }) {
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

/** Routes a route links to (or from), to jump to. */
function RouteLinks({
  title,
  list,
  routes,
  onSelect,
}: {
  title: string;
  list: Set<string>;
  routes: Map<string, Route>;
  onSelect: (route: string) => void;
}) {
  if (list.size === 0) return null;
  return (
    <div>
      <h3 className="mb-1 font-medium">
        {title} ({list.size})
      </h3>
      <ul className="flex flex-col gap-0.5">
        {[...list].sort().map((r) => (
          <li key={r}>
            <button
              type="button"
              className="max-w-full truncate text-left text-primary hover:underline"
              onClick={() => onSelect(r)}
            >
              {r}
            </button>
            {routes.get(r)?.health === "broken" && (
              <Badge variant="destructive" className="ml-1">
                broken
              </Badge>
            )}
          </li>
        ))}
      </ul>
    </div>
  );
}

import "@xyflow/react/dist/style.css";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { cn } from "@pinmeld/ui/lib/utils";
import {
  Background,
  Controls,
  type Edge,
  Handle,
  MarkerType,
  MiniMap,
  type Node,
  type NodeProps,
  Panel,
  Position,
  ReactFlow,
  ReactFlowProvider,
  useReactFlow,
} from "@xyflow/react";
import { House, ListChecks, Search, X } from "lucide-react";
import { memo, useEffect, useId, useMemo, useState } from "react";
import { GraphPane } from "@/components/graph/GraphPane";
import type { CheckCount } from "./checklists";
import { SkeletonView } from "./Skeleton";
import {
  CARD_HEIGHT,
  CARD_WIDTH,
  GRAPH_FROM_ROUTES,
  layoutRoutes,
  routeEdges,
  type SiteMapLayout,
} from "./siteMapLayout";
import { HEALTH_COLORS, HEALTH_LABELS, pageIssues, type Route, searchRoutes } from "./siteMapModel";

type CardData = { route: Route; dimmed: boolean; checks: CheckCount | null };

/** Opens on the start page at a size cards can be read; the fit button shows the whole site. */
const START_VIEW = { x: 24, y: 24, zoom: 0.8 };
type CardNode = Node<CardData, "page">;

/**
 * The site as a diagram: a card per route, drawn as its page's skeleton with problems outlined, laid out left to right
 * by clicks from the start page, with arrows for the links between them. Like a board, but laid out for you.
 */
export function SiteMapDiagram(props: {
  routes: Map<string, Route>;
  selected: string | null;
  /** Light the selected card's links and fade the rest. */
  highlight: boolean;
  focusSeq: number;
  onSelect: (route: string | null) => void;
  /** How far each route's checklists have got. */
  checks?: Map<string, CheckCount>;
}) {
  return (
    <ReactFlowProvider>
      <Diagram {...props} />
    </ReactFlowProvider>
  );
}

function Diagram({
  routes,
  selected,
  highlight,
  focusSeq,
  onSelect,
  checks,
}: {
  routes: Map<string, Route>;
  selected: string | null;
  /** Light the selected card's links and fade the rest. */
  highlight: boolean;
  focusSeq: number;
  onSelect: (route: string | null) => void;
  checks?: Map<string, CheckCount>;
}) {
  const [allLinks, setAllLinks] = useState(false);
  const [layout, setLayout] = useState<SiteMapLayout>(() => {
    const stored = localStorage.getItem(LAYOUT_KEY);
    if (stored === "columns" || stored === "paths" || stored === "graph") return stored;
    return routes.size > GRAPH_FROM_ROUTES ? "graph" : "paths";
  });
  const chooseLayout = (l: SiteMapLayout) => {
    setLayout(l);
    localStorage.setItem(LAYOUT_KEY, l);
  };
  const [query, setQuery] = useState("");
  const found = useMemo(() => searchRoutes(routes, query), [routes, query]);
  const foundSet = useMemo(() => (query.trim() ? new Set(found.map((r) => r.route)) : null), [found, query]);
  const placed = useMemo(() => layoutRoutes(routes, layout), [routes, layout]);
  // On the graph: the route to glide to, asked for again each time (seq).
  const [graphFocus, setGraphFocus] = useState<{ id: string; seq: number } | null>(null);
  const goTo = (route: string) => {
    onSelect(route);
    if (layout === "graph") {
      setGraphFocus((f) => ({ id: route, seq: (f?.seq ?? 0) + 1 }));
      return;
    }
    const at = placed.find((p) => p.route === route);
    if (at)
      void flow.setCenter(at.x + CARD_WIDTH / 2, at.y + CARD_HEIGHT / 2, {
        zoom: Math.max(flow.getZoom(), 0.8),
        duration: 400,
      });
  };
  const links = useMemo(() => routeEdges(routes, placed, allLinks), [routes, placed, allLinks]);
  const flow = useReactFlow();

  const near = useMemo(() => {
    if (!selected || !highlight) return null;
    const r = routes.get(selected);
    return new Set([selected, ...(r?.out ?? []), ...(r?.in ?? [])]);
  }, [routes, selected, highlight]);

  const nodes: CardNode[] = useMemo(
    () =>
      placed.map((p) => ({
        id: p.route,
        type: "page",
        position: { x: p.x, y: p.y },
        width: CARD_WIDTH,
        height: CARD_HEIGHT,
        selected: p.route === selected,
        draggable: true,
        data: {
          route: routes.get(p.route)!,
          dimmed: foundSet !== null ? !foundSet.has(p.route) : near !== null && !near.has(p.route),
          checks: checks?.get(p.route) ?? null,
        },
      })),
    [placed, routes, selected, near, checks, foundSet],
  );

  const edges: Edge[] = useMemo(
    () =>
      links.map((l) => {
        const on = near !== null && (l.source === selected || l.target === selected);
        const colour = on ? "var(--color-primary)" : undefined;
        return {
          id: l.id,
          source: l.source,
          target: l.target,
          animated: on,
          focusable: false,
          selectable: false,
          zIndex: on ? 1 : 0,
          markerEnd: { type: MarkerType.ArrowClosed, width: 16, height: 16, color: colour ?? null },
          style: {
            stroke: colour,
            strokeWidth: on ? 2 : 1.25,
            strokeDasharray: l.tree ? undefined : "5 4",
            opacity: near !== null && !on ? 0.25 : 1,
          },
        };
      }),
    [links, selected, near],
  );

  // Picking a route outside the diagram (a link in the panel, a problem in the report) brings its card into view.
  // biome-ignore lint/correctness/useExhaustiveDependencies: only when asked to, not whenever the layout changes
  useEffect(() => {
    if (!selected || focusSeq === 0) return;
    if (layout === "graph") {
      setGraphFocus((f) => ({ id: selected, seq: (f?.seq ?? 0) + 1 }));
      return;
    }
    const at = placed.find((p) => p.route === selected);
    if (at)
      void flow.setCenter(at.x + CARD_WIDTH / 2, at.y + CARD_HEIGHT / 2, {
        zoom: Math.max(flow.getZoom(), 0.8),
        duration: 400,
      });
  }, [focusSeq]);

  const layoutPicker = (
    <NativeSelect
      aria-label="Layout"
      size="sm"
      value={layout}
      onChange={(e) => chooseLayout(e.target.value as SiteMapLayout)}
      className="w-auto text-xs"
    >
      <NativeSelectOption value="paths">Follow paths</NativeSelectOption>
      <NativeSelectOption value="columns">Columns by clicks</NativeSelectOption>
      <NativeSelectOption value="graph">Graph</NativeSelectOption>
    </NativeSelect>
  );
  const search = <PageSearch query={query} onQuery={setQuery} found={found} onPick={goTo} />;

  if (layout === "graph") {
    return (
      <div className="sitemap-canvas">
        <SiteMapGraph
          routes={routes}
          highlight={foundSet ?? near}
          focus={graphFocus}
          onSelect={onSelect}
          controls={<div className="rounded-md border bg-background/90 px-2 py-1">{layoutPicker}</div>}
        />
        <div className="absolute top-3 left-3 w-64">{search}</div>
      </div>
    );
  }

  return (
    <div className="sitemap-canvas">
      <ReactFlow<CardNode, Edge>
        nodes={nodes}
        edges={edges}
        nodeTypes={nodeTypes}
        onNodeClick={(_, node) => onSelect(node.id)}
        onPaneClick={() => onSelect(null)}
        nodesConnectable={false}
        elementsSelectable
        onlyRenderVisibleElements
        minZoom={0.05}
        maxZoom={2}
        defaultViewport={START_VIEW}
        proOptions={{ hideAttribution: true }}
        aria-label="Diagram of the site's pages and the links between them"
      >
        <Background gap={24} />
        <Controls showInteractive={false} />
        <MiniMap
          pannable
          zoomable
          className="sitemap-minimap"
          nodeColor={(n) => HEALTH_COLORS[(n.data as CardData).route.health]}
        />
        <Panel position="top-left" className="w-64">
          {search}
        </Panel>
        <Panel
          position="top-right"
          className="flex items-center gap-2 rounded-md border bg-background/90 px-2 py-1 text-xs"
        >
          {layoutPicker}
          <label className="flex cursor-pointer items-center gap-1.5">
            <Checkbox checked={allLinks} onCheckedChange={(v) => setAllLinks(v === true)} />
            Every link
          </label>
          <span className="text-muted-foreground">
            {allLinks ? "dashed: other links" : "shortest paths from the start"}
          </span>
        </Panel>
      </ReactFlow>
    </div>
  );
}

const LAYOUT_KEY = "pinmeld.sitemap.layout";

/**
 * The site as a graph, for big sites: a dot per route coloured by how it's doing, sized by how many routes it links with,
 * laid out by forces so sections cluster, and titled as you zoom in. A click opens the route's page panel.
 */
function SiteMapGraph({
  routes,
  highlight,
  focus,
  onSelect,
  controls,
}: {
  routes: Map<string, Route>;
  highlight: ReadonlySet<string> | null;
  focus: { id: string; seq: number } | null;
  onSelect: (route: string) => void;
  controls: React.ReactNode;
}) {
  const items = useMemo(
    () =>
      [...routes.values()].map((r) => ({
        id: r.route,
        label: r.route,
        color: HEALTH_COLORS[r.health],
        icon: r.isStart ? "house" : "file",
      })),
    [routes],
  );
  const links = useMemo(
    () => [...routes.values()].flatMap((r) => [...r.out].map((to) => ({ from: r.route, to }))),
    [routes],
  );
  const shown = useMemo(() => new Set([...routes.values()].map((r) => r.health)), [routes]);
  return (
    <GraphPane
      items={items}
      links={links}
      onOpen={(id) => onSelect(id)}
      settingsKey="pinmeld.sitemap.graph"
      ariaLabel="Graph of the site's pages and the links between them"
      highlight={highlight}
      focus={focus}
      controls={controls}
      legend={
        <span className="flex flex-wrap items-center gap-x-3 gap-y-1">
          {(Object.keys(HEALTH_COLORS) as Route["health"][])
            .filter((h) => shown.has(h))
            .map((h) => (
              <span key={h} className="inline-flex items-center gap-1">
                <span className="size-2.5 rounded-full" style={{ background: HEALTH_COLORS[h] }} aria-hidden />
                {HEALTH_LABELS[h]}
              </span>
            ))}
        </span>
      }
    />
  );
}
/** At most this many matches are listed under the search box; every match stays lit in the diagram. */
const LISTED = 8;

function PageSearch({
  query,
  onQuery,
  found,
  onPick,
}: {
  query: string;
  onQuery: (q: string) => void;
  found: Route[];
  onPick: (route: string) => void;
}) {
  const [active, setActive] = useState(0);
  const listed = found.slice(0, LISTED);
  const listId = useId();
  return (
    <div className="relative rounded-md border bg-background/95 text-xs shadow-sm">
      <div className="flex items-center gap-1.5 px-2">
        <Search className="size-3.5 shrink-0 text-muted-foreground" aria-hidden />
        <input
          type="search"
          value={query}
          placeholder="Find a page…"
          aria-label="Find a page in the site map"
          aria-controls={listId}
          aria-activedescendant={listed[active] ? `${listId}-${active}` : undefined}
          className="h-7 w-full bg-transparent outline-none"
          onChange={(e) => {
            onQuery(e.target.value);
            setActive(0);
          }}
          onKeyDown={(e) => {
            if (e.key === "ArrowDown") {
              e.preventDefault();
              setActive((a) => Math.min(a + 1, listed.length - 1));
            } else if (e.key === "ArrowUp") {
              e.preventDefault();
              setActive((a) => Math.max(a - 1, 0));
            } else if (e.key === "Enter" && listed[active]) {
              e.preventDefault();
              onPick(listed[active].route);
            } else if (e.key === "Escape") {
              onQuery("");
            }
          }}
        />
        {query && (
          <button type="button" aria-label="Clear the search" onClick={() => onQuery("")}>
            <X className="size-3.5 text-muted-foreground hover:text-foreground" />
          </button>
        )}
      </div>
      {query.trim() && (
        <div id={listId} role="listbox" className="border-t">
          {listed.length === 0 ? (
            <p className="px-2 py-1.5 text-muted-foreground">No page matches.</p>
          ) : (
            listed.map((r, i) => (
              <div
                key={r.route}
                id={`${listId}-${i}`}
                role="option"
                aria-selected={i === active}
                tabIndex={-1}
                className={cn("cursor-pointer px-2 py-1", i === active && "bg-accent")}
                onMouseEnter={() => setActive(i)}
                onMouseDown={(e) => e.preventDefault()}
                onClick={() => onPick(r.route)}
              >
                <span className="block truncate font-mono">{r.route}</span>
                {r.shown?.title && <span className="block truncate text-muted-foreground">{r.shown.title}</span>}
              </div>
            ))
          )}
          {found.length > LISTED && (
            <p className="border-t px-2 py-1 text-muted-foreground">{found.length - LISTED} more lit in the diagram</p>
          )}
        </div>
      )}
    </div>
  );
}

const PageCard = memo(function PageCard({ data }: NodeProps<CardNode>) {
  const { route, dimmed, checks } = data;
  const page = route.shown;
  const issues = useMemo(() => (page ? pageIssues(page) : []), [page]);
  const broken = page && (page.error || (page.status ?? 0) >= 400);

  return (
    <div
      className={cn(
        "sitemap-card",
        dimmed && "sitemap-card-dimmed",
        route.health === "unvisited" && "sitemap-card-unvisited",
      )}
      style={{ borderTopColor: HEALTH_COLORS[route.health], borderTopWidth: 3 }}
    >
      <Handle type="target" position={Position.Left} className="sitemap-handle" isConnectable={false} />
      <div className="sitemap-card-header">
        <span className="flex min-w-0 items-center gap-1 font-mono text-xs font-semibold">
          {route.isStart && <House className="size-3 shrink-0" aria-label="Start page" />}
          <span className="truncate" title={route.route}>
            {route.route}
          </span>
        </span>
        <span className="truncate text-xs text-muted-foreground">{page?.title || HEALTH_LABELS[route.health]}</span>
      </div>
      <div className="sitemap-card-body">
        {page?.skeleton ? (
          <SkeletonView skeleton={page.skeleton} issues={issues} crop={1.15} label={`Layout of ${route.route}`} />
        ) : (
          <p className="p-2 text-xs text-muted-foreground">
            {broken
              ? (page.error ?? `The page answered ${page.status}.`)
              : route.pages.length === 0
                ? "Linked to, but not opened."
                : "No layout recorded."}
          </p>
        )}
      </div>
      <div className="sitemap-card-footer">
        {route.counts.error > 0 && <Count n={route.counts.error} colour="bg-red-500" label="errors" />}
        {route.counts.warning > 0 && <Count n={route.counts.warning} colour="bg-amber-500" label="warnings" />}
        {route.counts.error + route.counts.warning === 0 && route.pages.length > 0 && !broken && (
          <span>No problems</span>
        )}
        {checks && (
          <span
            className={cn(
              "inline-flex items-center gap-0.5 tabular-nums",
              checks.done === checks.total && "text-green-600 dark:text-green-400",
            )}
            title={`Checklists: ${checks.done} of ${checks.total} ticked`}
          >
            <ListChecks className="size-3" aria-hidden />
            {checks.done}/{checks.total}
            <span className="sr-only">checklist items ticked</span>
          </span>
        )}
        <span className="ml-auto">
          {route.pages.length > 1
            ? `${route.pages.length} pages`
            : route.depth !== null
              ? `${route.depth} ${route.depth === 1 ? "click" : "clicks"}`
              : ""}
        </span>
      </div>
      <Handle type="source" position={Position.Right} className="sitemap-handle" isConnectable={false} />
    </div>
  );
});

function Count({ n, colour, label }: { n: number; colour: string; label: string }) {
  return (
    <span className="inline-flex items-center gap-1" title={`${n} ${label}`}>
      <span aria-hidden className={cn("size-2 rounded-full", colour)} />
      {n}
      <span className="sr-only">{label}</span>
    </span>
  );
}

const nodeTypes = { page: PageCard };

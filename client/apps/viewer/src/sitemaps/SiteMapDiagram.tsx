import "@xyflow/react/dist/style.css";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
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
import { House, ListChecks } from "lucide-react";
import { memo, useEffect, useMemo, useState } from "react";
import type { CheckCount } from "./checklists";
import { SkeletonView } from "./Skeleton";
import {
  CARD_HEIGHT,
  CARD_WIDTH,
  HEALTH_COLORS,
  HEALTH_LABELS,
  layoutRoutes,
  pageIssues,
  type Route,
  routeEdges,
} from "./siteMapModel";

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
  const placed = useMemo(() => layoutRoutes(routes), [routes]);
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
          dimmed: near !== null && !near.has(p.route),
          checks: checks?.get(p.route) ?? null,
        },
      })),
    [placed, routes, selected, near, checks],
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
          markerEnd: { type: MarkerType.ArrowClosed, width: 16, height: 16, color: colour },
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
    const at = placed.find((p) => p.route === selected);
    if (at)
      void flow.setCenter(at.x + CARD_WIDTH / 2, at.y + CARD_HEIGHT / 2, {
        zoom: Math.max(flow.getZoom(), 0.8),
        duration: 400,
      });
  }, [focusSeq]);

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
        <Panel
          position="top-right"
          className="flex items-center gap-2 rounded-md border bg-background/90 px-2 py-1 text-xs"
        >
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

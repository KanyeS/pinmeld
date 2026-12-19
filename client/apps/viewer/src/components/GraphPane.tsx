import { Input } from "@pinmeld/ui/components/input";
import { type ReactNode, useEffect, useMemo, useRef, useState } from "react";
import { GraphCanvas, type GraphFocus } from "@/docs/graph/GraphCanvas";
import { GraphSlider, useStoredSetting } from "@/docs/graph/GraphSlider";
import { type Edge, NODE_SIZE, type Node, SPACING } from "@/docs/graph/graphModel";
import { searchGraph } from "@/docs/graph/graphSearch";

/**
 * Anything with links between its parts, drawn the way the docs graph is: a dot per thing, laid out by forces so related
 * things cluster, with titles that show as you zoom in. Made for the big ones (a site map of hundreds of pages, a board
 * of hundreds of tables) that are hard to read as rows of cards.
 */

/** One thing on the graph. */
export interface GraphItem {
  id: string;
  label: string;
  /** #rrggbb; null for the graph's usual colour. */
  color: string | null;
  /** A Lucide icon's dashed name, like `file-text`. */
  icon: string;
}

export interface GraphLink {
  from: string;
  to: string;
}

/** At most this many matches are listed under the search box; every match stays lit on the graph. */
const LISTED = 8;

export interface GraphPaneProps {
  items: GraphItem[];
  links: GraphLink[];
  /** A click on a thing (with Ctrl or Cmd held: `newTab`). */
  onOpen: (id: string, newTab: boolean) => void;
  ariaLabel: string;
  /** Where the Node size and Spacing sliders are remembered in the browser, like `pinmeld.board.graph`. */
  settingsKey: string;
  /** What's lit by a search kept outside the pane; leave out to use the pane's own search box. */
  highlight?: ReadonlySet<string> | null;
  /** The thing to glide to and light (from outside the pane); its own search's picks are glided to as well. */
  focus?: GraphFocus | null;
  searchLabel?: string;
  /** Shown along the bottom: what the colours mean. */
  legend?: ReactNode;
  /** Shown at the top right: the view's own controls. */
  controls?: ReactNode;
}

export function GraphPane(props: GraphPaneProps) {
  const { items, links } = props;
  const data = useMemo(() => buildData(items, links), [items, links]);
  const [nodeSize, setNodeSize] = useStoredSetting(`${props.settingsKey}.nodeSize`, NODE_SIZE);
  const [spacing, setSpacing] = useStoredSetting(`${props.settingsKey}.spacing`, SPACING);
  const ownSearch = props.highlight === undefined;
  const [query, setQuery] = useState("");
  // The node to glide to: the latest asked for, by the pane's own search or from outside.
  const [focus, setFocus] = useState<GraphFocus | null>(null);
  const asks = useRef(0);
  const pick = (id: string) => setFocus({ id, seq: ++asks.current });
  // biome-ignore lint/correctness/useExhaustiveDependencies: seq is what asks for a glide
  useEffect(() => {
    if (props.focus) setFocus({ id: props.focus.id, seq: ++asks.current });
  }, [props.focus?.seq]);
  const hits = useMemo(() => (ownSearch ? searchGraph(data.nodes, query) : []), [ownSearch, data, query]);
  const highlight = ownSearch ? (query.trim() ? new Set(hits.map((h) => h.node.id)) : null) : props.highlight;

  return (
    <div className="relative size-full overflow-hidden bg-background">
      <GraphCanvas
        data={data}
        highlight={highlight ?? null}
        focus={focus}
        onClearFocus={() => setFocus(null)}
        nodeSize={nodeSize}
        spacing={spacing}
        onOpen={(node, newTab) => props.onOpen(node.id, newTab)}
        ariaLabel={props.ariaLabel}
      />
      {ownSearch && (
        <div className="absolute top-3 left-3 w-64 rounded-md border bg-background/95 p-1.5 shadow-sm">
          <Input
            value={query}
            placeholder={props.searchLabel ?? "Find…"}
            aria-label={props.searchLabel ?? "Find on the graph"}
            className="h-8 text-sm"
            onChange={(e) => setQuery(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === "Enter" && hits[0]) pick(hits[0].node.id);
              if (e.key === "Escape") setQuery("");
            }}
          />
          {query.trim() && (
            <ul className="mt-1 max-h-64 overflow-y-auto text-sm">
              {hits.length === 0 && <li className="px-2 py-1 text-muted-foreground">Nothing found.</li>}
              {hits.slice(0, LISTED).map((h) => (
                <li key={h.node.id}>
                  <button
                    type="button"
                    className="w-full truncate rounded px-2 py-1 text-left hover:bg-muted"
                    onClick={() => pick(h.node.id)}
                  >
                    {h.node.label}
                  </button>
                </li>
              ))}
              {hits.length > LISTED && (
                <li className="px-2 py-1 text-xs text-muted-foreground">
                  {hits.length - LISTED} more lit on the graph
                </li>
              )}
            </ul>
          )}
        </div>
      )}
      <div className="pointer-events-none absolute top-3 right-3 flex flex-col items-end gap-2 [&>*]:pointer-events-auto">
        {props.controls}
        <div className="flex w-44 flex-col gap-2 rounded-md border bg-background/95 px-3 py-2 shadow-sm">
          <GraphSlider label="Node size" range={NODE_SIZE} value={nodeSize} onChange={setNodeSize} />
          <GraphSlider label="Spacing" range={SPACING} value={spacing} onChange={setSpacing} />
        </div>
      </div>
      <div className="pointer-events-none absolute inset-x-3 bottom-3 flex flex-wrap items-end justify-between gap-2 text-xs text-muted-foreground">
        <span className="pointer-events-auto rounded-md border bg-background/90 px-2 py-1">{props.legend}</span>
        <span className="rounded-md bg-background/80 px-2 py-1">
          {items.length.toLocaleString()} · scroll to zoom, titles show as you zoom in · drag to move · click to open
        </span>
      </div>
    </div>
  );
}

/** The canvas's nodes and links: each link once whichever way it goes, and only between things on the graph. */
export function buildData(items: GraphItem[], links: GraphLink[]): { nodes: Node[]; edges: Edge[] } {
  const nodes: Node[] = items.map((i) => ({
    id: i.id,
    kind: "doc",
    label: i.label,
    href: null,
    degree: 0,
    icon: i.icon,
    color: i.color,
  }));
  const byId = new Map(nodes.map((n) => [n.id, n]));
  const seen = new Set<string>();
  const edges: Edge[] = [];
  for (const l of links) {
    if (l.from === l.to) continue;
    const a = byId.get(l.from);
    const b = byId.get(l.to);
    if (!a || !b) continue;
    const key = l.from < l.to ? `${l.from}\u0000${l.to}` : `${l.to}\u0000${l.from}`;
    if (seen.has(key)) continue;
    seen.add(key);
    a.degree++;
    b.degree++;
    edges.push({ source: l.from, target: l.to });
  }
  return { nodes, edges };
}

import type { SimulationLinkDatum, SimulationNodeDatum } from "d3-force";
import { BUILT_IN_LOOK, type DocLook, type LookKind } from "@/lib/appearance";
import type { DocGraph, DocTree } from "../docsApi";
import { docPath } from "../paths";

/**
 * The docs graph's data and geometry, without drawing: which nodes and links to show, how big each node is, which
 * labels show, which node is under the pointer, and zooming. Pure, and unit-tested in test/graphModel.test.ts.
 */

export interface Node extends SimulationNodeDatum {
  id: string;
  kind: "doc" | "comment" | "tag";
  label: string;
  href: string | null;
  degree: number;
  /** The Lucide icon drawn in the node: the doc's own, or the default for its kind. */
  icon: string;
  /** The doc's own colour, else the docs look's for its kind; null for the graph's default for its kind. */
  color: string | null;
}

export type Edge = SimulationLinkDatum<Node>;

/** Pan and zoom: world point (0,0) is drawn at screen (x,y), scaled by k. */
export interface View {
  x: number;
  y: number;
  k: number;
}

export interface GraphOptions {
  showComments: boolean;
  showTags: boolean;
  /** Only docs with any of these tags (and comments linked to them); empty for every doc. */
  onlyTags: ReadonlySet<string>;
}

export const MIN_ZOOM = 0.2;
export const MAX_ZOOM = 4;
/** Labels show for every node once zoomed in this far. */
export const LABELS_FROM_ZOOM = 0.9;
const MAX_LABEL_CHARS = 40;
/** How far outside a node (in screen pixels) the pointer can be and still hit it. */
const HIT_SLOP_PX = 6;
const WHEEL_ZOOM_SPEED = 0.0015;

/**
 * The nodes and links to show, from the server's graph and the docs' tags. What a node hasn't chosen for itself (icon,
 * colour) comes from the docs look's default for its kind.
 */
export function buildGraph(
  orgId: string,
  graph: DocGraph,
  tree: Pick<DocTree, "docs" | "tags">,
  { showComments, showTags, onlyTags }: GraphOptions,
  look: Pick<DocLook, "icons" | "colors"> = BUILT_IN_LOOK,
): { nodes: Node[]; edges: Edge[] } {
  // With tags chosen: their docs, and comments linked to those docs.
  const tagsOf = new Map(tree.docs.map((d) => [`d:${d.id}`, d.tags]));
  const keptDocs = new Set(
    graph.nodes
      .filter((n) => n.kind === "doc" && (onlyTags.size === 0 || tagsOf.get(n.id)?.some((t) => onlyTags.has(t))))
      .map((n) => n.id),
  );
  const nearKept = new Set(
    graph.edges.flatMap((e) => {
      if (keptDocs.has(e.source)) return [e.target];
      if (keptDocs.has(e.target)) return [e.source];
      return [];
    }),
  );
  const nodes: Node[] = graph.nodes
    .filter((n) =>
      n.kind === "doc" ? keptDocs.has(n.id) : showComments && (onlyTags.size === 0 || nearKept.has(n.id)),
    )
    .map((n) => {
      const kind: LookKind = n.board ? "board" : n.site ? "site" : n.kanban ? "kanban" : n.kind;
      return {
        id: n.id,
        kind: n.kind,
        label: n.label,
        degree: 0,
        href: n.kind === "doc" ? docPath(orgId, n.docId ?? "") : `/comments/${n.annotationId}`,
        icon: n.icon ?? look.icons[kind],
        color: n.color ?? look.colors[kind],
      };
    });
  const ids = new Set(nodes.map((n) => n.id));
  const edges: Edge[] = graph.edges
    .filter((e) => ids.has(e.source) && ids.has(e.target))
    .map((e) => ({ source: e.source, target: e.target }));
  if (showTags) addTags(tree, ids, onlyTags, nodes, edges, look);
  countDegrees(nodes, edges);
  return { nodes, edges };
}

/** Each tag once, in its own icon and colour (with tags chosen, only those), linked to its docs. */
function addTags(
  tree: Pick<DocTree, "docs" | "tags">,
  ids: Set<string>,
  onlyTags: ReadonlySet<string>,
  nodes: Node[],
  edges: Edge[],
  look: Pick<DocLook, "icons" | "colors">,
): void {
  const shown = tree.docs.filter((d) => ids.has(`d:${d.id}`));
  const tags = new Set(shown.flatMap((d) => d.tags).filter((t) => onlyTags.size === 0 || onlyTags.has(t)));
  for (const tag of tags) {
    const style = tree.tags?.find((t) => t.tag === tag);
    nodes.push({
      id: `t:${tag}`,
      kind: "tag",
      label: `#${tag}`,
      href: null,
      degree: 0,
      icon: style?.icon ?? look.icons.tag,
      color: style?.color ?? look.colors.tag,
    });
  }
  for (const d of shown) {
    for (const tag of d.tags) if (tags.has(tag)) edges.push({ source: `d:${d.id}`, target: `t:${tag}` });
  }
}

function idOf(end: Edge["source"]): string {
  return typeof end === "object" ? end.id : String(end);
}

function countDegrees(nodes: Node[], edges: Edge[]): void {
  const byId = new Map(nodes.map((n) => [n.id, n]));
  for (const e of edges) {
    const s = byId.get(idOf(e.source));
    const t = byId.get(idOf(e.target));
    if (s) s.degree++;
    if (t) t.degree++;
  }
}

/** Each node's id with the ids of the nodes it's linked to (and itself). */
export function neighboursOf(nodes: Node[], edges: Edge[]): Map<string, Set<string>> {
  const neighbours = new Map<string, Set<string>>(nodes.map((n) => [n.id, new Set([n.id])]));
  for (const e of edges) {
    const s = idOf(e.source);
    const t = idOf(e.target);
    neighbours.get(s)?.add(t);
    neighbours.get(t)?.add(s);
  }
  return neighbours;
}

/** A node's radius: docs grow with how linked they are. */
export function radius(n: Pick<Node, "kind" | "degree">): number {
  if (n.kind === "doc") return 10 + Math.sqrt(n.degree) * 2.4;
  return n.kind === "tag" ? 9 : 8;
}

/** A label short enough to draw. */
export function shortLabel(label: string): string {
  return label.length > MAX_LABEL_CHARS ? `${label.slice(0, MAX_LABEL_CHARS)}…` : label;
}

/** The ids of the nodes a search found; null while nothing is being searched for. */
export type Highlight = ReadonlySet<string> | null;

/** Whether a node is lit by the search: with no search, every node is. */
export function matches(n: Pick<Node, "id">, highlight: Highlight): boolean {
  return !highlight || highlight.has(n.id);
}

/**
 * Whether a node's label is drawn: the hovered (or chosen) node's always; with one of those, its neighbours'; otherwise
 * all once zoomed in, or those the search found. Comments never show labels (they're long).
 */
export function labelVisible(
  n: Pick<Node, "id" | "kind" | "label">,
  state: { hovered: boolean; focus: Set<string> | null; zoom: number; highlight: Highlight },
): boolean {
  if (state.hovered) return true;
  if (n.kind === "comment") return false;
  if (state.focus) return state.focus.has(n.id);
  return state.zoom > LABELS_FROM_ZOOM || state.highlight?.has(n.id) === true;
}

/** A label that could be drawn, under its node: its size in world units. */
export interface LabelCandidate {
  id: string;
  x: number;
  y: number;
  /** The node's radius: the label starts just below it. */
  r: number;
  width: number;
  height: number;
  /** Drawn whatever it covers (the hovered node's): others keep clear of it instead. */
  always?: boolean;
}

/** A label's box, in world units. */
export interface LabelBox {
  id: string;
  left: number;
  top: number;
  width: number;
  height: number;
}

/**
 * Which labels to draw so none covers another label or any node: candidates in order of importance, each placed if
 * its box (padded by `gap`, the gap below its node too) is clear of every node but its own and of the labels placed
 * before it. The rest wait for the pointer or for zooming in, when there's room.
 */
export function placeLabels(
  candidates: readonly LabelCandidate[],
  nodes: readonly { id: string; x: number; y: number; r: number }[],
  gap: number,
): LabelBox[] {
  const placed: LabelBox[] = [];
  for (const c of candidates) {
    const box = { id: c.id, left: c.x - c.width / 2, top: c.y + c.r + gap, width: c.width, height: c.height };
    const clear =
      c.always ||
      (placed.every((p) => !boxesOverlap(box, p, gap)) &&
        nodes.every((n) => n.id === c.id || !boxHitsCircle(box, n, gap)));
    if (clear) placed.push(box);
  }
  return placed;
}

function boxesOverlap(a: LabelBox, b: LabelBox, gap: number): boolean {
  return (
    a.left < b.left + b.width + gap &&
    b.left < a.left + a.width + gap &&
    a.top < b.top + b.height + gap &&
    b.top < a.top + a.height + gap
  );
}

function boxHitsCircle(box: LabelBox, c: { x: number; y: number; r: number }, gap: number): boolean {
  const nearestX = Math.max(box.left, Math.min(c.x, box.left + box.width));
  const nearestY = Math.max(box.top, Math.min(c.y, box.top + box.height));
  return (c.x - nearestX) ** 2 + (c.y - nearestY) ** 2 < (c.r + gap) ** 2;
}

/**
 * Room each node needs in the layout so its label (at the normal zoom) has space: its title's half-width, roughly,
 * within limits, and never less than the node itself.
 */
export function layoutRadius(n: Pick<Node, "kind" | "label" | "degree">): number {
  const r = radius(n);
  if (n.kind === "comment") return r + 4;
  const halfLabel = (shortLabel(n.label).length * LABEL_CHAR_PX) / 2;
  return Math.max(r + 4, Math.min(halfLabel, MAX_LAYOUT_RADIUS));
}

/** About how wide one character of a label is at 12px, for spacing the layout. */
const LABEL_CHAR_PX = 6.2;
const MAX_LAYOUT_RADIUS = 70;

/** How far in the view zooms to show a node chosen from the search. */
export const FOCUS_ZOOM = 1.4;

/** The view that puts a world point in the middle of a canvas this size, zoomed in at least to FOCUS_ZOOM. */
export function centreOn(view: View, point: { x: number; y: number }, size: { width: number; height: number }): View {
  const k = Math.max(view.k, FOCUS_ZOOM);
  return { k, x: size.width / 2 - point.x * k, y: size.height / 2 - point.y * k };
}

/** Screen coordinates (relative to the canvas) to world coordinates. */
export function toWorld(view: View, screen: { x: number; y: number }): { x: number; y: number } {
  return { x: (screen.x - view.x) / view.k, y: (screen.y - view.y) / view.k };
}

/** The node nearest a world point, if the point is on it (or within a few screen pixels of it). */
export function nodeAt(nodes: Node[], point: { x: number; y: number }, zoom: number): Node | null {
  let best: Node | null = null;
  let bestDistance = Number.POSITIVE_INFINITY;
  for (const n of nodes) {
    const d = Math.hypot((n.x ?? 0) - point.x, (n.y ?? 0) - point.y);
    if (d < radius(n) + HIT_SLOP_PX / zoom && d < bestDistance) {
      best = n;
      bestDistance = d;
    }
  }
  return best;
}

/** The view after a wheel turn at `mouse` (canvas coordinates), zooming about the pointer. */
export function zoomView(view: View, mouse: { x: number; y: number }, deltaY: number): View {
  const k = Math.min(MAX_ZOOM, Math.max(MIN_ZOOM, view.k * Math.exp(-deltaY * WHEEL_ZOOM_SPEED)));
  return { k, x: mouse.x - ((mouse.x - view.x) / view.k) * k, y: mouse.y - ((mouse.y - view.y) / view.k) * k };
}

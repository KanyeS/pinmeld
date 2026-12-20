import type { SimulationLinkDatum, SimulationNodeDatum } from "d3-force";
import { BUILT_IN_LOOK, type DocLook, type LookKind } from "@/lib/appearance";
import { docPath } from "@/lib/docPaths";
import type { DocGraph, DocTree } from "@/lib/docsApi";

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
  /** The title's width in pixels at LABEL_PX, measured before layout; 0 or unset for nodes without one (comments). */
  labelWidth?: number;
  /** How big nodes are drawn, as a multiple of their usual radius (the graph's Node size slider); unset for 1. */
  size?: number;
  /** For docs: opens this week, each person once a day (anonymous). */
  views?: number;
  /** For docs: edits this week, each person once a day (anonymous). */
  edits?: number;
}

/** A slider's range and default. */
export interface SliderRange {
  min: number;
  max: number;
  step: number;
  default: number;
}

/** The Node size slider: multiples of a node's usual radius. */
export const NODE_SIZE: SliderRange = { min: 0.5, max: 2.5, step: 0.1, default: 1 };
/** The Spacing slider: multiples of the usual link length and of how hard nodes push each other apart. */
export const SPACING: SliderRange = { min: 0.3, max: 3, step: 0.1, default: 1 };

/** A value within the slider's range; its default for anything else (nothing stored, or a stored value garbled). */
export function inRange(range: SliderRange, value: unknown): number {
  const n = Number(value);
  return value !== null && value !== "" && Number.isFinite(n)
    ? Math.min(range.max, Math.max(range.min, n))
    : range.default;
}

/** How long a link is, and how hard each node pushes the others away (negative), at a Spacing. */
export function layoutForces(spacing: number): { linkDistance: number; charge: number } {
  return { linkDistance: 70 * spacing, charge: -140 * spacing };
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
        ...(n.kind === "doc" && { views: n.views ?? 0, edits: n.edits ?? 0 }),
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

/** A node's radius: docs grow with how linked they are, and every node with the Node size slider. */
export function radius(n: Pick<Node, "kind" | "degree" | "size">): number {
  const base = n.kind === "doc" ? 10 + Math.sqrt(n.degree) * 2.4 : n.kind === "tag" ? 9 : 8;
  return base * (n.size ?? 1);
}

/** How busy a doc has been this week: its opens and edits together; 0 for other nodes. */
export function activityOf(n: Pick<Node, "views" | "edits">): number {
  return (n.views ?? 0) + (n.edits ?? 0);
}

/** How hot a node is next to the busiest one shown, from 0 (no activity) to 1 (the busiest). */
export function heatOf(n: Pick<Node, "views" | "edits">, busiest: number): number {
  return busiest > 0 ? activityOf(n) / busiest : 0;
}

/** The count drawn on a node's activity badge: short enough to fit. */
export function badgeText(activity: number): string {
  return activity > 99 ? "99+" : String(activity);
}

/** The docs with the most activity this week, busiest first (ties by title); docs with none are left out. */
export function hottest(nodes: readonly Node[], count: number): Node[] {
  return nodes
    .filter((n) => n.kind === "doc" && activityOf(n) > 0)
    .sort((a, b) => activityOf(b) - activityOf(a) || a.label.localeCompare(b.label))
    .slice(0, count);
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
 * all once zoomed in (or at any zoom, with Always show titles), or those the search found. Comments never show labels
 * (they're long).
 */
export function labelVisible(
  n: Pick<Node, "id" | "kind" | "label">,
  state: { hovered: boolean; focus: Set<string> | null; zoom: number; highlight: Highlight; allTitles?: boolean },
): boolean {
  if (state.hovered) return true;
  if (n.kind === "comment") return false;
  if (state.focus) return state.focus.has(n.id);
  return state.allTitles === true || state.zoom > LABELS_FROM_ZOOM || state.highlight?.has(n.id) === true;
}

/** Labels' size on screen, at any zoom from LABELS_FROM_ZOOM in (below it, a label shrinks with the graph if crowded). */
export const LABEL_PX = 12;
/** A label's line height, as a multiple of its size. */
export const LABEL_LINE = 1.2;
/** The gap on screen between a node and its label. */
export const LABEL_GAP_PX = 3;
/** Room the layout keeps between two nodes' footprints, in world units. */
const ROOM_PAD = 6;

/** An axis-aligned box in world units. */
export interface Box {
  left: number;
  top: number;
  right: number;
  bottom: number;
}

/**
 * The space a node takes in the layout: itself and, below it, its title as big as it's ever drawn uncrowded (at
 * LABELS_FROM_ZOOM), so no title ever has to cover another doc or title. `labelWidth` is the title's width at
 * LABEL_PX; nodes without one (comments) take only their own circle.
 */
export function footprint(n: Pick<Node, "kind" | "degree" | "size" | "labelWidth" | "x" | "y">, dx = 0, dy = 0): Box {
  const x = (n.x ?? 0) + dx;
  const y = (n.y ?? 0) + dy;
  const r = radius(n);
  if (!n.labelWidth) return { left: x - r, top: y - r, right: x + r, bottom: y + r };
  const scale = 1 / LABELS_FROM_ZOOM;
  const half = Math.max(r, (n.labelWidth * scale) / 2);
  const below = (LABEL_GAP_PX + LABEL_PX * LABEL_LINE) * scale;
  return { left: x - half, top: y - r, right: x + half, bottom: y + r + below };
}

/**
 * A d3 force that pushes apart any two nodes whose footprints (node and title) overlap, along whichever way is
 * shorter, so titles get room instead of being hidden. Like forceCollide, it acts on where nodes are about to be.
 */
export function forceRoom(strength = 0.7) {
  let nodes: Node[] = [];
  const force = () => {
    const items = nodes.map((n) => ({ n, b: footprint(n, n.vx ?? 0, n.vy ?? 0) })).sort((a, b) => a.b.left - b.b.left);
    items.forEach((a, i) => {
      for (let j = i + 1; j < items.length; j++) {
        const other = items[j]!;
        if (other.b.left >= a.b.right + ROOM_PAD) break;
        const push = separation(a.b, other.b, ROOM_PAD);
        if (!push) continue;
        const b = other.n;
        const share = strength * 0.5;
        a.n.vx = (a.n.vx ?? 0) - push.x * share;
        a.n.vy = (a.n.vy ?? 0) - push.y * share;
        b.vx = (b.vx ?? 0) + push.x * share;
        b.vy = (b.vy ?? 0) + push.y * share;
      }
    });
  };
  force.initialize = (ns: Node[]) => {
    nodes = ns;
  };
  return force;
}

/**
 * How far box `b` must move from box `a` (padded by `pad`) for them not to overlap, along the shorter axis and away
 * from `a`'s centre; null if they don't overlap.
 */
export function separation(a: Box, b: Box, pad: number): { x: number; y: number } | null {
  const ox = Math.min(a.right, b.right) - Math.max(a.left, b.left) + pad;
  const oy = Math.min(a.bottom, b.bottom) - Math.max(a.top, b.top) + pad;
  if (ox <= 0 || oy <= 0) return null;
  if (ox < oy) {
    const dir = Math.sign(b.left + b.right - a.left - a.right) || 1;
    return { x: ox * dir, y: 0 };
  }
  const dir = Math.sign(b.top + b.bottom - a.top - a.bottom) || 1;
  return { x: 0, y: oy * dir };
}

/** A label to draw under its node, in world units: its size at full size, and how much it may shrink when crowded. */
export interface LabelCandidate {
  id: string;
  x: number;
  y: number;
  /** The node's radius: the label starts just below it. */
  r: number;
  width: number;
  height: number;
  gap: number;
  /** The scale (≤ 1) the layout keeps room for: drawn at this if full size would cover something. */
  roomScale: number;
  /** Drawn full size whatever it covers (the hovered node's): others keep clear of it instead. */
  always?: boolean;
}

/** A label's box, in world units, and the scale it's drawn at. */
export interface LabelBox {
  id: string;
  left: number;
  top: number;
  width: number;
  height: number;
  scale: number;
}

/**
 * Where every label goes, none hidden: candidates in order of importance, each full size if its box is clear of every
 * node but its own and of the labels placed before it; otherwise at the size the layout keeps room for (only smaller
 * when zoomed out past LABELS_FROM_ZOOM).
 */
export function placeLabels(
  candidates: readonly LabelCandidate[],
  nodes: readonly { id: string; x: number; y: number; r: number }[],
): LabelBox[] {
  const placed: LabelBox[] = [];
  const boxAt = (c: LabelCandidate, scale: number): LabelBox => ({
    id: c.id,
    left: c.x - (c.width * scale) / 2,
    top: c.y + c.r + c.gap * scale,
    width: c.width * scale,
    height: c.height * scale,
    scale,
  });
  for (const c of candidates) {
    const full = boxAt(c, 1);
    const clear =
      c.always ||
      c.roomScale >= 1 ||
      (placed.every((p) => !boxesOverlap(full, p, c.gap)) &&
        nodes.every((n) => n.id === c.id || !boxHitsCircle(full, n, c.gap)));
    placed.push(clear ? full : boxAt(c, c.roomScale));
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

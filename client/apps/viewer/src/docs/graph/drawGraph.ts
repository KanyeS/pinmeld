import { type IconLibrary, iconPath } from "../docIcons";
import {
  type Edge,
  type Highlight,
  type LabelCandidate,
  labelVisible,
  matches,
  type Node,
  placeLabels,
  radius,
  shortLabel,
  type View,
} from "./graphModel";

/** Painting the docs graph on a canvas: links, then nodes, then labels. */

/** The theme's colours, read from its CSS variables (they change with dark mode). */
export interface Palette {
  doc: string;
  text: string;
  muted: string;
  line: string;
  comment: string;
  tag: string;
  bg: string;
}

export function readPalette(): Palette {
  const style = getComputedStyle(document.documentElement);
  const v = (name: string) => style.getPropertyValue(name).trim();
  // Docs without a colour of their own: the theme's bright violet, which reads on light and dark backgrounds.
  return {
    doc: v("--chart-2"),
    text: v("--foreground"),
    muted: v("--muted-foreground"),
    line: v("--border"),
    comment: "#E8A100",
    tag: "#0ACF83",
    bg: v("--background"),
  };
}

/** Everything one frame of the graph depends on. */
export interface Scene {
  nodes: Node[];
  edges: Edge[];
  neighbours: Map<string, Set<string>>;
  view: View;
  width: number;
  height: number;
  hover: Node | null;
  /** The node chosen from the search: lit with its links, like a hovered one, while nothing is hovered. */
  selected: Node | null;
  /** The nodes the search found; null while nothing is searched for. */
  highlight: Highlight;
  palette: Palette;
  icons: IconLibrary | null;
}

function colorOf(n: Node, palette: Palette): string {
  if (n.color) return n.color;
  if (n.kind === "doc") return palette.doc;
  return n.kind === "tag" ? palette.tag : palette.comment;
}

export function drawGraph(ctx: CanvasRenderingContext2D, scene: Scene): void {
  const { view } = scene;
  const hover = scene.hover ?? scene.selected;
  ctx.save();
  ctx.clearRect(0, 0, scene.width, scene.height);
  ctx.translate(view.x, view.y);
  ctx.scale(view.k, view.k);
  const focus = hover ? (scene.neighbours.get(hover.id) ?? null) : null;
  drawEdges(ctx, scene, hover, focus);
  for (const n of scene.nodes) {
    const dim = focus ? !focus.has(n.id) : !matches(n, scene.highlight);
    drawNode(ctx, n, { alpha: dim ? 0.2 : 1, hovered: n === hover, palette: scene.palette, icons: scene.icons });
  }
  drawLabels(ctx, scene, hover, focus);
  ctx.restore();
}

/** Links: those of the hovered node in its colour; the rest faded while something is hovered or searched for. */
function drawEdges(
  ctx: CanvasRenderingContext2D,
  { edges, highlight, palette, view }: Scene,
  hover: Node | null,
  focus: Set<string> | null,
) {
  ctx.lineWidth = 1 / view.k;
  for (const e of edges) {
    const s = e.source as Node;
    const t = e.target as Node;
    const lit = hover !== null && (s.id === hover.id || t.id === hover.id);
    ctx.strokeStyle = lit && hover ? colorOf(hover, palette) : palette.line;
    ctx.globalAlpha = focus && !lit ? 0.25 : highlight ? 0.35 : 0.9;
    ctx.beginPath();
    ctx.moveTo(s.x ?? 0, s.y ?? 0);
    ctx.lineTo(t.x ?? 0, t.y ?? 0);
    ctx.stroke();
  }
}

/**
 * Labels when zoomed in, for the hovered node and its neighbours, and for what the search found; but never over
 * another node or label. The most important go first (the hovered node's, then search hits, its neighbours, and the
 * most linked docs), and any that would cover what's already there wait until you zoom in or point at them.
 */
function drawLabels(
  ctx: CanvasRenderingContext2D,
  { nodes, highlight, palette, view }: Scene,
  hover: Node | null,
  focus: Set<string> | null,
) {
  ctx.font = `${LABEL_PX}px system-ui, sans-serif`;
  const scale = 1 / view.k;
  const rank = (n: Node) => (n === hover ? 3 : highlight?.has(n.id) ? 2 : focus?.has(n.id) ? 1 : 0);
  const shown = nodes
    .filter((n) => labelVisible(n, { hovered: n === hover, focus, zoom: view.k, highlight }))
    .sort((a, b) => rank(b) - rank(a) || b.degree - a.degree);
  const candidates: LabelCandidate[] = shown.map((n) => ({
    id: n.id,
    x: n.x ?? 0,
    y: n.y ?? 0,
    r: radius(n),
    width: labelWidth(ctx, shortLabel(n.label)) * scale,
    height: LABEL_PX * 1.2 * scale,
    always: n === hover,
  }));
  const obstacles = nodes.map((n) => ({ id: n.id, x: n.x ?? 0, y: n.y ?? 0, r: radius(n) }));
  const placed = placeLabels(candidates, obstacles, 3 * scale);
  const byId = new Map(shown.map((n) => [n.id, n]));

  ctx.font = `${LABEL_PX * scale}px system-ui, sans-serif`;
  ctx.textAlign = "center";
  ctx.textBaseline = "top";
  for (const box of placed) {
    const n = byId.get(box.id)!;
    ctx.globalAlpha = focus && !focus.has(n.id) ? 0.2 : 1;
    ctx.fillStyle = n === hover ? palette.text : palette.muted;
    ctx.fillText(shortLabel(n.label), box.left + box.width / 2, box.top);
  }
}

/** Labels' size on screen, whatever the zoom. */
const LABEL_PX = 12;
const labelWidths = new Map<string, number>();

/** How wide a label is at LABEL_PX (the context's font must be set to it), remembered. */
function labelWidth(ctx: CanvasRenderingContext2D, label: string): number {
  let width = labelWidths.get(label);
  if (width === undefined) {
    width = ctx.measureText(label).width;
    if (labelWidths.size > 2000) labelWidths.clear();
    labelWidths.set(label, width);
  }
  return width;
}

/** A round tile tinted and outlined in the node's colour, with its icon drawn inside in the same colour. */
function drawNode(
  ctx: CanvasRenderingContext2D,
  n: Node,
  o: { alpha: number; hovered: boolean; palette: Palette; icons: IconLibrary | null },
): void {
  const x = n.x ?? 0;
  const y = n.y ?? 0;
  const r = radius(n);
  const color = colorOf(n, o.palette);
  const icon = o.icons?.get(n.icon);
  ctx.beginPath();
  ctx.arc(x, y, r, 0, Math.PI * 2);
  ctx.globalAlpha = o.alpha;
  if (!icon) {
    // Until the icons load: a plain dot.
    ctx.fillStyle = o.hovered ? o.palette.text : color;
    ctx.fill();
    return;
  }
  ctx.fillStyle = o.palette.bg;
  ctx.fill();
  ctx.globalAlpha = o.alpha * (o.hovered ? 0.24 : 0.12);
  ctx.fillStyle = color;
  ctx.fill();
  ctx.globalAlpha = o.alpha;
  ctx.lineWidth = o.hovered ? 2 : 1.25;
  ctx.strokeStyle = color;
  ctx.stroke();

  // Lucide icons are drawn on a 24×24 grid with 2-unit strokes.
  const size = r * 1.25;
  ctx.save();
  ctx.translate(x - size / 2, y - size / 2);
  ctx.scale(size / 24, size / 24);
  ctx.lineWidth = 2;
  ctx.lineCap = "round";
  ctx.lineJoin = "round";
  ctx.stroke(iconPath(icon));
  ctx.restore();
}

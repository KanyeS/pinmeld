import { type IconLibrary, iconPath } from "../docIcons";
import {
  activityOf,
  badgeText,
  type Edge,
  type Highlight,
  heatOf,
  LABEL_GAP_PX,
  LABEL_LINE,
  LABEL_PX,
  LABELS_FROM_ZOOM,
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
  /** Titles at every zoom (Always show titles), shrinking into their room when zoomed out, not only when zoomed in. */
  allTitles: boolean;
  /** Docs' activity this week as a count on each, and a glow on the hottest. */
  showActivity: boolean;
}

/** The activity badge's colour, and the glow's around the hottest docs. */
const HEAT = "#F97316";
/** Docs at least this hot (next to the busiest) glow. */
const GLOW_FROM = 0.5;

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
  const dimmed = (n: Node) => (focus ? !focus.has(n.id) : !matches(n, scene.highlight));
  const busiest = scene.showActivity ? Math.max(0, ...scene.nodes.map(activityOf)) : 0;
  for (const n of scene.nodes) {
    const alpha = dimmed(n) ? 0.2 : 1;
    if (busiest > 0) drawGlow(ctx, n, heatOf(n, busiest), alpha);
    drawNode(ctx, n, { alpha, hovered: n === hover, palette: scene.palette, icons: scene.icons });
  }
  if (busiest > 0) for (const n of scene.nodes) drawBadge(ctx, n, dimmed(n) ? 0.2 : 1, scene.palette);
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
 * Labels when zoomed in, for the hovered node and its neighbours, and for what the search found; never hidden and
 * never over another node or label. The layout keeps room under each doc for its title, so from LABELS_FROM_ZOOM in
 * every one fits full size; zoomed out further, one that would cover something shrinks with the graph into its room.
 * The most important go first (the hovered node's, then search hits, its neighbours, and the most linked docs).
 */
function drawLabels(
  ctx: CanvasRenderingContext2D,
  { nodes, highlight, palette, view, allTitles, showActivity }: Scene,
  hover: Node | null,
  focus: Set<string> | null,
) {
  const scale = 1 / view.k;
  const roomScale = Math.min(1, view.k / LABELS_FROM_ZOOM);
  // The hovered doc's title says how busy it's been.
  const labelText = (n: Node) =>
    n === hover && showActivity && activityOf(n) > 0
      ? `${shortLabel(n.label)} · ${activityText(n)}`
      : shortLabel(n.label);
  const rank = (n: Node) => (n === hover ? 3 : highlight?.has(n.id) ? 2 : focus?.has(n.id) ? 1 : 0);
  const shown = nodes
    .filter((n) => labelVisible(n, { hovered: n === hover, focus, zoom: view.k, highlight, allTitles }))
    .sort((a, b) => rank(b) - rank(a) || b.degree - a.degree);
  ctx.font = `${LABEL_PX}px system-ui, sans-serif`;
  const candidates: LabelCandidate[] = shown.map((n) => ({
    id: n.id,
    x: n.x ?? 0,
    y: n.y ?? 0,
    r: radius(n),
    width:
      (n === hover ? ctx.measureText(labelText(n)).width : n.labelWidth || ctx.measureText(shortLabel(n.label)).width) *
      scale,
    height: LABEL_PX * LABEL_LINE * scale,
    gap: LABEL_GAP_PX * scale,
    roomScale,
    always: n === hover,
  }));
  const obstacles = nodes.map((n) => ({ id: n.id, x: n.x ?? 0, y: n.y ?? 0, r: radius(n) }));
  const placed = placeLabels(candidates, obstacles);
  const byId = new Map(shown.map((n) => [n.id, n]));

  ctx.textAlign = "center";
  ctx.textBaseline = "top";
  for (const box of placed) {
    const n = byId.get(box.id)!;
    ctx.font = `${LABEL_PX * scale * box.scale}px system-ui, sans-serif`;
    ctx.globalAlpha = focus && !focus.has(n.id) ? 0.2 : 1;
    ctx.fillStyle = n === hover ? palette.text : palette.muted;
    ctx.fillText(labelText(n), box.left + box.width / 2, box.top);
  }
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

/** "12 views, 3 edits this week". */
function activityText(n: Node): string {
  const views = n.views ?? 0;
  const edits = n.edits ?? 0;
  const parts = [
    views > 0 && `${views} view${views === 1 ? "" : "s"}`,
    edits > 0 && `${edits} edit${edits === 1 ? "" : "s"}`,
  ];
  return `${parts.filter(Boolean).join(", ")} this week`;
}

/** A soft ring around a hot doc, stronger the hotter it is. */
function drawGlow(ctx: CanvasRenderingContext2D, n: Node, heat: number, alpha: number): void {
  if (heat < GLOW_FROM) return;
  const r = radius(n);
  ctx.beginPath();
  ctx.arc(n.x ?? 0, n.y ?? 0, r + 3, 0, Math.PI * 2);
  ctx.globalAlpha = alpha * (0.25 + 0.45 * heat);
  ctx.lineWidth = 4;
  ctx.strokeStyle = HEAT;
  ctx.stroke();
}

/** The doc's activity this week as a small count on its top right. */
function drawBadge(ctx: CanvasRenderingContext2D, n: Node, alpha: number, palette: Palette): void {
  const activity = activityOf(n);
  if (activity <= 0) return;
  const r = radius(n);
  const text = badgeText(activity);
  const h = Math.max(5.5, r * 0.45);
  ctx.font = `600 ${h * 1.2}px system-ui, sans-serif`;
  const w = Math.max(h * 2, ctx.measureText(text).width + h);
  const cx = (n.x ?? 0) + r * 0.75;
  const cy = (n.y ?? 0) - r * 0.75;
  ctx.globalAlpha = alpha;
  ctx.beginPath();
  ctx.roundRect(cx - w / 2, cy - h, w, h * 2, h);
  ctx.fillStyle = HEAT;
  ctx.fill();
  ctx.lineWidth = 1.5;
  ctx.strokeStyle = palette.bg;
  ctx.stroke();
  ctx.fillStyle = "#fff";
  ctx.textAlign = "center";
  ctx.textBaseline = "middle";
  ctx.fillText(text, cx, cy + h * 0.05);
}

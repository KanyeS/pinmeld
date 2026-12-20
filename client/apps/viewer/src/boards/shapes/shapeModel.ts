/**
 * Drawings on a board: rectangles, ellipses, diamonds, lines, arrows, pen strokes and free text, with the styles a
 * whiteboard has (stroke and fill colours, fill pattern, stroke width and dashes, how sketchy, round or sharp corners,
 * opacity). Each one is a card of type "shape" in the board's `cards` map, so it moves, resizes, stacks, undoes and
 * syncs like every other card; older versions of the app leave cards they don't know alone.
 *
 * A shape's stored fields, besides a card's own (x, y, w, h, z, groups, locked):
 * - `kind`: which shape.
 * - `points`: lines, arrows and pen strokes, as a flat list [x0, y0, x1, y1, …] relative to the shape's top-left corner.
 *   Resizing scales them.
 * - `text`: a Y.Text: free text's words, or the label in the middle of a rectangle, ellipse or diamond.
 * - the style fields of {@link ShapeStyle}, each left out when it's the default.
 * - `seed`: fixes the hand-drawn wobble, so the shape looks the same on every screen and every time it's drawn.
 */

import * as Y from "yjs";

export type ShapeKind = "rectangle" | "ellipse" | "diamond" | "line" | "arrow" | "draw" | "text";

export const SHAPE_KINDS: ShapeKind[] = ["rectangle", "ellipse", "diamond", "line", "arrow", "draw", "text"];

/** Shapes drawn from their points rather than their box. */
export const LINEAR: ReadonlySet<ShapeKind> = new Set(["line", "arrow", "draw"]);

/** Shapes that can hold a label. */
export const CONTAINERS: ReadonlySet<ShapeKind> = new Set(["rectangle", "ellipse", "diamond"]);

export type FillStyle = "hachure" | "cross-hatch" | "solid";
export type StrokeStyle = "solid" | "dashed" | "dotted";
export type Edges = "sharp" | "round";
export type FontName = "sans" | "mono";
export type TextAlign = "left" | "center" | "right";
export type Arrowhead = "none" | "arrow" | "triangle" | "dot" | "bar";

export interface ShapeStyle {
  /** The line's colour. `undefined` is the theme's ink (dark on light, light on dark). */
  stroke?: string | undefined;
  /** "transparent" for none. */
  fill: string;
  fillStyle: FillStyle;
  strokeWidth: number;
  strokeStyle: StrokeStyle;
  /** 0 neat, 1 sketchy, 2 very sketchy. */
  roughness: number;
  edges: Edges;
  /** 0 to 100. */
  opacity: number;
  fontSize: number;
  font: FontName;
  align: TextAlign;
  startHead: Arrowhead;
  endHead: Arrowhead;
}

export const DEFAULT_STYLE: ShapeStyle = {
  fill: "transparent",
  fillStyle: "hachure",
  strokeWidth: 2,
  strokeStyle: "solid",
  roughness: 1,
  edges: "round",
  opacity: 100,
  fontSize: 20,
  font: "sans",
  align: "center",
  startHead: "none",
  endHead: "arrow",
};

/** The style fields, as stored. */
export const STYLE_KEYS = Object.keys({ stroke: 1, ...DEFAULT_STYLE }) as (keyof ShapeStyle)[];

/** Line colours: ink first, then a few that read on light and dark boards. */
export const STROKE_COLORS = ["", "#e03131", "#2f9e44", "#1971c2", "#f08c00", "#9c36b5", "#868e96"];
/** Fill colours: none first, then light tints. */
export const FILL_COLORS = ["transparent", "#ffc9c9", "#b2f2bb", "#a5d8ff", "#ffec99", "#eebefa", "#e9ecef"];
export const STROKE_WIDTHS = [1, 2, 4];
export const FONT_SIZES = [16, 20, 28, 36];

/** The ink colour in pictures made outside the app (exports), where there's no theme. */
export const INK = "#1e1e1e";

/** Font stacks: the app's own font (where it isn't loaded, as in an exported file, the system's), and code. */
export const FONTS: Record<FontName, string> = {
  sans: `"Outfit Variable", system-ui, -apple-system, "Segoe UI", Roboto, "Helvetica Neue", Arial, sans-serif`,
  mono: `ui-monospace, "Cascadia Code", "SF Mono", Menlo, Consolas, monospace`,
};

export interface ShapeData extends ShapeStyle {
  kind: ShapeKind;
  points?: number[] | undefined;
  seed: number;
}

const num = (v: unknown, fallback: number) => (typeof v === "number" && Number.isFinite(v) ? v : fallback);
const oneOf = <T extends string>(v: unknown, options: readonly T[], fallback: T): T =>
  options.includes(v as T) ? (v as T) : fallback;

export function isShapeKind(v: unknown): v is ShapeKind {
  return SHAPE_KINDS.includes(v as ShapeKind);
}

/** A shape's style as stored, with defaults filled in. Anything out of range counts as the default. */
export function readStyle(get: (key: string) => unknown): ShapeStyle {
  const stroke = get("stroke");
  const fill = get("fill");
  return {
    stroke: typeof stroke === "string" && stroke ? stroke : undefined,
    fill: typeof fill === "string" && fill ? fill : DEFAULT_STYLE.fill,
    fillStyle: oneOf(get("fillStyle"), ["hachure", "cross-hatch", "solid"], DEFAULT_STYLE.fillStyle),
    strokeWidth: Math.min(16, Math.max(0.5, num(get("strokeWidth"), DEFAULT_STYLE.strokeWidth))),
    strokeStyle: oneOf(get("strokeStyle"), ["solid", "dashed", "dotted"], DEFAULT_STYLE.strokeStyle),
    roughness: Math.min(2, Math.max(0, num(get("roughness"), DEFAULT_STYLE.roughness))),
    edges: oneOf(get("edges"), ["sharp", "round"], DEFAULT_STYLE.edges),
    opacity: Math.min(100, Math.max(0, num(get("opacity"), DEFAULT_STYLE.opacity))),
    fontSize: Math.min(200, Math.max(6, num(get("fontSize"), DEFAULT_STYLE.fontSize))),
    font: oneOf(get("font"), ["sans", "mono"], DEFAULT_STYLE.font),
    align: oneOf(get("align"), ["left", "center", "right"], DEFAULT_STYLE.align),
    startHead: oneOf(get("startHead"), ["none", "arrow", "triangle", "dot", "bar"], DEFAULT_STYLE.startHead),
    endHead: oneOf(get("endHead"), ["none", "arrow", "triangle", "dot", "bar"], DEFAULT_STYLE.endHead),
  };
}

/** The stored points, if they're a list of numbers in pairs. */
export function readPoints(v: unknown): number[] | undefined {
  if (!Array.isArray(v) || v.length < 2 || v.length % 2 !== 0) return undefined;
  return v.every((n) => typeof n === "number" && Number.isFinite(n)) ? (v as number[]) : undefined;
}

export function newSeed(): number {
  return Math.floor(Math.random() * 2 ** 31);
}

/** Writes a style's fields onto a stored shape, leaving out the defaults. */
export function writeStyle(map: Y.Map<unknown>, style: Partial<ShapeStyle>): void {
  for (const key of STYLE_KEYS) {
    if (!(key in style)) continue;
    const value = style[key];
    if (value === undefined || value === "" || value === DEFAULT_STYLE[key as keyof typeof DEFAULT_STYLE]) {
      if (map.has(key)) map.delete(key);
    } else if (map.get(key) !== value) map.set(key, value);
  }
}

/* ------------------------------------------------------------------ geometry */

export interface Pt {
  x: number;
  y: number;
}

export interface Box {
  x: number;
  y: number;
  w: number;
  h: number;
}

/** Pairs from a flat list. */
export function pairs(flat: number[]): Pt[] {
  const out: Pt[] = [];
  for (let i = 0; i + 1 < flat.length; i += 2) out.push({ x: flat[i]!, y: flat[i + 1]! });
  return out;
}

/**
 * Points on the board as a shape: the box around them (with room for the stroke) and the points relative to its corner,
 * rounded to tenths so the stored list stays small.
 */
export function fitPoints(points: Pt[], pad = 0): { box: Box; points: number[] } {
  let minX = Number.POSITIVE_INFINITY;
  let minY = Number.POSITIVE_INFINITY;
  let maxX = Number.NEGATIVE_INFINITY;
  let maxY = Number.NEGATIVE_INFINITY;
  for (const p of points) {
    minX = Math.min(minX, p.x);
    minY = Math.min(minY, p.y);
    maxX = Math.max(maxX, p.x);
    maxY = Math.max(maxY, p.y);
  }
  if (!points.length) return { box: { x: 0, y: 0, w: 1, h: 1 }, points: [] };
  const x = Math.floor(minX - pad);
  const y = Math.floor(minY - pad);
  const round = (n: number) => Math.round(n * 10) / 10;
  return {
    box: { x, y, w: Math.max(1, Math.ceil(maxX + pad) - x), h: Math.max(1, Math.ceil(maxY + pad) - y) },
    points: points.flatMap((p) => [round(p.x - x), round(p.y - y)]),
  };
}

/** Points stored for a box of `from` size, drawn in a box of `to` size (while it's being resized, or after). */
export function scalePoints(points: number[], from: { w: number; h: number }, to: { w: number; h: number }): number[] {
  const sx = from.w > 0 ? to.w / from.w : 1;
  const sy = from.h > 0 ? to.h / from.h : 1;
  if (sx === 1 && sy === 1) return points;
  return points.map((n, i) => Math.round(n * (i % 2 === 0 ? sx : sy) * 10) / 10);
}

/** Drops points closer than `min` to the last one kept (a pen stroke sends far more than it needs). */
export function thinPoints(points: Pt[], min = 1.5): Pt[] {
  const out: Pt[] = [];
  for (const p of points) {
    const last = out[out.length - 1];
    if (!last || Math.hypot(p.x - last.x, p.y - last.y) >= min) out.push(p);
  }
  const end = points[points.length - 1];
  if (end && out[out.length - 1] !== end && out.length > 0) out.push(end);
  return out;
}

/** Holding Shift: a box made square, or a line turned to the nearest 15°. */
export function constrain(start: Pt, end: Pt, kind: ShapeKind): Pt {
  const dx = end.x - start.x;
  const dy = end.y - start.y;
  if (kind === "line" || kind === "arrow") {
    const step = Math.PI / 12;
    const angle = Math.round(Math.atan2(dy, dx) / step) * step;
    const length = Math.hypot(dx, dy);
    return { x: start.x + Math.cos(angle) * length, y: start.y + Math.sin(angle) * length };
  }
  const side = Math.max(Math.abs(dx), Math.abs(dy));
  return { x: start.x + Math.sign(dx || 1) * side, y: start.y + Math.sign(dy || 1) * side };
}

/** The box dragged out from `a` to `b`, whichever way. */
export function boxBetween(a: Pt, b: Pt): Box {
  return { x: Math.min(a.x, b.x), y: Math.min(a.y, b.y), w: Math.abs(b.x - a.x), h: Math.abs(b.y - a.y) };
}

function distanceToSegment(p: Pt, a: Pt, b: Pt): number {
  const dx = b.x - a.x;
  const dy = b.y - a.y;
  const length = dx * dx + dy * dy;
  const t = length ? Math.max(0, Math.min(1, ((p.x - a.x) * dx + (p.y - a.y) * dy) / length)) : 0;
  return Math.hypot(p.x - (a.x + t * dx), p.y - (a.y + t * dy));
}

/** How far a point (relative to the shape's corner) is from a polyline. */
export function distanceToPolyline(p: Pt, points: Pt[]): number {
  if (points.length === 1) return Math.hypot(p.x - points[0]!.x, p.y - points[0]!.y);
  let best = Number.POSITIVE_INFINITY;
  for (let i = 1; i < points.length; i++) best = Math.min(best, distanceToSegment(p, points[i - 1]!, points[i]!));
  return best;
}

/** The outline of a box shape, as points (a diamond's corners, or an ellipse as a polygon). */
export function outline(kind: ShapeKind, w: number, h: number): Pt[] {
  if (kind === "diamond")
    return [
      { x: w / 2, y: 0 },
      { x: w, y: h / 2 },
      { x: w / 2, y: h },
      { x: 0, y: h / 2 },
      { x: w / 2, y: 0 },
    ];
  if (kind === "ellipse") {
    const out: Pt[] = [];
    for (let i = 0; i <= 48; i++) {
      const a = (i / 48) * Math.PI * 2;
      out.push({ x: w / 2 + (Math.cos(a) * w) / 2, y: h / 2 + (Math.sin(a) * h) / 2 });
    }
    return out;
  }
  return [
    { x: 0, y: 0 },
    { x: w, y: 0 },
    { x: w, y: h },
    { x: 0, y: h },
    { x: 0, y: 0 },
  ];
}

function inside(kind: ShapeKind, p: Pt, w: number, h: number): boolean {
  if (kind === "ellipse") {
    const nx = (p.x - w / 2) / (w / 2 || 1);
    const ny = (p.y - h / 2) / (h / 2 || 1);
    return nx * nx + ny * ny <= 1;
  }
  if (kind === "diamond") return Math.abs(p.x - w / 2) / (w / 2 || 1) + Math.abs(p.y - h / 2) / (h / 2 || 1) <= 1;
  return p.x >= 0 && p.y >= 0 && p.x <= w && p.y <= h;
}

/**
 * Whether a point on the board touches a shape: its line (within `slack`), or its inside when it's filled or is text.
 * An unfilled rectangle is only hit on its edge, as on paper.
 */
export function hitShape(
  shape: { kind: ShapeKind; x: number; y: number; w: number; h: number; points?: number[] | undefined; fill: string },
  at: Pt,
  slack: number,
): boolean {
  const p = { x: at.x - shape.x, y: at.y - shape.y };
  if (p.x < -slack || p.y < -slack || p.x > shape.w + slack || p.y > shape.h + slack) return false;
  if (shape.kind === "text") return true;
  if (LINEAR.has(shape.kind)) return distanceToPolyline(p, pairs(shape.points ?? [])) <= slack;
  if (shape.fill !== "transparent" && inside(shape.kind, p, shape.w, shape.h)) return true;
  return distanceToPolyline(p, outline(shape.kind, shape.w, shape.h)) <= slack;
}

/** Whether a segment from `a` to `b` (on the board) passes within `slack` of a shape's line: for the eraser. */
export function segmentHitsShape(
  shape: { kind: ShapeKind; x: number; y: number; w: number; h: number; points?: number[] | undefined; fill: string },
  a: Pt,
  b: Pt,
  slack: number,
): boolean {
  const steps = Math.max(1, Math.ceil(Math.hypot(b.x - a.x, b.y - a.y) / Math.max(2, slack / 2)));
  for (let i = 0; i <= steps; i++) {
    const t = i / steps;
    if (hitShape(shape, { x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t }, slack)) return true;
  }
  return false;
}

/**
 * The top rectangle, ellipse or diamond with `at` inside it (filled or not), for writing its label: double-clicking in an
 * empty shape, or clicking in one with the text tool, writes in it rather than on the board beneath.
 */
export function containerAt<
  T extends {
    id: string;
    type: string;
    kind?: ShapeKind | undefined;
    x: number;
    y: number;
    w: number;
    h: number;
    z: number;
    locked?: boolean | undefined;
  },
>(cards: T[], at: Pt): T | undefined {
  return cards
    .filter((c) => c.type === "shape" && c.kind && CONTAINERS.has(c.kind) && !c.locked)
    .filter((c) => inside(c.kind!, { x: at.x - c.x, y: at.y - c.y }, c.w, c.h))
    .sort((a, b) => b.z - a.z)[0];
}

/** Asks a shape on the board to open its text for typing (ShapeNode listens). */
export const EDIT_SHAPE = "pinmeld:edit-shape";
export function editShape(id: string): void {
  window.dispatchEvent(new CustomEvent(EDIT_SHAPE, { detail: id }));
}

/* ------------------------------------------------------------------ adding */

export interface NewShape {
  kind: ShapeKind;
  box: Box;
  points?: number[] | undefined;
  text?: string;
  style?: Partial<ShapeStyle>;
  groups?: string[] | undefined;
  locked?: boolean;
  seed?: number;
}

/** A shape's fields as a Y.Map, ready to go into the board's cards (the caller sets z). */
export function shapeMap(shape: NewShape): Y.Map<unknown> {
  const map = new Y.Map<unknown>();
  map.set("type", "shape");
  map.set("kind", shape.kind);
  map.set("x", Math.round(shape.box.x));
  map.set("y", Math.round(shape.box.y));
  map.set("w", Math.max(1, Math.round(shape.box.w)));
  map.set("h", Math.max(1, Math.round(shape.box.h)));
  map.set("seed", shape.seed ?? newSeed());
  if (shape.points) map.set("points", shape.points);
  if (shape.kind === "text" || CONTAINERS.has(shape.kind)) {
    const text = new Y.Text();
    if (shape.text) text.insert(0, shape.text);
    map.set("text", text);
  }
  if (shape.groups?.length) map.set("groups", shape.groups);
  if (shape.locked) map.set("locked", true);
  writeStyle(map, shape.style ?? {});
  return map;
}

/** The style a new shape of a kind starts with, from the style picked last. Text has no fill; lines have no fill. */
export function styleFor(kind: ShapeKind, picked: ShapeStyle): Partial<ShapeStyle> {
  const { fill, fillStyle, startHead, endHead, ...rest } = picked;
  if (kind === "arrow") return { ...rest, startHead, endHead };
  if (kind === "line" || kind === "draw" || kind === "text") return rest;
  return { ...rest, fill, fillStyle };
}

/**
 * A shape as SVG paths, in its own box (0,0 is its top-left corner): the hand-drawn outline and fill from Rough.js, a pen
 * stroke's outline from perfect-freehand, and arrowheads. The board draws these on screen and the exports draw the
 * same paths into their pictures, so a board looks the same everywhere. Nothing here touches the DOM.
 */

import { defined } from "@pinmeld/json";
import { getStroke } from "perfect-freehand";
import type { Options } from "roughjs/bin/core";
import { RoughGenerator } from "roughjs/bin/generator";
import { type Arrowhead, LINEAR, type Pt, pairs, type ShapeKind, type ShapeStyle } from "./shapeModel";

export interface ShapePath {
  d: string;
  /** "stroke": a line in `color`; "fill": an area in `color`. */
  paint: "stroke" | "fill";
  color: string;
  width?: number;
  dash?: string | undefined;
}

export interface Drawn {
  paths: ShapePath[];
  /** A plain outline for picking the shape with the pointer: its line, or its whole area when that counts. */
  hit: string;
  /** Whether clicking inside `hit` picks the shape (filled shapes), or only near its line. */
  hitInside: boolean;
}

export interface Drawable extends ShapeStyle {
  kind: ShapeKind;
  points?: number[] | undefined;
  seed: number;
}

const generator = new RoughGenerator();

function dashFor(style: ShapeStyle): string | undefined {
  const w = style.strokeWidth;
  if (style.strokeStyle === "dashed") return `${8 + w} ${8 + w * 2}`;
  if (style.strokeStyle === "dotted") return `${Math.max(1.5, w / 2)} ${6 + w * 2}`;
  return undefined;
}

function roughOptions(shape: Drawable, ink: string, filled: boolean): Options {
  const w = shape.strokeWidth;
  return defined({
    seed: shape.seed || 1,
    roughness: shape.roughness,
    bowing: shape.roughness ? 1 : 0,
    stroke: shape.stroke ?? ink,
    strokeWidth: w,
    fill: filled ? shape.fill : undefined,
    fillStyle: shape.fillStyle,
    fillWeight: Math.max(0.5, w / 2),
    hachureGap: w * 4 + 2,
    // Dashed lines drawn twice over look messy; a single pass reads as dashes.
    disableMultiStroke: shape.strokeStyle !== "solid" || shape.roughness === 0,
    preserveVertices: shape.roughness < 2,
    fixedDecimalPlaceDigits: 1,
  });
}

/** Paths for one Rough.js drawing: its line in the stroke colour (dashed if the style is), its fill in the fill colour. */
function fromRough(drawable: ReturnType<RoughGenerator["rectangle"]>, shape: Drawable, ink: string): ShapePath[] {
  const fills: ShapePath[] = [];
  const lines: ShapePath[] = [];
  const options = drawable.options;
  for (const set of drawable.sets) {
    const d = generator.opsToPath(set, 1);
    if (set.type === "path")
      lines.push({ d, paint: "stroke", color: shape.stroke ?? ink, width: shape.strokeWidth, dash: dashFor(shape) });
    else if (set.type === "fillPath") fills.push({ d, paint: "fill", color: options.fill ?? shape.fill });
    else fills.push({ d, paint: "stroke", color: options.fill ?? shape.fill, width: options.fillWeight });
  }
  // Fills first, so the line is on top of them.
  return [...fills, ...lines];
}

const f = (n: number) => Math.round(n * 10) / 10;

/** A rectangle with corners rounded the way a whiteboard does: up to 32 px, less on small boxes. */
export function roundedRect(w: number, h: number): string {
  const r = Math.min(32, Math.min(w, h) * 0.25);
  return `M ${f(r)} 0 L ${f(w - r)} 0 Q ${f(w)} 0 ${f(w)} ${f(r)} L ${f(w)} ${f(h - r)} Q ${f(w)} ${f(h)} ${f(w - r)} ${f(h)} L ${f(r)} ${f(h)} Q 0 ${f(h)} 0 ${f(h - r)} L 0 ${f(r)} Q 0 0 ${f(r)} 0 Z`;
}

function polyline(points: Pt[], close = false): string {
  if (!points.length) return "";
  return `M ${points.map((p) => `${f(p.x)} ${f(p.y)}`).join(" L ")}${close ? " Z" : ""}`;
}

/** A pen stroke's outline, as a filled path (smoothed through the midpoints of perfect-freehand's outline). */
export function penOutline(points: Pt[], strokeWidth: number): string {
  if (points.length === 0) return "";
  const outline = getStroke(
    points.map((p) => [p.x, p.y]),
    {
      size: strokeWidth * 3.5 + 1,
      thinning: 0.6,
      smoothing: 0.5,
      streamline: 0.5,
      simulatePressure: true,
      last: true,
    },
  );
  if (outline.length < 2) return "";
  const first = outline[0] as [number, number];
  let d = `M ${f(first[0])} ${f(first[1])} Q`;
  for (let i = 0; i < outline.length; i++) {
    const [x0, y0] = outline[i] as [number, number];
    const [x1, y1] = outline[(i + 1) % outline.length] as [number, number];
    d += ` ${f(x0)} ${f(y0)} ${f((x0 + x1) / 2)} ${f((y0 + y1) / 2)}`;
  }
  return `${d} Z`;
}

/** An arrowhead at `tip`, pointing away from `from`. */
function arrowhead(head: Arrowhead, from: Pt, tip: Pt, shape: Drawable, ink: string, length: number): ShapePath[] {
  if (head === "none") return [];
  const color = shape.stroke ?? ink;
  const angle = Math.atan2(tip.y - from.y, tip.x - from.x);
  // Big enough to see on a thick line, never longer than a third of a short arrow.
  const size = Math.min(Math.max(12, shape.strokeWidth * 5 + 8), Math.max(6, length / 3));
  const at = (a: number, s = size) => ({ x: tip.x - Math.cos(angle + a) * s, y: tip.y - Math.sin(angle + a) * s });
  const options = roughOptions(shape, ink, false);
  const solid = { ...shape, strokeStyle: "solid" as const };
  switch (head) {
    case "arrow":
      return fromRough(generator.linearPath([toArr(at(0.45)), toArr(tip), toArr(at(-0.45))], options), solid, ink);
    case "triangle":
      return fromRough(
        generator.polygon([toArr(tip), toArr(at(0.45)), toArr(at(-0.45))], {
          ...options,
          fill: color,
          fillStyle: "solid",
        }),
        solid,
        ink,
      );
    case "dot": {
      const r = Math.max(4, shape.strokeWidth * 2.5);
      return fromRough(
        generator.ellipse(tip.x, tip.y, r * 2, r * 2, { ...options, fill: color, fillStyle: "solid" }),
        solid,
        ink,
      );
    }
    case "bar":
      return fromRough(
        generator.line(...toArr(at(Math.PI / 2, size / 2)), ...toArr(at(-Math.PI / 2, size / 2)), options),
        solid,
        ink,
      );
  }
}

const toArr = (p: Pt): [number, number] => [p.x, p.y];

/** Where a box shape's outline is, as plain points or a path (for picking it with the pointer). */
function boxHit(kind: ShapeKind, w: number, h: number, edges: ShapeStyle["edges"]): string {
  if (kind === "ellipse")
    return `M 0 ${f(h / 2)} A ${f(w / 2)} ${f(h / 2)} 0 1 0 ${f(w)} ${f(h / 2)} A ${f(w / 2)} ${f(h / 2)} 0 1 0 0 ${f(h / 2)} Z`;
  if (kind === "diamond") return `M ${f(w / 2)} 0 L ${f(w)} ${f(h / 2)} L ${f(w / 2)} ${f(h)} L 0 ${f(h / 2)} Z`;
  return edges === "round" ? roundedRect(w, h) : `M 0 0 L ${f(w)} 0 L ${f(w)} ${f(h)} L 0 ${f(h)} Z`;
}

/**
 * Draws a shape in a box of `w` × `h` (its stored size, or the size it's being resized to). `points` are already in
 * that box. `ink` is the colour for "no colour picked" (the theme's text colour on screen, near-black in exports).
 */
export function drawShape(shape: Drawable, w: number, h: number, ink: string): Drawn {
  const filled = shape.fill !== "transparent";
  const options = roughOptions(shape, ink, filled);
  if (shape.kind === "text") return { paths: [], hit: boxHit("rectangle", w, h, "sharp"), hitInside: true };

  if (LINEAR.has(shape.kind)) {
    const pts = pairs(shape.points ?? []);
    if (shape.kind === "draw") {
      const d = penOutline(pts, shape.strokeWidth);
      return {
        paths: [{ d, paint: "fill", color: shape.stroke ?? ink }],
        hit: polyline(pts),
        hitInside: false,
      };
    }
    const arr = pts.map(toArr);
    const curved = shape.edges === "round" && arr.length > 2;
    const line = curved ? generator.curve(arr, options) : generator.linearPath(arr, options);
    const paths = fromRough(line, { ...shape, fill: "transparent" }, ink);
    if (shape.kind === "arrow" && pts.length >= 2) {
      const length = pts.reduce((sum, p, i) => (i ? sum + Math.hypot(p.x - pts[i - 1]!.x, p.y - pts[i - 1]!.y) : 0), 0);
      paths.push(...arrowhead(shape.endHead, pts[pts.length - 2]!, pts[pts.length - 1]!, shape, ink, length));
      paths.push(...arrowhead(shape.startHead, pts[1]!, pts[0]!, shape, ink, length));
    }
    return { paths, hit: polyline(pts), hitInside: false };
  }

  let drawable: ReturnType<RoughGenerator["rectangle"]>;
  if (shape.kind === "ellipse") drawable = generator.ellipse(w / 2, h / 2, w, h, options);
  else if (shape.kind === "diamond")
    drawable = generator.polygon(
      [
        [w / 2, 0],
        [w, h / 2],
        [w / 2, h],
        [0, h / 2],
      ],
      options,
    );
  else if (shape.edges === "round") drawable = generator.path(roundedRect(w, h), options);
  else drawable = generator.rectangle(0, 0, w, h, options);
  return { paths: fromRough(drawable, shape, ink), hit: boxHit(shape.kind, w, h, shape.edges), hitInside: filled };
}

/** The paths as SVG elements (for exports and the board's picture in docs). */
export function pathsSvg(paths: ShapePath[], opacity: number): string {
  const body = paths
    .map((p) =>
      p.paint === "fill"
        ? `<path d="${p.d}" fill="${attr(p.color)}" stroke="none"/>`
        : `<path d="${p.d}" fill="none" stroke="${attr(p.color)}" stroke-width="${p.width ?? 1}" stroke-linecap="round" stroke-linejoin="round"${p.dash ? ` stroke-dasharray="${p.dash}"` : ""}/>`,
    )
    .join("");
  return opacity < 100 ? `<g opacity="${opacity / 100}">${body}</g>` : body;
}

const attr = (s: string) => s.replace(/&/g, "&amp;").replace(/"/g, "&quot;").replace(/</g, "&lt;");

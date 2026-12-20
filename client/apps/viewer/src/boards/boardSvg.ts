import { readingOrder } from "./boardOutline";
import type { ArrowAnimation, ArrowSketch, Card } from "./boardTypes";
import { isMark, type RoutePoint, Router, routePath } from "./routing";
import { drawShape, pathsSvg } from "./shapes/shapeDraw";
import { DEFAULT_STYLE, FONTS, INK, LINEAR, type ShapeData } from "./shapes/shapeModel";

/** Draws a board as an SVG picture, from what's on it. Nothing here needs the page, so it can be tested. */

/** One card, ready to draw and list: where it is on the board and what it shows. */
export interface BoardItem {
  id: string;
  type: Card["type"];
  x: number;
  y: number;
  w: number;
  h: number;
  /** The column it's in, if any. */
  column?: string | undefined;
  /** A note's or column's own colour. */
  color?: string | undefined;
  /** Bold first line: a doc's title, a task's key and title, a link's title, a column's name. */
  title: string;
  /** Text under it: a note's text, a doc's opening, a link's description. */
  body: string;
  /** A small line: a task's status, a link's site, "Kanban" for a kanban's card. */
  meta?: string | undefined;
  /** Where it leads (docs, tasks, links). */
  url?: string | undefined;
  /** A picture card's image, as a data: URL. */
  image?: string | undefined;
  /** A chart card's lines: each series' values in order (null where there's none), drawn under its title. */
  chart?: (number | null)[][];
  /** Stacking order: higher is on top. */
  z?: number | undefined;
  /** Groups it's in, innermost first. */
  groups?: string[] | undefined;
  locked?: boolean | undefined;
  /** A drawing's shape and style (its text, if any, is `body`). */
  shape?: ShapeData;
}

export interface BoardConnection {
  from: string;
  to: string;
  label?: string | undefined;
  color?: string | undefined;
  /** Drawn by someone, or drawn by the board for a [[link]] or a pinned task. */
  kind: "drawn" | "link";
  /** Its dashes move along it (drawn arrows only). */
  animation?: ArrowAnimation | undefined;
  /** Drawn by hand with the arrow tool, in this style. */
  sketch?: ArrowSketch | undefined;
}

export interface BoardExportData {
  title: string;
  items: BoardItem[];
  connections: BoardConnection[];
}

/* ------------------------------------------------------------------ the picture (SVG) */

/** The width of `text` in `font`, for wrapping lines. */
export type Measure = (text: string, font: string) => number;

const FONT_FAMILY = `system-ui, -apple-system, "Segoe UI", Roboto, "Helvetica Neue", Arial, sans-serif`;

interface Font {
  size: number;
  weight: number;
}

const TITLE: Font = { size: 15, weight: 600 };
const BODY: Font = { size: 13, weight: 400 };
const META: Font = { size: 12, weight: 400 };
export const css = (font: Font) => `${font.weight} ${font.size}px ${FONT_FAMILY}`;

const PAD = 12;
const MARGIN = 48;

/** Light-theme colours (no theme variables: the picture has to stand on its own). */
export const COLOURS = {
  background: "#ffffff",
  text: "#1c1917",
  muted: "#71717a",
  card: "#ffffff",
  border: "#e4e4e7",
  column: "#f4f4f5",
  arrow: "#3f3f46",
  link: "#8b5cf6",
};

const esc = (s: string) =>
  s.replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]!);

/** One paragraph in lines that fit; a word wider than the line goes in pieces. */
function wrapParagraph(paragraph: string, fits: (line: string) => boolean): string[] {
  const lines: string[] = [];
  let line = "";
  for (let word of paragraph.split(/\s+/).filter(Boolean)) {
    if (line && fits(`${line} ${word}`)) {
      line = `${line} ${word}`;
      continue;
    }
    if (line) lines.push(line);
    while (!fits(word) && word.length > 1) {
      let cut = word.length - 1;
      while (cut > 1 && !fits(word.slice(0, cut))) cut--;
      lines.push(word.slice(0, cut));
      word = word.slice(cut);
    }
    line = word;
  }
  lines.push(line);
  return lines;
}

/**
 * `text` in lines that fit `width` (its own line breaks kept, runs of blank lines made one), at most `max` lines: the
 * last ends with … if there was more. Words wider than the line are cut.
 */
export function wrap(text: string, width: number, font: Font, max: number, measure: Measure): string[] {
  const fits = (line: string) => measure(line, css(font)) <= width;
  const lines = text.split("\n").flatMap((paragraph) => wrapParagraph(paragraph, fits));
  const tidy = lines.filter((l, i) => l || (i > 0 && lines[i - 1])); // one blank line at most
  while (tidy.length && !tidy[tidy.length - 1]) tidy.pop();
  while (tidy.length && !tidy[0]) tidy.shift();
  if (tidy.length <= max) return tidy;
  const shown = tidy.slice(0, Math.max(0, max));
  if (shown.length === 0) return shown;
  let last = shown[shown.length - 1]!;
  while (last && !fits(`${last}…`)) last = last.slice(0, -1);
  shown[shown.length - 1] = `${last}…`;
  return shown;
}

function textLines(lines: string[], x: number, y: number, lineHeight: number, font: Font, fill: string) {
  return lines
    .map(
      (line, i) =>
        `<text x="${x}" y="${y + i * lineHeight}" font-family="${esc(FONT_FAMILY)}" font-size="${font.size}" font-weight="${font.weight}" fill="${fill}">${esc(line)}</text>`,
    )
    .join("");
}

/** data-step="n" on a part that shows from step n, when the picture is played step by step (markedSteps). */
const stepMark = (step: number | undefined) => (step === undefined ? "" : ` data-step="${step}"`);

/** A drawing: its hand-drawn paths, and its text (free text, or a box shape's label) in its own font. */
function drawShapeItem(item: BoardItem, shape: ShapeData, measure: Measure, step?: number): string {
  const { x, y, w, h } = item;
  const drawn = drawShape(shape, w, h, INK);
  const parts = [pathsSvg(drawn.paths, 100)];
  const words = item.body.trim();
  if (words && !LINEAR.has(shape.kind)) {
    const font = `${shape.fontSize}px ${FONTS[shape.font]}`;
    const label = shape.kind !== "text";
    const width = label ? w * (shape.kind === "rectangle" ? 0.9 : 0.7) : w + 4;
    const lines = item.body.split("\n").flatMap((p) => wrapParagraph(p, (line) => measure(line, font) <= width));
    const lineHeight = shape.fontSize * 1.25;
    const top = label ? (h - lines.length * lineHeight) / 2 : 0;
    const anchor = shape.align === "left" ? "start" : shape.align === "right" ? "end" : "middle";
    const tx = label
      ? shape.align === "left"
        ? (w - width) / 2
        : shape.align === "right"
          ? w - (w - width) / 2
          : w / 2
      : shape.align === "left"
        ? 0
        : shape.align === "right"
          ? w
          : w / 2;
    parts.push(
      lines
        .map(
          (line, i) =>
            `<text x="${tx.toFixed(1)}" y="${(top + i * lineHeight + shape.fontSize).toFixed(1)}" text-anchor="${anchor}" font-family="${esc(FONTS[shape.font])}" font-size="${shape.fontSize}" fill="${esc(shape.stroke ?? INK)}">${esc(line)}</text>`,
        )
        .join(""),
    );
  }
  const opacity = shape.opacity < 100 ? ` opacity="${shape.opacity / 100}"` : "";
  return `<g${stepMark(step)} transform="translate(${x} ${y})"${opacity}>${parts.join("")}</g>`;
}

function drawItem(item: BoardItem, measure: Measure, step?: number): string {
  const { x, y, w, h } = item;
  if (item.shape) return drawShapeItem(item, item.shape, measure, step);
  const inner = w - 2 * PAD;
  if (item.type === "column") {
    const title = wrap(item.title, inner, TITLE, 1, measure);
    return `<g${stepMark(step)}><rect x="${x}" y="${y}" width="${w}" height="${h}" rx="14" fill="${esc(item.color ?? COLOURS.column)}" stroke="${COLOURS.border}"/>${textLines(title, x + PAD, y + 26, 20, TITLE, COLOURS.text)}</g>`;
  }
  const fill = item.type === "note" ? (item.color ?? "#fef3c7") : COLOURS.card;
  const parts = [
    `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="10" fill="${esc(fill)}" stroke="${item.type === "note" ? "none" : COLOURS.border}"/>`,
  ];
  if (item.type === "image" && item.image) {
    const clip = `clip-${item.id}`;
    parts.push(
      `<clipPath id="${esc(clip)}"><rect x="${x}" y="${y}" width="${w}" height="${h}" rx="10"/></clipPath>`,
      `<image href="${esc(item.image)}" x="${x}" y="${y}" width="${w}" height="${h}" preserveAspectRatio="xMidYMid slice" clip-path="url(#${esc(clip)})"/>`,
    );
    return `<g${stepMark(step)}>${parts.join("")}</g>`;
  }
  let at = y + PAD + 14;
  const room = (lineHeight: number) => Math.max(0, Math.floor((y + h - PAD - (at - lineHeight + 4)) / lineHeight));
  if (item.meta) {
    parts.push(textLines(wrap(item.meta, inner, META, 1, measure), x + PAD, at, 16, META, COLOURS.muted));
    at += 18;
  }
  if (item.title) {
    const lines = wrap(item.title, inner, TITLE, Math.min(3, Math.max(1, room(20))), measure);
    parts.push(textLines(lines, x + PAD, at, 20, TITLE, COLOURS.text));
    at += lines.length * 20 + 4;
  }
  if (item.chart) {
    if (item.body) {
      parts.push(textLines(wrap(item.body, inner, BODY, 1, measure), x + PAD, at, 18, BODY, COLOURS.muted));
      at += 18;
    }
    parts.push(chartLines(item.chart, { x: x + PAD, y: at, w: inner, h: y + h - PAD - at }));
    return `<g${stepMark(step)}>${parts.join("")}</g>`;
  }
  if (item.body) {
    const max = room(18);
    // A note's text is what it says; a doc's or link's is a preview, so it's quieter.
    const colour = item.type === "note" ? COLOURS.text : COLOURS.muted;
    if (max > 0) parts.push(textLines(wrap(item.body, inner, BODY, max, measure), x + PAD, at, 18, BODY, colour));
  }
  return `<g${stepMark(step)}>${parts.join("")}</g>`;
}

/** The chart palette's light colours, in its fixed order (metric-chart.css). */
const SERIES = ["#257de0", "#f47230", "#00b894", "#f2a600", "#ee7fac", "#008a17", "#6a4ce2", "#ec4647"];

/** A chart card's series as lines in a box, all on one scale, with a baseline. Gaps stay gaps. */
export function chartLines(series: (number | null)[][], box: { x: number; y: number; w: number; h: number }): string {
  if (box.h < 12 || box.w < 12) return "";
  const values = series.flat().filter((v): v is number => v !== null);
  if (values.length === 0) return "";
  const min = Math.min(0, ...values);
  const max = Math.max(...values) || 1;
  const toY = (v: number) => box.y + box.h - ((v - min) / (max - min || 1)) * box.h;
  const parts = [
    `<line x1="${box.x}" y1="${(box.y + box.h).toFixed(1)}" x2="${box.x + box.w}" y2="${(box.y + box.h).toFixed(1)}" stroke="${COLOURS.border}"/>`,
  ];
  series.forEach((points, slot) => {
    const step = points.length > 1 ? box.w / (points.length - 1) : 0;
    const runs: string[] = [];
    let run: string[] = [];
    points.forEach((v, i) => {
      if (v === null) {
        if (run.length) runs.push(run.join(" "));
        run = [];
      } else run.push(`${(box.x + i * step).toFixed(1)},${toY(v).toFixed(1)}`);
    });
    if (run.length) runs.push(run.join(" "));
    for (const r of runs)
      parts.push(
        `<polyline points="${r}" fill="none" stroke="${SERIES[slot % SERIES.length]}" stroke-width="2" stroke-linejoin="round"/>`,
      );
  });
  return parts.join("");
}

/** An arrow along its way round the cards (`route`, from the router that worked it out, which also places its label). */
function drawConnection(
  c: BoardConnection,
  route: RoutePoint[],
  router: Router,
  measure: Measure,
  step?: number,
): string {
  const start = route[0]!;
  const end = route[route.length - 1]!;
  const label = c.label ? connectionLabel(c.label, route, router, measure) : "";
  const colour = c.color ?? (c.kind === "link" ? COLOURS.link : COLOURS.arrow);
  if (c.sketch) {
    const drawn = drawShape(
      {
        ...DEFAULT_STYLE,
        ...c.sketch,
        stroke: c.color,
        kind: "arrow",
        points: route.flatMap((p) => [p.x, p.y]),
        // Rounding bends would swing the line out over the cards it's going round.
        edges: "sharp",
        seed: seedOf(`${c.from}>${c.to}`),
      },
      0,
      0,
      INK,
    );
    return `<g${stepMark(step)}>${pathsSvg(drawn.paths, 100)}${label}</g>`;
  }
  // Arrowhead: a small triangle at the end, pointing along the line.
  const before = route[route.length - 2]!;
  const angle = Math.atan2(end.y - before.y, end.x - before.x);
  const head = (spread: number) =>
    `${(end.x - 11 * Math.cos(angle - spread)).toFixed(1)},${(end.y - 11 * Math.sin(angle - spread)).toFixed(1)}`;
  const dash = c.animation ? ' stroke-dasharray="9 5"' : c.kind === "link" ? ' stroke-dasharray="6 4"' : "";
  const tag = route.length > 2 ? "path" : "line";
  const shape =
    tag === "path"
      ? `d="${routePath(route)}" fill="none"`
      : `x1="${start.x.toFixed(1)}" y1="${start.y.toFixed(1)}" x2="${end.x.toFixed(1)}" y2="${end.y.toFixed(1)}"`;
  const line = `<${tag} ${shape} stroke="${esc(colour)}" stroke-width="1.8"${dash}`;
  const parts = [
    c.animation ? `${line} class="edge-animation-${c.animation}">${ARROW_MOTION[c.animation]}</${tag}>` : `${line}/>`,
    `<polygon points="${end.x.toFixed(1)},${end.y.toFixed(1)} ${head(0.4)} ${head(-0.4)}" fill="${esc(colour)}"/>`,
  ];
  return `<g${stepMark(step)}>${parts.join("")}${label}</g>`;
}

/** An arrow's label, in a box on it: halfway along, or the nearest place that covers no card. */
function connectionLabel(text: string, route: RoutePoint[], router: Router, measure: Measure) {
  const [label = ""] = wrap(text, 220, BODY, 1, measure);
  const width = measure(label, css(BODY)) + 14;
  const { x: mx, y: my } = router.labelAt(route, { w: width, h: 22 });
  return `<rect x="${(mx - width / 2).toFixed(1)}" y="${(my - 11).toFixed(1)}" width="${width.toFixed(1)}" height="22" rx="6" fill="${COLOURS.background}" stroke="${COLOURS.border}"/>${textLines([label], mx - width / 2 + 7, my + 4.5, 18, BODY, COLOURS.text)}`;
}

/** A steady number from a string, so a hand-drawn arrow wobbles the same way every time. */
function seedOf(id: string): number {
  let h = 2166136261;
  for (let i = 0; i < id.length; i++) h = Math.imul(h ^ id.charCodeAt(i), 16777619);
  return (h >>> 0) % 2 ** 31;
}

/**
 * An animated arrow's dashes moving along it, as in a doc's diagrams: 14 px every 0.3 s (fast) or 0.8 s (slow), the
 * speeds the GIF export draws them at. SVG's own animation, so it moves wherever the picture is shown. The arrow also has
 * mermaid's class for it (edge-animation-fast or -slow), which is how the GIF export finds it.
 */
const ARROW_MOTION = {
  fast: '<animate attributeName="stroke-dashoffset" from="0" to="-140" dur="3s" repeatCount="indefinite"/>',
  slow: '<animate attributeName="stroke-dashoffset" from="0" to="-140" dur="8s" repeatCount="indefinite"/>',
};

/**
 * The step each card shows from, when the board is played step by step: a column (with its cards) or a card outside
 * columns is one step, in reading order, except that something an arrow someone drew points to comes after where the
 * arrow starts (an arrow that closes a loop is ignored). Fewer than two steps: none.
 */
export function boardSteps(data: BoardExportData): Map<string, number> {
  const byId = new Map(data.items.map((i) => [i.id, i]));
  const unitOf = (id: string) => {
    const item = byId.get(id);
    return item?.column && byId.get(item.column)?.type === "column" ? item.column : id;
  };
  // Drawings are part of the backdrop: they show from the start.
  const units = data.items.filter((i) => unitOf(i.id) === i.id && !i.shape).sort(readingOrder);
  if (units.length < 2) return new Map();
  const out = new Map<string, string[]>(units.map((u) => [u.id, []]));
  for (const c of data.connections) {
    if (c.kind !== "drawn") continue;
    const from = unitOf(c.from);
    const to = unitOf(c.to);
    if (from !== to && out.has(from) && out.has(to)) out.get(from)!.push(to);
  }
  // Arrows that close a loop (found depth first, in reading order) don't hold anything back.
  const before = new Map<string, Set<string>>(units.map((u) => [u.id, new Set()]));
  const state = new Map<string, "visiting" | "done">();
  const visit = (id: string) => {
    state.set(id, "visiting");
    for (const next of out.get(id)!) {
      if (state.get(next) === "visiting") continue;
      before.get(next)!.add(id);
      if (!state.has(next)) visit(next);
    }
    state.set(id, "done");
  };
  for (const u of units) if (!state.has(u.id)) visit(u.id);

  const step = new Map<string, number>();
  const shown = new Set<string>();
  while (shown.size < units.length) {
    const left = units.filter((u) => !shown.has(u.id));
    // The first, in reading order, with nothing left pointing to it (there always is one: loops are broken).
    const next = left.find((u) => [...before.get(u.id)!].every((b) => shown.has(b))) ?? left[0]!;
    step.set(next.id, shown.size);
    shown.add(next.id);
  }
  return new Map(data.items.map((i) => [i.id, i.shape ? 0 : (step.get(unitOf(i.id)) ?? 0)]));
}

/** The whole board as an SVG picture, fitted to what's on it, in the light theme. */
export function boardSvg(data: BoardExportData, measure: Measure): { svg: string; width: number; height: number } {
  const items = data.items;
  if (items.length === 0) {
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="400" height="160" viewBox="0 0 400 160"><rect width="400" height="160" fill="${COLOURS.background}"/>${textLines(["This board is empty."], 24, 84, 18, BODY, COLOURS.muted)}</svg>`;
    return { svg, width: 400, height: 160 };
  }
  const left = Math.min(...items.map((i) => i.x)) - MARGIN;
  const top = Math.min(...items.map((i) => i.y)) - MARGIN;
  const width = Math.ceil(Math.max(...items.map((i) => i.x + i.w)) + MARGIN - left);
  const height = Math.ceil(Math.max(...items.map((i) => i.y + i.h)) + MARGIN - top);
  const steps = boardSteps(data);
  const columns = items.filter((i) => i.type === "column").map((i) => drawItem(i, measure, steps.get(i.id)));
  const router = new Router();
  const routes = router.update(
    items.map(({ id, x, y, w, h, shape }) => ({ id, x, y, w, h, mark: !!shape && isMark(shape.kind) })),
    data.connections.map((c, i) => ({ id: String(i), from: c.from, to: c.to })),
  );
  const lines = data.connections.flatMap((c, i) => {
    const route = routes.get(String(i));
    // An arrow shows with the later of the two cards it joins.
    const step = steps.size ? Math.max(steps.get(c.from) ?? 0, steps.get(c.to) ?? 0) : undefined;
    return route && c.from !== c.to ? [drawConnection(c, route, router, measure, step)] : [];
  });
  const cards = items.filter((i) => i.type !== "column").map((i) => drawItem(i, measure, steps.get(i.id)));
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" class="board-picture" width="${width}" height="${height}" viewBox="${left} ${top} ${width} ${height}">
<title>${esc(data.title)}</title>
<rect x="${left}" y="${top}" width="${width}" height="${height}" fill="${COLOURS.background}"/>
${columns.join("\n")}
${lines.join("\n")}
${cards.join("\n")}
</svg>
`;
  return { svg, width, height };
}

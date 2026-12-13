import { publicOrigin } from "@pinmeld/docs/host";
import type * as Y from "yjs";
import { save } from "@/docs/doc-view/docExports";
import { taskHref } from "@/docs/doc-view/taskLinks";
import { type DocTree, docPath, docsApi } from "@/docs/docsApi";
import { kanbanApi, type TaskSummary } from "@/kanban/kanbanApi";
import { type BoardDoc, boardApi } from "./boardApi";
import boardCss from "./boardExport.css?raw";
import {
  type ArrowAnimation,
  type ArrowSketch,
  absolutePosition,
  type Card,
  readArrows,
  readCards,
} from "./boardModel";
import { excalidrawFile } from "./shapes/excalidraw";
import { drawShape, pathsSvg } from "./shapes/shapeDraw";
import { DEFAULT_STYLE, FONTS, INK, LINEAR, type ShapeData } from "./shapes/shapeModel";

/**
 * A canvas board as files: a picture of the whole board (SVG, or PNG and PDF made from it), drawn from the board's own
 * data rather than the screen (so no zoom, cursors or selections, and all of it, not just what's in view); an outline in
 * Markdown (columns and their cards, then the connections); a web page with both; and JSON with everything. The GIF plays
 * the picture step by step (boardSteps), with animated arrows moving, as a doc diagram's does.
 */

export type BoardExportFormat = "svg" | "png" | "gif" | "pdf" | "html" | "markdown" | "json" | "excalidraw";

/** One card, ready to draw and list: where it is on the board and what it shows. */
export interface BoardItem {
  id: string;
  type: Card["type"];
  x: number;
  y: number;
  w: number;
  h: number;
  /** The column it's in, if any. */
  column?: string;
  /** A note's or column's own colour. */
  color?: string;
  /** Bold first line: a doc's title, a task's key and title, a link's title, a column's name. */
  title: string;
  /** Text under it: a note's text, a doc's opening, a link's description. */
  body: string;
  /** A small line: a task's status, a link's site, "Kanban" for a kanban's card. */
  meta?: string;
  /** Where it leads (docs, tasks, links). */
  url?: string;
  /** A picture card's image, as a data: URL. */
  image?: string;
  /** Stacking order: higher is on top. */
  z?: number;
  /** Groups it's in, innermost first. */
  groups?: string[];
  locked?: boolean;
  /** A drawing's shape and style (its text, if any, is `body`). */
  shape?: ShapeData;
}

export interface BoardConnection {
  from: string;
  to: string;
  label?: string;
  color?: string;
  /** Drawn by someone, or drawn by the board for a [[link]] or a pinned task. */
  kind: "drawn" | "link";
  /** Its dashes move along it (drawn arrows only). */
  animation?: ArrowAnimation;
  /** Drawn by hand with the arrow tool, in this style. */
  sketch?: ArrowSketch;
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
const css = (font: Font) => `${font.weight} ${font.size}px ${FONT_FAMILY}`;

const PAD = 12;
const MARGIN = 48;

/** Light-theme colours (no theme variables: the picture has to stand on its own). */
const COLOURS = {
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

/** Where the line from one box's centre toward a point leaves the box. */
function edgePoint(box: BoardItem, toward: { x: number; y: number }) {
  const cx = box.x + box.w / 2;
  const cy = box.y + box.h / 2;
  const dx = toward.x - cx;
  const dy = toward.y - cy;
  if (dx === 0 && dy === 0) return { x: cx, y: cy };
  const scale = 1 / Math.max(Math.abs(dx) / (box.w / 2 || 1), Math.abs(dy) / (box.h / 2 || 1));
  return { x: cx + dx * scale, y: cy + dy * scale };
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
  if (item.body) {
    const max = room(18);
    // A note's text is what it says; a doc's or link's is a preview, so it's quieter.
    const colour = item.type === "note" ? COLOURS.text : COLOURS.muted;
    if (max > 0) parts.push(textLines(wrap(item.body, inner, BODY, max, measure), x + PAD, at, 18, BODY, colour));
  }
  return `<g${stepMark(step)}>${parts.join("")}</g>`;
}

function drawConnection(c: BoardConnection, from: BoardItem, to: BoardItem, measure: Measure, step?: number): string {
  const start = edgePoint(from, { x: to.x + to.w / 2, y: to.y + to.h / 2 });
  const end = edgePoint(to, { x: from.x + from.w / 2, y: from.y + from.h / 2 });
  const colour = c.color ?? (c.kind === "link" ? COLOURS.link : COLOURS.arrow);
  if (c.sketch) {
    const drawn = drawShape(
      {
        ...DEFAULT_STYLE,
        ...c.sketch,
        stroke: c.color,
        kind: "arrow",
        points: [start.x, start.y, end.x, end.y],
        seed: seedOf(`${c.from}>${c.to}`),
      },
      0,
      0,
      INK,
    );
    const label = c.label ? connectionLabel(c.label, start, end, measure) : "";
    return `<g${stepMark(step)}>${pathsSvg(drawn.paths, 100)}${label}</g>`;
  }
  // Arrowhead: a small triangle at the end, pointing along the line.
  const angle = Math.atan2(end.y - start.y, end.x - start.x);
  const head = (spread: number) =>
    `${(end.x - 11 * Math.cos(angle - spread)).toFixed(1)},${(end.y - 11 * Math.sin(angle - spread)).toFixed(1)}`;
  const dash = c.animation ? ' stroke-dasharray="9 5"' : c.kind === "link" ? ' stroke-dasharray="6 4"' : "";
  const line = `<line x1="${start.x.toFixed(1)}" y1="${start.y.toFixed(1)}" x2="${end.x.toFixed(1)}" y2="${end.y.toFixed(1)}" stroke="${esc(colour)}" stroke-width="1.8"${dash}`;
  const parts = [
    c.animation ? `${line} class="edge-animation-${c.animation}">${ARROW_MOTION[c.animation]}</line>` : `${line}/>`,
    `<polygon points="${end.x.toFixed(1)},${end.y.toFixed(1)} ${head(0.4)} ${head(-0.4)}" fill="${esc(colour)}"/>`,
  ];
  if (c.label) parts.push(connectionLabel(c.label, start, end, measure));
  return `<g${stepMark(step)}>${parts.join("")}</g>`;
}

/** An arrow's label, in a box halfway along it. */
function connectionLabel(
  text: string,
  start: { x: number; y: number },
  end: { x: number; y: number },
  measure: Measure,
) {
  const [label = ""] = wrap(text, 220, BODY, 1, measure);
  const width = measure(label, css(BODY)) + 14;
  const mx = (start.x + end.x) / 2;
  const my = (start.y + end.y) / 2;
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

/** Reading order: top to bottom, then left to right (things on about the same row count as one row). */
const readingOrder = (a: BoardItem, b: BoardItem) => Math.round((a.y - b.y) / 40) || a.x - b.x;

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
  const byId = new Map(items.map((i) => [i.id, i]));
  const steps = boardSteps(data);
  const columns = items.filter((i) => i.type === "column").map((i) => drawItem(i, measure, steps.get(i.id)));
  const lines = data.connections.flatMap((c) => {
    const from = byId.get(c.from);
    const to = byId.get(c.to);
    // An arrow shows with the later of the two cards it joins.
    const step = steps.size ? Math.max(steps.get(c.from) ?? 0, steps.get(c.to) ?? 0) : undefined;
    return from && to && from !== to ? [drawConnection(c, from, to, measure, step)] : [];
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

/* ------------------------------------------------------------------ the outline (Markdown) */

/** What a card is called in the outline and the connections: its title, or the start of a note. */
export function itemName(item: BoardItem): string {
  const text = item.title || item.body.split("\n").find((l) => l.trim()) || "";
  const short = text.length > 60 ? `${text.slice(0, 57).trimEnd()}…` : text;
  if (short) return short;
  if (item.shape) return SHAPE_NAMES[item.shape.kind];
  return item.type === "image" ? "Picture" : "Card";
}

const SHAPE_NAMES = {
  rectangle: "Rectangle",
  ellipse: "Ellipse",
  diamond: "Diamond",
  line: "Line",
  arrow: "Arrow",
  draw: "Drawing",
  text: "Text",
} as const;

const mdText = (s: string) => s.replace(/([\\`*_[\]])/g, "\\$1");

function outlineLine(item: BoardItem): string[] {
  const linked = (text: string) => (item.url ? `[${mdText(text)}](${item.url})` : mdText(text));
  const body = item.body.trim();
  switch (item.type) {
    case "doc": {
      const kind = item.meta ? `${item.meta}: ` : "Doc: ";
      return [`- ${kind}${linked(item.title)}${body ? ` — ${mdText(body.split("\n")[0]!)}` : ""}`];
    }
    case "task":
      return [`- Task: ${linked(item.title)}${item.meta ? ` · ${mdText(item.meta)}` : ""}`];
    case "link":
      return [`- Link: ${linked(item.title)}${body ? ` — ${mdText(body)}` : ""}`];
    case "image":
      return [`- Picture${item.title ? `: ${mdText(item.title)}` : ""}`];
    case "shape": {
      // Drawings are listed by what's written on them; lines and strokes without words aren't.
      const [first = "", ...rest] = body.split("\n");
      if (!first) return [];
      const kind = item.shape?.kind === "text" ? "Text" : SHAPE_NAMES[item.shape?.kind ?? "rectangle"];
      return [`- ${kind}: ${mdText(first)}`, ...rest.map((l) => (l.trim() ? `  ${mdText(l)}` : ""))];
    }
    default: {
      const [first = "", ...rest] = body.split("\n");
      return [`- Note: ${mdText(first)}`, ...rest.map((l) => (l.trim() ? `  ${mdText(l)}` : ""))];
    }
  }
}

/** The board as an outline: each column with its cards, the cards around them, then the connections. */
export function boardMarkdown(data: BoardExportData): string {
  const out = [`# ${data.title}`, ""];
  const columns = data.items.filter((i) => i.type === "column").sort(readingOrder);
  for (const column of columns) {
    out.push(`## ${mdText(column.title || "Column")}`, "");
    const inside = data.items.filter((i) => i.column === column.id).sort((a, b) => a.y - b.y);
    out.push(...(inside.length ? inside.flatMap(outlineLine) : ["_Empty._"]), "");
  }
  const loose = data.items
    .filter((i) => i.type !== "column" && !i.column && !(i.shape && !i.body.trim()))
    .sort(readingOrder);
  if (loose.length)
    out.push(columns.length ? "## Elsewhere on the board" : "## Cards", "", ...loose.flatMap(outlineLine), "");
  const byId = new Map(data.items.map((i) => [i.id, i]));
  const connections = data.connections.flatMap((c) => {
    const from = byId.get(c.from);
    const to = byId.get(c.to);
    if (!from || !to) return [];
    const label = c.label ? ` (${mdText(c.label)})` : c.kind === "link" ? " (linked)" : "";
    return [`- ${mdText(itemName(from))} → ${mdText(itemName(to))}${label}`];
  });
  if (connections.length) out.push("## Connections", "", ...connections, "");
  return `${out.join("\n").trimEnd()}\n`;
}

/* ------------------------------------------------------------------ everything (JSON) */

export function boardJson(data: BoardExportData): string {
  return `${JSON.stringify(
    {
      title: data.title,
      exportedAt: new Date().toISOString(),
      cards: data.items.map(({ image, ...item }) => ({
        ...item,
        // Pictures are referred to, not embedded: they can be large.
        hasPicture: item.type === "image" ? Boolean(image) : undefined,
      })),
      connections: data.connections,
    },
    null,
    2,
  )}\n`;
}

/* ------------------------------------------------------------------ from the live board */

/** A picture card's image, as a data: URL (null if it can't be read). */
async function imageData(boardId: string, mediaId: string): Promise<string | null> {
  try {
    const response = await fetch(`/api/boards/${boardId}/media/${mediaId}`, { credentials: "same-origin" });
    if (!response.ok) return null;
    const blob = await response.blob();
    return await new Promise<string>((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => resolve(String(reader.result));
      reader.onerror = () => reject(reader.error);
      reader.readAsDataURL(blob);
    });
  } catch {
    return null;
  }
}

/** The cards' drawn sizes, from the board on screen (notes and docs grow with what's in them). */
function drawnSizes(): Map<string, { w: number; h: number }> {
  const sizes = new Map<string, { w: number; h: number }>();
  for (const node of document.querySelectorAll<HTMLElement>(".react-flow__node[data-id]")) {
    if (node.offsetWidth > 0 && node.offsetHeight > 0) {
      sizes.set(node.dataset.id!, { w: node.offsetWidth, h: node.offsetHeight });
    }
  }
  return sizes;
}

const CATEGORY = { todo: "To do", doing: "In progress", done: "Done" } as const;

interface Lookups {
  orgId: string;
  origin: string;
  docInfo: Map<string, BoardDoc>;
  tasks: Map<string, TaskSummary>;
  pictures: Map<string, string | null>;
}

type Placement = Pick<BoardItem, "id" | "type" | "x" | "y" | "w" | "h" | "column" | "z" | "groups" | "locked">;

/** A card's content, for drawing and listing. */
function toItem(card: Card, base: Placement, { orgId, origin, docInfo, tasks, pictures }: Lookups): BoardItem {
  switch (card.type) {
    case "doc": {
      const info = docInfo.get(card.docId);
      const kind = info?.kind === "kanban" ? "Kanban" : info?.kind === "board" ? "Board" : undefined;
      return {
        ...base,
        title: info?.title ?? "A doc you can't open",
        body: info?.excerpt ?? "",
        meta: kind,
        url: info ? origin + docPath(orgId, info.id) : undefined,
      };
    }
    case "note":
      return { ...base, color: card.color, title: "", body: card.text.toString() };
    case "task": {
      const task = tasks.get(`${card.kanbanId}/${card.taskId}`);
      return {
        ...base,
        title: task ? `${task.key} ${task.title}` : card.key,
        body: "",
        meta: task ? `${task.column} · ${CATEGORY[task.category]}` : undefined,
        url: task ? origin + taskHref(task) : undefined,
      };
    }
    case "link": {
      let host = card.url;
      try {
        host = new URL(card.url).host;
      } catch {
        // not a full address: shown as it is
      }
      return { ...base, title: card.title ?? card.url, body: card.description ?? "", meta: host, url: card.url };
    }
    case "image":
      return { ...base, title: card.alt ?? "", body: "", image: pictures.get(card.id) ?? undefined };
    case "shape": {
      const {
        id: _,
        x: _x,
        y: _y,
        w: _w,
        h: _h,
        z: _z,
        parent: _p,
        color: _c,
        groups: _g,
        locked: _l,
        type: _t,
        text,
        ...shape
      } = card;
      return { ...base, title: "", body: text?.toString() ?? "", shape };
    }
    default:
      return { ...base, color: card.color, title: card.title, body: "" };
  }
}

/**
 * Reads the board once, for an export: every card with its content, and every arrow, drawn or linked. Cards are the size
 * they're drawn on screen, unless `onScreen` is false (the board isn't open: a picture of it in a doc), when they're the
 * size saved with them.
 */
export async function gatherBoard(options: {
  orgId: string;
  boardId: string;
  title: string;
  doc: Y.Doc;
  onScreen?: boolean;
}): Promise<BoardExportData> {
  const { orgId, boardId, doc } = options;
  const origin = publicOrigin();
  const cards = readCards(doc);
  const byId = new Map(cards.map((c) => [c.id, c]));
  const sizes = options.onScreen === false ? new Map<string, { w: number; h: number }>() : drawnSizes();

  const docIds = [...new Set(cards.flatMap((c) => (c.type === "doc" ? [c.docId] : [])))];
  const kanbanIds = [...new Set(cards.flatMap((c) => (c.type === "task" ? [c.kanbanId] : [])))];
  const [previews, graph, taskLists, images] = await Promise.all([
    docIds.length ? boardApi.cards(boardId, docIds).catch(() => []) : Promise.resolve([]),
    docsApi.graph(orgId).catch(() => null),
    Promise.all(kanbanIds.map((id) => kanbanApi.boardTasks(id).catch(() => [] as TaskSummary[]))),
    Promise.all(
      cards.flatMap((c) =>
        c.type === "image" ? [imageData(boardId, c.mediaId).then((data) => [c.id, data] as const)] : [],
      ),
    ),
  ]);
  const docInfo = new Map(previews.map((d) => [d.id, d]));
  const tasks = new Map(taskLists.flat().map((t) => [`${t.kanbanId}/${t.taskId}`, t]));
  const pictures = new Map(images);

  const lookups: Lookups = { orgId, origin, docInfo, tasks, pictures };
  const items: BoardItem[] = cards.map((card) => {
    const at = absolutePosition(card, byId);
    const size = sizes.get(card.id) ?? { w: card.w, h: card.h };
    // Drawings are the size they're stored at (lines and strokes are fitted to their points).
    const drawn = card.type === "shape" && card.kind !== "text" ? { w: card.w, h: card.h } : size;
    return toItem(
      card,
      {
        id: card.id,
        type: card.type,
        x: at.x,
        y: at.y,
        w: drawn.w,
        h: drawn.h,
        column: card.parent,
        z: card.z,
        groups: card.groups,
        locked: card.locked,
      },
      lookups,
    );
  });

  const connections: BoardConnection[] = readArrows(doc)
    .filter((a) => byId.has(a.from) && byId.has(a.to))
    .map((a) => ({
      from: a.from,
      to: a.to,
      label: a.label,
      color: a.color,
      kind: "drawn" as const,
      animation: a.animation,
      sketch: a.sketch,
    }));
  // As on the board: arrows for [[links]] between docs on it, and from pinned tasks to their kanban, doc and parent.
  const cardOfDoc = new Map(cards.flatMap((c) => (c.type === "doc" ? [[c.docId, c.id] as const] : [])));
  const cardOfTask = new Map(
    cards.flatMap((c) => (c.type === "task" ? [[`${c.kanbanId}/${c.taskId}`, c.id] as const] : [])),
  );
  const seen = new Set<string>();
  const link = (from: string | undefined, to: string | undefined) => {
    if (!from || !to || from === to || seen.has(`${from}>${to}`)) return;
    seen.add(`${from}>${to}`);
    connections.push({ from, to, kind: "link" });
  };
  for (const edge of graph?.edges ?? []) {
    if (edge.source.startsWith("d:") && edge.target.startsWith("d:")) {
      link(cardOfDoc.get(edge.source.slice(2)), cardOfDoc.get(edge.target.slice(2)));
    }
  }
  for (const card of cards) {
    if (card.type !== "task") continue;
    const task = tasks.get(`${card.kanbanId}/${card.taskId}`);
    link(cardOfDoc.get(card.kanbanId), card.id);
    if (task?.linkedDocId) link(card.id, cardOfDoc.get(task.linkedDocId));
    if (task?.parentTaskId) link(cardOfTask.get(`${card.kanbanId}/${task.parentTaskId}`), card.id);
  }
  return { title: options.title, items, connections };
}

/** Text widths, with a canvas. */
export function canvasMeasure(): Measure {
  const ctx = document.createElement("canvas").getContext("2d");
  return (text, font) => {
    if (!ctx) return text.length * 7.5;
    ctx.font = font;
    return ctx.measureText(text).width;
  };
}

/** The picture as a PNG: twice its size, at most 8,000 pixels across or down. */
export async function boardPng(svg: string, width: number, height: number): Promise<Blob> {
  const scale = Math.min(2, 8000 / width, 8000 / height);
  const url = URL.createObjectURL(new Blob([svg], { type: "image/svg+xml;charset=utf-8" }));
  try {
    const image = new Image();
    await new Promise<void>((resolve, reject) => {
      image.onload = () => resolve();
      image.onerror = () => reject(new Error("the browser couldn't read the picture"));
      image.src = url;
    });
    const canvas = document.createElement("canvas");
    canvas.width = Math.round(width * scale);
    canvas.height = Math.round(height * scale);
    const ctx = canvas.getContext("2d");
    if (!ctx) throw new Error("no canvas");
    ctx.drawImage(image, 0, 0, canvas.width, canvas.height);
    return await new Promise<Blob>((resolve, reject) =>
      canvas.toBlob((b) => (b ? resolve(b) : reject(new Error("couldn't make the picture"))), "image/png"),
    );
  } finally {
    URL.revokeObjectURL(url);
  }
}

/** The picture, then the outline, as one page (for HTML, and for printing to PDF). */
export async function boardHtml(data: BoardExportData, svg: string, width: number, height: number): Promise<string> {
  const { exportPage, renderForExport } = await import("@pinmeld/docs/docExport");
  const outline = await renderForExport(boardMarkdown(data).replace(/^# .*\n+/, ""));
  const shape = width >= height ? "board-export-landscape" : "board-export-portrait";
  const body = `<figure class="board-export-picture ${shape}">${svg}</figure>
<section class="board-export-outline">${outline.outerHTML}</section>`;
  return exportPage(data.title, body, { css: boardCss });
}

/** Exports the board as it is now (including changes being made live): a download, or the print dialog for PDF. */
export async function exportBoard(
  format: BoardExportFormat,
  options: { orgId: string; boardId: string; title: string; doc: Y.Doc; tree: DocTree },
): Promise<void> {
  const [{ exportFileName, printHtml }, data] = await Promise.all([
    import("@pinmeld/docs/docExport"),
    gatherBoard(options),
  ]);
  const file = (ext: string) => exportFileName(options.title, ext);
  if (format === "markdown") {
    return save(new Blob([boardMarkdown(data)], { type: "text/markdown;charset=utf-8" }), file("md"));
  }
  if (format === "json") return save(new Blob([boardJson(data)], { type: "application/json" }), file("json"));
  if (format === "excalidraw") {
    const scene = excalidrawFile(data.items, data.connections, publicOrigin());
    return save(new Blob([scene], { type: "application/vnd.excalidraw+json" }), file("excalidraw"));
  }
  const { svg, width, height } = boardSvg(data, canvasMeasure());
  switch (format) {
    case "svg":
      return save(new Blob([svg], { type: "image/svg+xml" }), file("svg"));
    case "png":
      return save(await boardPng(svg, width, height), file("png"));
    case "gif": {
      const [{ svgGif }, { markedSteps }] = await Promise.all([
        import("@pinmeld/docs/diagramExport"),
        import("@pinmeld/docs/diagramSteps"),
      ]);
      return save(await svgGif(svg, COLOURS.background, async (el) => markedSteps(el)), file("gif"));
    }
    case "html":
      return save(
        new Blob([await boardHtml(data, svg, width, height)], { type: "text/html;charset=utf-8" }),
        file("html"),
      );
    case "pdf":
      return printHtml(options.title, await boardHtml(data, svg, width, height));
  }
}

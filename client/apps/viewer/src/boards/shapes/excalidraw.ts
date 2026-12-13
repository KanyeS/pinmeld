/**
 * Boards to and from Excalidraw (excalidraw.com and the apps built on it): `.excalidraw` files, and its clipboard, so
 * drawings copy and paste both ways.
 *
 * To Excalidraw: drawings become the same elements with the same style (the styles match one to one); notes, docs,
 * tasks and links become rectangles with their text in them (and the address in the element's link); columns become
 * frames holding their cards; pictures go in as images; arrows between cards become arrows bound to both ends.
 *
 * From Excalidraw: rectangles, ellipses, diamonds, lines, arrows, pen strokes and text become drawings; an arrow bound
 * to two shapes becomes one of the board's arrows between them (so it follows them); frames become dashed boxes with
 * their name; images are uploaded as pictures; embedded web pages become link cards. Rotation isn't kept.
 */

import type * as Y from "yjs";
import type { BoardConnection, BoardItem } from "../boardExport";
import type { Clip } from "./arrange";
import {
  type Arrowhead,
  CONTAINERS,
  DEFAULT_STYLE,
  type FontName,
  fitPoints,
  INK,
  isShapeKind,
  newSeed,
  pairs,
  readStyle,
  type ShapeKind,
  type ShapeStyle,
  STYLE_KEYS,
} from "./shapeModel";

/** An Excalidraw element: the fields we read and write (it has more; it fills in what's missing when it opens a file). */
export interface XElement {
  id: string;
  type: string;
  x: number;
  y: number;
  width: number;
  height: number;
  angle?: number;
  strokeColor?: string;
  backgroundColor?: string;
  fillStyle?: string;
  strokeWidth?: number;
  strokeStyle?: string;
  roughness?: number;
  opacity?: number;
  groupIds?: string[];
  frameId?: string | null;
  roundness?: { type: number } | null;
  seed?: number;
  version?: number;
  versionNonce?: number;
  isDeleted?: boolean;
  boundElements?: { type: string; id: string }[] | null;
  updated?: number;
  link?: string | null;
  locked?: boolean;
  // text
  text?: string;
  originalText?: string;
  fontSize?: number;
  fontFamily?: number;
  textAlign?: string;
  verticalAlign?: string;
  containerId?: string | null;
  lineHeight?: number;
  autoResize?: boolean;
  // lines, arrows, pen strokes
  points?: [number, number][];
  startBinding?: { elementId: string; focus: number; gap: number } | null;
  endBinding?: { elementId: string; focus: number; gap: number } | null;
  startArrowhead?: string | null;
  endArrowhead?: string | null;
  lastCommittedPoint?: null;
  pressures?: number[];
  simulatePressure?: boolean;
  elbowed?: boolean;
  // images and frames
  fileId?: string;
  status?: string;
  scale?: [number, number];
  name?: string | null;
}

export interface XFile {
  mimeType: string;
  id: string;
  dataURL: string;
  created: number;
}

export interface XScene {
  type: "excalidraw";
  version: 2;
  source: string;
  elements: XElement[];
  appState: { viewBackgroundColor: string; gridSize: number | null };
  files: Record<string, XFile>;
}

/* ------------------------------------------------------------------ to Excalidraw */

const FONT_IDS: Record<FontName, number> = { sans: 2, mono: 3 };
const HEAD_OUT: Record<Arrowhead, string | null> = {
  none: null,
  arrow: "arrow",
  triangle: "triangle",
  dot: "circle",
  bar: "bar",
};
const NOTE_INK = "#1e1e1e";

function base(id: string, type: string, box: { x: number; y: number; w: number; h: number }): XElement {
  return {
    id,
    type,
    x: round(box.x),
    y: round(box.y),
    width: round(box.w),
    height: round(box.h),
    angle: 0,
    strokeColor: INK,
    backgroundColor: "transparent",
    fillStyle: "solid",
    strokeWidth: 2,
    strokeStyle: "solid",
    roughness: 1,
    opacity: 100,
    groupIds: [],
    frameId: null,
    roundness: null,
    seed: newSeed(),
    version: 1,
    versionNonce: newSeed(),
    isDeleted: false,
    boundElements: null,
    updated: Date.now(),
    link: null,
    locked: false,
  };
}

const round = (n: number) => Math.round(n * 100) / 100;

/** Roughly how wide a line of text is (Excalidraw measures again when it opens the file). */
const textWidth = (line: string, size: number) => line.length * size * 0.55;

function textElement(
  id: string,
  text: string,
  box: { x: number; y: number; w: number; h: number },
  style: { fontSize: number; font: FontName; align: string; color: string; vertical?: string },
  containerId: string | null,
): XElement {
  const lines = text.split("\n");
  const width = Math.min(box.w, Math.max(...lines.map((l) => textWidth(l, style.fontSize)), style.fontSize));
  const height = lines.length * style.fontSize * 1.25;
  const inBox = containerId !== null;
  return {
    ...base(id, "text", {
      x: inBox ? box.x + (box.w - width) / 2 : box.x,
      y: inBox && style.vertical !== "top" ? box.y + (box.h - height) / 2 : box.y,
      w: inBox ? width : box.w,
      h: height,
    }),
    strokeColor: style.color,
    text,
    originalText: text,
    fontSize: style.fontSize,
    fontFamily: FONT_IDS[style.font],
    textAlign: style.align,
    verticalAlign: style.vertical ?? (inBox ? "middle" : "top"),
    containerId,
    lineHeight: 1.25,
    autoResize: !inBox,
  };
}

/** A card's or drawing's style fields as Excalidraw's. */
function styled(el: XElement, style: Partial<ShapeStyle>, kind?: ShapeKind): XElement {
  const s = { ...DEFAULT_STYLE, ...style };
  return {
    ...el,
    strokeColor: s.stroke ?? INK,
    backgroundColor: s.fill,
    fillStyle: s.fillStyle,
    strokeWidth: s.strokeWidth,
    strokeStyle: s.strokeStyle,
    roughness: s.roughness,
    opacity: s.opacity,
    roundness:
      s.edges === "round"
        ? kind === "rectangle"
          ? { type: 3 }
          : kind === "diamond" || kind === "line" || kind === "arrow"
            ? { type: 2 }
            : null
        : null,
  };
}

/** Links an element to the text or arrow bound to it. */
function bind(el: XElement, type: "text" | "arrow", id: string): void {
  el.boundElements = [...(el.boundElements ?? []), { type, id }];
}

/** Where the line from a box's centre toward a point leaves the box. */
function edgePoint(box: BoardItem, toward: { x: number; y: number }) {
  const cx = box.x + box.w / 2;
  const cy = box.y + box.h / 2;
  const dx = toward.x - cx;
  const dy = toward.y - cy;
  if (dx === 0 && dy === 0) return { x: cx, y: cy };
  const scale = 1 / Math.max(Math.abs(dx) / (box.w / 2 || 1), Math.abs(dy) / (box.h / 2 || 1));
  return { x: cx + dx * scale, y: cy + dy * scale };
}

/** What a card says, for the rectangle that stands for it. */
function cardText(item: BoardItem): string {
  const lines = [item.meta, item.title, item.body.split("\n").slice(0, 4).join("\n")].filter((l) => l?.trim());
  return lines.join("\n").slice(0, 600);
}

/** A board's cards and arrows as Excalidraw elements, bottom first, with the pictures they use. */
export function toExcalidraw(
  items: BoardItem[],
  connections: BoardConnection[],
): {
  elements: XElement[];
  files: Record<string, XFile>;
} {
  const elements: XElement[] = [];
  const files: Record<string, XFile> = {};
  const byId = new Map<string, XElement>();
  const ordered = [...items].sort(
    (a, b) => (a.type === "column" ? 0 : 1) - (b.type === "column" ? 0 : 1) || (a.z ?? 0) - (b.z ?? 0),
  );
  const add = (el: XElement) => {
    elements.push(el);
    byId.set(el.id, el);
    return el;
  };

  for (const item of ordered) {
    const box = { x: item.x, y: item.y, w: item.w, h: item.h };
    const common = { groupIds: [...(item.groups ?? [])], locked: !!item.locked, frameId: item.column ?? null };
    const shape = item.shape;
    if (shape) {
      const kind = shape.kind;
      if (kind === "text") {
        add({
          ...textElement(item.id, item.body, box, { ...shape, color: shape.stroke ?? INK }, null),
          ...common,
          opacity: shape.opacity,
        });
        continue;
      }
      if (kind === "line" || kind === "arrow" || kind === "draw") {
        const pts = pairs(shape.points ?? []);
        const first = pts[0] ?? { x: 0, y: 0 };
        const el = styled(
          base(item.id, kind === "draw" ? "freedraw" : kind, {
            x: item.x + first.x,
            y: item.y + first.y,
            w: item.w,
            h: item.h,
          }),
          shape,
          kind,
        );
        Object.assign(el, common, {
          backgroundColor: "transparent",
          seed: shape.seed,
          points: pts.map((p) => [round(p.x - first.x), round(p.y - first.y)]),
          lastCommittedPoint: null,
        });
        if (kind === "draw") Object.assign(el, { pressures: [], simulatePressure: true, roundness: null });
        else
          Object.assign(el, {
            startBinding: null,
            endBinding: null,
            startArrowhead: kind === "arrow" ? HEAD_OUT[shape.startHead] : null,
            endArrowhead: kind === "arrow" ? HEAD_OUT[shape.endHead] : null,
            ...(kind === "arrow" ? { elbowed: false } : null),
          });
        add(el);
        continue;
      }
      const el = add({ ...styled(base(item.id, kind, box), shape, kind), ...common, seed: shape.seed });
      if (item.body.trim() && CONTAINERS.has(kind)) {
        const label = textElement(`${item.id}-label`, item.body, box, { ...shape, color: shape.stroke ?? INK }, el.id);
        bind(el, "text", label.id);
        add({ ...label, ...common, opacity: shape.opacity });
      }
      continue;
    }

    if (item.type === "column") {
      add({ ...base(item.id, "frame", box), ...common, frameId: null, name: item.title || "Column", roughness: 0 });
      continue;
    }
    if (item.type === "image" && item.image?.startsWith("data:")) {
      const fileId = `file-${item.id}`;
      files[fileId] = {
        id: fileId,
        mimeType: item.image.slice(5, item.image.indexOf(";")) || "image/png",
        dataURL: item.image,
        created: Date.now(),
      };
      add({
        ...base(item.id, "image", box),
        ...common,
        strokeColor: "transparent",
        fileId,
        status: "saved",
        scale: [1, 1],
      });
      continue;
    }
    // Notes, docs, tasks, links (and pictures that couldn't be read): a box with what they say in it.
    const note = item.type === "note";
    const el = add({
      ...base(item.id, "rectangle", box),
      ...common,
      strokeColor: note ? "transparent" : INK,
      backgroundColor: note ? (item.color ?? "#fef3c7") : "#ffffff",
      fillStyle: "solid",
      roughness: note ? 1 : 0,
      strokeWidth: 1,
      roundness: { type: 3 },
      link: item.url ?? null,
    });
    const words = item.type === "image" ? item.title || "Picture" : cardText(item);
    if (words) {
      const label = textElement(
        `${item.id}-label`,
        words,
        { x: box.x + 12, y: box.y + 12, w: box.w - 24, h: box.h - 24 },
        { fontSize: 16, font: "sans", align: "left", color: NOTE_INK, vertical: "top" },
        el.id,
      );
      bind(el, "text", label.id);
      add({ ...label, ...common });
    }
  }

  // Arrows between cards: bound to both, so they follow in Excalidraw too.
  const boxes = new Map(items.map((i) => [i.id, i]));
  connections.forEach((c, n) => {
    const from = boxes.get(c.from);
    const to = boxes.get(c.to);
    const a = byId.get(c.from);
    const b = byId.get(c.to);
    if (!from || !to || !a || !b) return;
    const start = edgePoint(from, { x: to.x + to.w / 2, y: to.y + to.h / 2 });
    const end = edgePoint(to, { x: from.x + from.w / 2, y: from.y + from.h / 2 });
    const id = `arrow-${n}-${c.from.slice(0, 8)}-${c.to.slice(0, 8)}`;
    const sketch = c.sketch;
    const el = add({
      ...styled(
        base(id, "arrow", { x: start.x, y: start.y, w: Math.abs(end.x - start.x), h: Math.abs(end.y - start.y) }),
        {
          stroke: c.color ?? (c.kind === "link" ? "#8b5cf6" : undefined),
          strokeWidth: sketch?.strokeWidth ?? 2,
          strokeStyle: sketch?.strokeStyle ?? (c.kind === "link" ? "dashed" : "solid"),
          roughness: sketch?.roughness ?? 0,
          edges: "round",
        },
        "arrow",
      ),
      points: [
        [0, 0],
        [round(end.x - start.x), round(end.y - start.y)],
      ],
      lastCommittedPoint: null,
      startBinding: { elementId: a.id, focus: 0, gap: 4 },
      endBinding: { elementId: b.id, focus: 0, gap: 4 },
      startArrowhead: HEAD_OUT[sketch?.startHead ?? "none"],
      endArrowhead: HEAD_OUT[sketch?.endHead ?? "arrow"],
      elbowed: false,
    });
    bind(a, "arrow", el.id);
    bind(b, "arrow", el.id);
    if (c.label) {
      const mid = { x: (start.x + end.x) / 2, y: (start.y + end.y) / 2 };
      const label = textElement(
        `${id}-label`,
        c.label,
        { x: mid.x - 80, y: mid.y - 12, w: 160, h: 24 },
        { fontSize: 16, font: "sans", align: "center", color: el.strokeColor ?? INK },
        el.id,
      );
      bind(el, "text", label.id);
      add(label);
    }
  });
  return { elements, files };
}

/** A whole `.excalidraw` file. */
export function excalidrawFile(items: BoardItem[], connections: BoardConnection[], source: string): string {
  const { elements, files } = toExcalidraw(items, connections);
  const scene: XScene = {
    type: "excalidraw",
    version: 2,
    source,
    elements,
    appState: { viewBackgroundColor: "#ffffff", gridSize: null },
    files,
  };
  return `${JSON.stringify(scene, null, 2)}\n`;
}

/* ------------------------------------------------------------------ the clipboard */

/** A copied card as an item to draw in Excalidraw, from its stored fields (no lookups: the clipboard is written now). */
function clipItem(
  card: Clip["cards"][number],
  describe: (fields: Record<string, unknown>) => Partial<BoardItem>,
): BoardItem {
  const f = card.fields;
  const text = (v: unknown) => (v && typeof v === "object" && "$text" in v ? String(v.$text) : "");
  const item: BoardItem = {
    id: card.id,
    type: f.type as BoardItem["type"],
    x: Number(f.x) || 0,
    y: Number(f.y) || 0,
    w: Number(f.w) || 160,
    h: Number(f.h) || 100,
    z: Number(f.z) || 0,
    groups: Array.isArray(f.groups) ? (f.groups as string[]) : undefined,
    color: typeof f.color === "string" ? f.color : undefined,
    title: typeof f.title === "string" ? f.title : "",
    body: text(f.text),
    url: typeof f.url === "string" ? f.url : undefined,
    ...describe(f),
  };
  if (f.type === "shape" && isShapeKind(f.kind)) {
    item.shape = {
      kind: f.kind,
      points: Array.isArray(f.points) ? (f.points as number[]) : undefined,
      seed: Number(f.seed) || 1,
      ...readStyle((key) => f[key]),
    };
  }
  return item;
}

/**
 * What goes on the clipboard when cards are copied: Excalidraw's clipboard (so they paste into Excalidraw), with the
 * exact copy for pasting into a board alongside it. `describe` adds what a card shows that isn't stored on it (a doc's
 * title).
 */
export function toClipboardText(
  _doc: Y.Doc,
  clip: Clip,
  describe: (fields: Record<string, unknown>) => Partial<BoardItem> = () => ({}),
): string {
  const items = clip.cards.map((c) => clipItem(c, describe));
  const connections: BoardConnection[] = clip.arrows.map((a) => ({
    from: a.from,
    to: a.to,
    label: typeof a.fields.label === "string" ? a.fields.label : undefined,
    color: typeof a.fields.color === "string" ? a.fields.color : undefined,
    kind: "drawn",
    sketch:
      a.fields.sketch === true
        ? (({ strokeWidth, strokeStyle, roughness, startHead, endHead }) => ({
            strokeWidth,
            strokeStyle,
            roughness,
            startHead,
            endHead,
          }))(readStyle((key) => a.fields[key]))
        : undefined,
  }));
  const { elements, files } = toExcalidraw(items, connections);
  return JSON.stringify({ type: "excalidraw/clipboard", elements, files, pinmeld: clip });
}

/** A picture in something pasted or opened: uploaded, then added as a picture card. */
export interface PendingImage {
  dataURL: string;
  mimeType: string;
  x: number;
  y: number;
  w: number;
  h: number;
  z: number;
}

/** What was pasted: our own copy if it's there, else Excalidraw's elements made into cards. */
export function fromClipboardText(text: string): (Clip & { images?: PendingImage[] }) | null {
  if (!text.trimStart().startsWith("{")) return null;
  let value: unknown;
  try {
    value = JSON.parse(text);
  } catch {
    return null;
  }
  const v = value as { type?: string; elements?: unknown; files?: unknown; pinmeld?: unknown };
  if (v.pinmeld && typeof v.pinmeld === "object") return v.pinmeld as Clip;
  if ((v.type === "excalidraw/clipboard" || v.type === "excalidraw") && Array.isArray(v.elements))
    return fromExcalidraw(v.elements as XElement[], (v.files ?? {}) as Record<string, XFile>);
  return null;
}

/* ------------------------------------------------------------------ from Excalidraw */

const HEAD_IN: Record<string, Arrowhead> = {
  arrow: "arrow",
  bar: "bar",
  dot: "dot",
  circle: "dot",
  circle_outline: "dot",
  triangle: "triangle",
  triangle_outline: "triangle",
  diamond: "triangle",
  diamond_outline: "triangle",
};

/** Code fonts stay code; every other font, hand-drawn ones too, comes in as the board's own. */
const fontIn = (id: number | undefined): FontName => (id === 3 || id === 8 ? "mono" : "sans");

/** Excalidraw's near-black is our ink, so it follows the theme. */
const strokeIn = (c: string | undefined): string | undefined =>
  !c || c === "transparent" || /^#(1e1e1e|000000|000)$/i.test(c) ? undefined : c;

/** Style fields to store, from an element (only what differs from our defaults). */
function styleIn(el: XElement, text?: XElement): Record<string, unknown> {
  const style: Partial<ShapeStyle> = {
    stroke: strokeIn(text && el.type === "text" ? text.strokeColor : el.strokeColor),
    fill: el.backgroundColor && el.backgroundColor !== "transparent" ? el.backgroundColor : "transparent",
    fillStyle: el.fillStyle === "cross-hatch" ? "cross-hatch" : el.fillStyle === "solid" ? "solid" : "hachure",
    strokeWidth: el.strokeWidth ?? 2,
    strokeStyle: el.strokeStyle === "dashed" ? "dashed" : el.strokeStyle === "dotted" ? "dotted" : "solid",
    roughness: Math.max(0, Math.min(2, el.roughness ?? 1)),
    edges: el.roundness ? "round" : "sharp",
    opacity: el.opacity ?? 100,
  };
  const t = text ?? (el.type === "text" ? el : undefined);
  if (t) {
    style.fontSize = t.fontSize ?? 20;
    style.font = fontIn(t.fontFamily);
    style.align = t.textAlign === "left" ? "left" : t.textAlign === "right" ? "right" : "center";
    if (el.type !== "text" && text?.strokeColor && strokeIn(text.strokeColor) !== style.stroke && !style.stroke)
      style.stroke = strokeIn(text.strokeColor);
  }
  if (el.type === "arrow") {
    style.startHead = HEAD_IN[el.startArrowhead ?? ""] ?? "none";
    style.endHead = HEAD_IN[el.endArrowhead ?? ""] ?? "none";
  }
  const out: Record<string, unknown> = {};
  for (const key of STYLE_KEYS) {
    const value = style[key];
    if (value !== undefined && value !== DEFAULT_STYLE[key as keyof typeof DEFAULT_STYLE]) out[key] = value;
  }
  return out;
}

/** Excalidraw elements as a clip of cards (and pictures to upload), ready to paste onto a board. */
export function fromExcalidraw(all: XElement[], files: Record<string, XFile> = {}): Clip & { images: PendingImage[] } {
  const elements = all.filter((e) => e && !e.isDeleted && typeof e.id === "string");
  const byId = new Map(elements.map((e) => [e.id, e]));
  const labels = new Map<string, XElement>();
  for (const e of elements)
    if (e.type === "text" && e.containerId && byId.has(e.containerId)) labels.set(e.containerId, e);
  const clip: Clip & { images: PendingImage[] } = { cards: [], arrows: [], images: [] };
  const made = new Set<string>();
  const words = (e: XElement | undefined) => (e ? (e.originalText ?? e.text ?? "") : "");

  elements.forEach((el, z) => {
    const common = {
      type: "shape",
      seed: el.seed ?? newSeed(),
      z: z + 1,
      ...(el.groupIds?.length ? { groups: [...el.groupIds] } : null),
    };
    const box = { x: el.x, y: el.y, w: Math.abs(el.width) || 1, h: Math.abs(el.height) || 1 };
    switch (el.type) {
      case "rectangle":
      case "ellipse":
      case "diamond": {
        const label = labels.get(el.id);
        clip.cards.push({
          id: el.id,
          fields: {
            ...common,
            kind: el.type,
            x: box.x,
            y: box.y,
            w: box.w,
            h: box.h,
            text: { $text: words(label) },
            ...styleIn(el, label),
          },
        });
        made.add(el.id);
        break;
      }
      case "frame":
      case "magicframe":
        clip.cards.push({
          id: el.id,
          fields: {
            ...common,
            kind: "rectangle",
            x: box.x,
            y: box.y,
            w: box.w,
            h: box.h,
            text: { $text: el.name ?? "" },
            strokeStyle: "dashed",
            roughness: 0,
            edges: "sharp",
            fontSize: 16,
            font: "sans",
          },
        });
        made.add(el.id);
        break;
      case "text": {
        if (el.containerId && byId.has(el.containerId)) break; // a label: it went with its shape or arrow
        clip.cards.push({
          id: el.id,
          fields: {
            ...common,
            kind: "text",
            x: box.x,
            y: box.y,
            w: Math.max(24, box.w),
            h: box.h,
            text: { $text: words(el) },
            ...styleIn(el),
          },
        });
        made.add(el.id);
        break;
      }
      case "freedraw":
      case "line":
      case "arrow": {
        const points = (el.points ?? []).map(([px, py]) => ({ x: el.x + px, y: el.y + py }));
        if (points.length < 2 && el.type !== "freedraw") break;
        const kind = el.type === "freedraw" ? "draw" : el.type;
        const fitted = fitPoints(
          points.length ? points : [{ x: el.x, y: el.y }],
          kind === "draw" ? (el.strokeWidth ?? 2) * 2 + 2 : 0,
        );
        clip.cards.push({
          id: el.id,
          fields: {
            ...common,
            kind,
            x: fitted.box.x,
            y: fitted.box.y,
            w: fitted.box.w,
            h: fitted.box.h,
            points: fitted.points,
            ...styleIn(el),
          },
        });
        made.add(el.id);
        break;
      }
      case "image": {
        const file = el.fileId ? files[el.fileId] : undefined;
        if (file?.dataURL?.startsWith("data:image/"))
          clip.images.push({ dataURL: file.dataURL, mimeType: file.mimeType, ...box, z: z + 1 });
        break;
      }
      case "embeddable":
      case "iframe":
        if (el.link && /^https?:\/\//i.test(el.link)) {
          clip.cards.push({
            id: el.id,
            fields: { type: "link", url: el.link, x: box.x, y: box.y, w: box.w, h: Math.min(box.h, 160), z: z + 1 },
          });
          made.add(el.id);
        }
        break;
    }
  });

  // An arrow bound to two shapes that came across: one of the board's arrows between them, which follows them.
  for (const el of elements) {
    if (el.type !== "arrow" || (el.points?.length ?? 0) !== 2) continue;
    const from = el.startBinding?.elementId;
    const to = el.endBinding?.elementId;
    if (!from || !to || from === to || !made.has(from) || !made.has(to)) continue;
    const fromCard = clip.cards.find((c) => c.id === from);
    const toCard = clip.cards.find((c) => c.id === to);
    const linear = (k: unknown) => k === "line" || k === "arrow" || k === "draw";
    if (!fromCard || !toCard || linear(fromCard.fields.kind) || linear(toCard.fields.kind)) continue;
    const style = styleIn(el);
    const label = words(labels.get(el.id));
    clip.cards = clip.cards.filter((c) => c.id !== el.id);
    clip.arrows.push({
      from,
      to,
      fields: {
        sketch: true,
        ...(style.stroke ? { color: style.stroke } : null),
        ...Object.fromEntries(
          Object.entries(style).filter(([k]) =>
            ["strokeWidth", "strokeStyle", "roughness", "startHead", "endHead"].includes(k),
          ),
        ),
        ...(label ? { label } : null),
      },
    });
  }
  return clip;
}

/** Whether parsed JSON is an Excalidraw file. */
export function isExcalidrawScene(value: unknown): value is XScene {
  const v = value as XScene | null;
  return !!v && v.type === "excalidraw" && Array.isArray(v.elements);
}

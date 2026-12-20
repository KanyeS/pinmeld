import type { Clip } from "./arrange";
import type { XElement, XFile, XScene } from "./excalidrawFormat";
import {
  type Arrowhead,
  DEFAULT_STYLE,
  type FontName,
  fitPoints,
  newSeed,
  type ShapeStyle,
  STYLE_KEYS,
} from "./shapeModel";

/** Reads Excalidraw files and clipboard text as a board's shapes and arrows. */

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

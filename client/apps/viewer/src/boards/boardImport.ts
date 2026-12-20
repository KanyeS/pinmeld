import { asObject, isObject } from "@pinmeld/json";
import type * as Y from "yjs";
import { DocSession } from "@/docs/collab";
import { loadTask } from "@/docs/doc-view/taskLinks";
import { summaryDocs } from "@/docs/links";
import { type DocTree, docsApi } from "@/lib/docsApi";
import type { TaskSummary } from "@/lib/kanbanApi";
import {
  addArrow,
  addCard,
  addShape,
  arrowAnimation,
  CARD_SIZES,
  LOCAL,
  NOTE_COLORS,
  updateArrow,
  updateCard,
} from "./boardModel";
import { summaryMarkdown } from "./boardSummary";
import type { ArrowAnimation, ArrowSketch, CardType } from "./boardTypes";
import { uploadImage } from "./media";
import { type Clip, pasteClip } from "./shapes/arrange";
import type { XElement, XFile } from "./shapes/excalidrawFormat";
import { fromExcalidraw, type PendingImage } from "./shapes/fromExcalidraw";
import { isShapeKind, readPoints, readStyle, type ShapeData } from "./shapes/shapeModel";

/**
 * A board from our JSON export: cards where they were, their sizes and colours, columns with their cards, and the
 * arrows people drew (the board draws the ones for links itself). Doc and task cards go back to the same docs and tasks
 * when they're in this organisation; ones that aren't, and pictures (the export doesn't carry them), become notes
 * saying what they were.
 */

export interface ImportedCard {
  id: string;
  type: CardType;
  x: number;
  y: number;
  w: number;
  h: number;
  column?: string | undefined;
  color?: string | undefined;
  title: string;
  body: string;
  meta?: string | undefined;
  url?: string | undefined;
  /** A drawing's shape and style. */
  shape?: ShapeData | undefined;
  groups?: string[] | undefined;
  z?: number | undefined;
  locked?: boolean | undefined;
}

export interface ImportedBoard {
  cards: ImportedCard[];
  arrows: {
    from: string;
    to: string;
    label?: string | undefined;
    color?: string | undefined;
    animation?: ArrowAnimation | undefined;
    sketch?: ArrowSketch | undefined;
  }[];
  /** From an Excalidraw file: its drawings as they'll be pasted, and pictures to upload. */
  excalidraw?: Clip & { images: PendingImage[] };
}

/** An Excalidraw file as a board to import. */
export function boardFromExcalidraw(value: { elements: XElement[]; files?: Record<string, XFile> }): ImportedBoard {
  const clip = fromExcalidraw(value.elements, value.files ?? {});
  if (!clip.cards.length && !clip.images.length) throw new Error("there's nothing in this drawing");
  return { cards: [], arrows: [], excalidraw: clip };
}

/** Whether parsed JSON looks like our board export. */
export function isBoardJson(value: unknown): boolean {
  const v = value as { cards?: unknown; connections?: unknown } | null;
  return !!v && Array.isArray(v.cards) && Array.isArray(v.connections);
}

const num = (v: unknown, fallback: number) => (typeof v === "number" && Number.isFinite(v) ? v : fallback);
const str = (v: unknown) => (typeof v === "string" ? v : undefined);
const TYPES: CardType[] = ["doc", "note", "image", "link", "column", "task", "chart", "table", "shape"];

/** The board in our JSON export, checked: unknown card types and arrows to missing cards are left out. */
export function boardFromJson(value: unknown): ImportedBoard {
  if (!isBoardJson(value)) throw new Error("this JSON isn't a board export");
  const v = value as { cards: unknown[]; connections: unknown[] };
  const cards = v.cards.flatMap((c): ImportedCard[] => {
    const card = asObject(c);
    const id = str(card.id);
    const type = card.type as CardType;
    if (!id || !TYPES.includes(type)) return [];
    const size = CARD_SIZES[type];
    let shape: ShapeData | undefined;
    if (type === "shape") {
      const s = asObject(card.shape);
      if (!isShapeKind(s.kind)) return [];
      const points = readPoints(s.points);
      if ((s.kind === "line" || s.kind === "arrow" || s.kind === "draw") && !points) return [];
      shape = { kind: s.kind, points, seed: num(s.seed, 1), ...readStyle((key) => s[key]) };
    }
    const groups = Array.isArray(card.groups) ? card.groups.filter((g): g is string => typeof g === "string") : [];
    return [
      {
        id,
        type,
        x: num(card.x, 0),
        y: num(card.y, 0),
        // Drawings keep their size (a line can be thin); cards have a least size to be readable.
        w: shape ? Math.max(1, num(card.w, size.w)) : Math.max(80, num(card.w, size.w)),
        h: shape ? Math.max(1, num(card.h, size.h)) : Math.max(40, num(card.h, size.h)),
        shape,
        groups: groups.length ? groups : undefined,
        z: num(card.z, 0),
        locked: card.locked === true ? true : undefined,
        column: str(card.column),
        color: str(card.color),
        title: str(card.title) ?? "",
        body: str(card.body) ?? "",
        meta: str(card.meta),
        url: str(card.url),
      },
    ];
  });
  const ids = new Set(cards.map((c) => c.id));
  const arrows = v.connections.flatMap((a) => {
    const arrow = asObject(a);
    const from = str(arrow.from);
    const to = str(arrow.to);
    // Arrows for links are drawn by the board from the docs themselves.
    if (!from || !to || arrow.kind === "link" || !ids.has(from) || !ids.has(to)) return [];
    const sketch = isObject(arrow.sketch) ? arrow.sketch : undefined;
    const style = sketch ? readStyle((key) => sketch[key]) : undefined;
    return [
      {
        from,
        to,
        label: str(arrow.label),
        color: str(arrow.color),
        animation: arrowAnimation(arrow.animation),
        sketch: style
          ? {
              strokeWidth: style.strokeWidth,
              strokeStyle: style.strokeStyle,
              roughness: style.roughness,
              startHead: style.startHead,
              endHead: style.endHead,
            }
          : undefined,
      },
    ];
  });
  return { cards, arrows };
}

/** A note standing in for a card that can't come back as it was. */
function stand(card: ImportedCard, what: string): string {
  const lines = [`${what}: ${card.title || "(untitled)"}`];
  if (card.body) lines.push(card.body);
  if (card.url) lines.push(card.url);
  return lines.join("\n");
}

interface Lookups {
  docIds: Set<string>;
  byTitle: Map<string, string>;
  tasks: Map<string, TaskSummary | null>;
}

/** Adds one card as it was, or as a note saying what it was when it can't come back as it was. */
function placeCard(
  doc: Y.Doc,
  card: ImportedCard,
  { docIds, byTitle, tasks }: Lookups,
): { id: string; asNote: boolean } {
  const note = (what: string) => ({
    id: addCard(doc, card, { type: "note", text: stand(card, what), color: NOTE_COLORS[5] }),
    asNote: true,
  });
  const as = (id: string) => ({ id, asNote: false });
  switch (card.type) {
    case "column":
      return as(addCard(doc, card, { type: "column", title: card.title }));
    case "shape":
      return card.shape
        ? as(
            addShape(doc, {
              kind: card.shape.kind,
              box: card,
              points: card.shape.points,
              text: card.body,
              style: card.shape,
              groups: card.groups,
              seed: card.shape.seed,
            }),
          )
        : note("Drawing");
    case "note":
      return as(addCard(doc, card, { type: "note", text: card.body, color: card.color }));
    case "link":
      return card.url
        ? as(
            addCard(doc, card, { type: "link", url: card.url, title: card.title, description: card.body || undefined }),
          )
        : note("Link");
    case "doc": {
      const fromUrl = card.url ? /\/docs\/([0-9a-f-]{36})/i.exec(card.url)?.[1] : undefined;
      const docId = fromUrl && docIds.has(fromUrl) ? fromUrl : byTitle.get(card.title.toLowerCase());
      return docId ? as(addCard(doc, card, { type: "doc", docId })) : note(card.meta ?? "Doc");
    }
    case "task": {
      const key = card.url ? /[?&]task=([A-Z][A-Z0-9]{1,9}-\d+)/.exec(card.url)?.[1] : undefined;
      const task = key ? tasks.get(key) : null;
      return task
        ? as(addCard(doc, card, { type: "task", kanbanId: task.kanbanId, taskId: task.taskId, key: task.key }))
        : note("Task");
    }
    case "chart":
      // Its numbers came from a data source this board may not reach: it comes back as what it showed.
      return note("Chart");
    case "table":
      // Its data source may not be this organisation's: it comes back as the columns it listed.
      return note("Table");
    case "image":
      return note("Picture");
  }
}

/**
 * A card's size, colour, and the column it's in (positions in a column are relative to it). Fields left out are kept;
 * undefined would remove them.
 */
function placement(card: ImportedCard, byId: Map<string, ImportedCard>, ids: Map<string, string>) {
  const column = card.column ? byId.get(card.column) : undefined;
  const parent = card.column ? ids.get(card.column) : undefined;
  const coloured = card.type === "column" || card.type === "note";
  return {
    w: card.w,
    h: card.h,
    ...(card.color && coloured ? { color: card.color } : {}),
    ...(parent && column ? { parent, x: card.x - column.x, y: card.y - column.y } : {}),
  };
}

/** Puts the cards and arrows on the board, in one change. Returns how many cards became notes. */
function fillBoard(doc: Y.Doc, data: ImportedBoard, lookups: Lookups): number {
  const byId = new Map(data.cards.map((c) => [c.id, c]));
  const ids = new Map<string, string>();
  let asNotes = 0;
  doc.transact(() => {
    // Columns first, so cards can go in them; then the rest in their stacking order.
    const ordered = [...data.cards].sort(
      (a, b) => (a.type === "column" ? 0 : 1) - (b.type === "column" ? 0 : 1) || (a.z ?? 0) - (b.z ?? 0),
    );
    for (const card of ordered) {
      const { id, asNote } = placeCard(doc, card, lookups);
      if (asNote) asNotes++;
      ids.set(card.id, id);
      updateCard(doc, id, placement(card, byId, ids));
      if (card.groups && !asNote) updateCard(doc, id, { groups: card.groups });
      if (card.locked && !asNote) updateCard(doc, id, { locked: true });
    }
    for (const arrow of data.arrows) {
      const from = ids.get(arrow.from);
      const to = ids.get(arrow.to);
      const id = from && to ? addArrow(doc, from, to, arrow.sketch && { ...arrow.sketch, color: arrow.color }) : null;
      if (id && (arrow.label || arrow.color || arrow.animation)) {
        updateArrow(doc, id, { label: arrow.label, color: arrow.color, animation: arrow.animation });
      }
    }
    // An Excalidraw drawing goes where it was drawn.
    if (data.excalidraw?.cards.length) pasteClip(doc, data.excalidraw, { offset: 0 });
  }, LOCAL);
  return asNotes;
}

/** Uploads an Excalidraw file's pictures to the board and puts them where they were. */
async function placeImages(doc: Y.Doc, boardId: string, images: PendingImage[]): Promise<number> {
  let failed = 0;
  for (const image of images) {
    try {
      const blob = await (await fetch(image.dataURL)).blob();
      const mediaId = await uploadImage(boardId, blob.type ? blob : new Blob([blob], { type: image.mimeType }));
      const id = addCard(doc, image, { type: "image", mediaId, w: Math.round(image.w), h: Math.round(image.h) });
      updateCard(doc, id, { z: image.z });
    } catch {
      failed++;
    }
  }
  return failed;
}

export interface BoardImportResult {
  id: string;
  cards: number;
  /** Cards that became notes (docs and tasks not in this organisation, pictures). */
  asNotes: number;
}

/** Makes a new board from imported data, in `folder`, titled `title`. */
export async function createBoardFromImport(
  orgId: string,
  folder: string,
  title: string,
  data: ImportedBoard,
  tree: DocTree,
  space: string | null = null,
): Promise<BoardImportResult> {
  // Where tasks are: looked up before the board is opened.
  const taskKeys = data.cards.flatMap((c) => {
    const key = c.type === "task" && c.url ? /[?&]task=([A-Z][A-Z0-9]{1,9}-\d+)/.exec(c.url)?.[1] : undefined;
    return key ? [key] : [];
  });
  const tasks = new Map(await Promise.all(taskKeys.map(async (k) => [k, await loadTask(orgId, k)] as const)));

  const created = await docsApi.create(orgId, title, folder, "board", space);
  const session = new DocSession(created.id);
  session.markdown = () => summaryMarkdown(session.doc, summaryDocs(tree, space));
  let asNotes = 0;
  try {
    await session.open();
    if (!session.loaded || !session.canEdit) throw new Error("the new board couldn't be opened");
    const docIds = new Set(tree.docs.map((d) => d.id));
    const byTitle = new Map(tree.docs.map((d) => [d.title.toLowerCase(), d.id]));
    asNotes = fillBoard(session.doc, data, { docIds, byTitle, tasks });
    if (data.excalidraw?.images.length) asNotes += await placeImages(session.doc, created.id, data.excalidraw.images);
    await session.snapshot();
  } finally {
    await session.close();
  }
  return {
    id: created.id,
    cards: data.cards.length + (data.excalidraw ? data.excalidraw.cards.length + data.excalidraw.images.length : 0),
    asNotes,
  };
}

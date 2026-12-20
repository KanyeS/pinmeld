import { publicOrigin } from "@pinmeld/docs/host";
import type * as Y from "yjs";
import { save } from "@/docs/doc-view/docExports";
import { taskHref } from "@/docs/doc-view/taskLinks";
import { type DocTree, docPath, docsApi } from "@/lib/docsApi";
import { kanbanApi, type TaskSummary } from "@/lib/kanbanApi";
import { type BoardDoc, boardApi } from "./boardApi";
import boardCss from "./boardExport.css?raw";
import { absolutePosition, boardRange, readArrows, readCards } from "./boardModel";
import { boardJson, boardMarkdown } from "./boardOutline";
import {
  type BoardConnection,
  type BoardExportData,
  type BoardItem,
  boardSvg,
  COLOURS,
  type Measure,
} from "./boardSvg";
import type { Card } from "./boardTypes";
import { excalidrawFile } from "./shapes/excalidraw";

/**
 * A canvas board as files: a picture of the whole board (SVG, or PNG and PDF made from it), drawn from the board's own
 * data rather than the screen (so no zoom, cursors or selections, and all of it, not just what's in view); an outline in
 * Markdown (columns and their cards, then the connections); a web page with both; and JSON with everything. The GIF plays
 * the picture step by step (boardSteps), with animated arrows moving, as a doc diagram's does.
 */

export type BoardExportFormat = "svg" | "png" | "gif" | "pdf" | "html" | "markdown" | "json" | "excalidraw";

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
  charts: Map<string, Pick<BoardItem, "title" | "body" | "meta" | "chart">>;
  tables: Map<string, Pick<BoardItem, "title" | "body" | "meta">>;
}

type Placement = Pick<BoardItem, "id" | "type" | "x" | "y" | "w" | "h" | "column" | "z" | "groups" | "locked">;

/** A card's content, for drawing and listing. */
function toItem(
  card: Card,
  base: Placement,
  { orgId, origin, docInfo, tasks, pictures, charts, tables }: Lookups,
): BoardItem {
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
    case "chart": {
      const chart = charts.get(card.id);
      return chart ? { ...base, ...chart } : { ...base, title: "A chart you can't see", body: "" };
    }
    case "table":
      return { ...base, ...(tables.get(card.id) ?? { title: card.table, body: "" }) };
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
    case "column":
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
  const chartCards = cards.flatMap((c) => (c.type === "chart" ? [c] : []));
  const tableCards = cards.flatMap((c) => (c.type === "table" ? [c] : []));
  const [previews, graph, taskLists, images, chartList, tables] = await Promise.all([
    docIds.length ? boardApi.cards(boardId, docIds).catch(() => []) : Promise.resolve([]),
    docsApi.graph(orgId).catch(() => null),
    Promise.all(kanbanIds.map((id) => kanbanApi.boardTasks(id).catch(() => [] as TaskSummary[]))),
    Promise.all(
      cards.flatMap((c) =>
        c.type === "image" ? [imageData(boardId, c.mediaId).then((data) => [c.id, data] as const)] : [],
      ),
    ),
    chartCards.length
      ? import("@/metrics/boardChartExport").then((m) =>
          Promise.all(
            chartCards.map((c) =>
              m.chartCardItem(c.metricId, c.range ?? boardRange(doc)).then((item) => [c.id, item] as const),
            ),
          ),
        )
      : Promise.resolve([]),
    tableCards.length
      ? import("./boardTableExport").then((m) => m.tableCardItems(orgId, boardId, tableCards))
      : Promise.resolve(new Map<string, { title: string; body: string; meta?: string }>()),
  ]);
  const docInfo = new Map(previews.map((d) => [d.id, d]));
  const tasks = new Map(taskLists.flat().map((t) => [`${t.kanbanId}/${t.taskId}`, t]));
  const pictures = new Map(images);

  const charts = new Map(chartList.flatMap(([id, item]) => (item ? [[id, item] as const] : [])));
  const lookups: Lookups = { orgId, origin, docInfo, tasks, pictures, charts, tables };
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
    default:
      format satisfies never;
  }
}

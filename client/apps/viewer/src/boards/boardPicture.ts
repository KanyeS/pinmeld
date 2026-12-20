import type { Picture } from "@pinmeld/docs/diagramPicture";
import { markedSteps } from "@pinmeld/docs/diagramSteps";
import * as Y from "yjs";
import { fromBase64 } from "@/docs/collab";
import { boardApi } from "./boardApi";
import { canvasMeasure, gatherBoard } from "./boardExport";
import { boardMarkdown } from "./boardOutline";
import { boardSteps, boardSvg } from "./boardSvg";

/**
 * A board as a picture, for ![[Board]] in a doc: the same picture as its SVG export, drawn from the board as it is now
 * (without joining it live, so nobody sees the reader on the board). It gets a doc diagram's buttons: full screen, play
 * step by step, copy, PNG and GIF.
 */

/** A doc's reading view is drawn again whenever anyone pauses typing: a board's picture is reused for this long. */
const FRESH_MS = 15_000;

const pictures = new Map<string, { at: number; picture: Promise<BoardPicture> }>();

export interface BoardPicture {
  /** The SVG. Everything people wrote in it is escaped (boardSvg), so it can go into the page as it is. */
  svg: string;
  /** What the diagram tools can do with it. */
  picture: Picture;
}

export function boardPicture(orgId: string, boardId: string, title: string): Promise<BoardPicture> {
  const key = `${boardId}\n${title}`;
  const cached = pictures.get(key);
  if (cached && Date.now() - cached.at < FRESH_MS) return cached.picture;
  const picture = draw(orgId, boardId, title);
  pictures.set(key, { at: Date.now(), picture });
  // A failure isn't kept: the next redraw tries again.
  picture.catch(() => pictures.delete(key));
  return picture;
}

async function draw(orgId: string, boardId: string, title: string): Promise<BoardPicture> {
  const { state, updates } = await boardApi.state(boardId);
  const doc = new Y.Doc();
  try {
    if (state) Y.applyUpdate(doc, fromBase64(state));
    for (const update of updates) Y.applyUpdate(doc, fromBase64(update));
    const data = await gatherBoard({ orgId, boardId, title, doc, onScreen: false });
    const { svg } = boardSvg(data, canvasMeasure());
    const canStep = boardSteps(data).size > 0;
    const outline = boardMarkdown(data);
    return {
      svg,
      picture: {
        noun: "board",
        fileName: title.replace(/[\\/:*?"<>|\s]+/g, " ").trim() || "board",
        text: { label: "Copy the board as an outline (Markdown)", get: () => outline },
        exportSvg: async () => svg,
        background: () => "#ffffff",
        canStep,
        steps: async (el) => markedSteps(el),
        canAnimate: canStep || data.connections.some((c) => c.animation),
      },
    };
  } finally {
    doc.destroy();
  }
}

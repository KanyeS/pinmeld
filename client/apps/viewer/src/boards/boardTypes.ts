import type * as Y from "yjs";
import type { Arrowhead, ShapeData, StrokeStyle } from "./shapes/shapeModel";

/** What's on a board: its kinds of card, and arrows. */

export type CardType = "doc" | "note" | "image" | "link" | "column" | "task" | "chart" | "table" | "shape";

interface CardBase {
  id: string;
  type: CardType;
  x: number;
  y: number;
  w: number;
  /** Notes, docs and links grow with their content; their stored height is a minimum. */
  h: number;
  /** Stacking order: higher is on top. */
  z: number;
  /** The column the card is in, if any. */
  parent?: string | undefined;
  color?: string | undefined;
  /** Groups it's in, innermost first: picking one card of a group picks the whole group. */
  groups?: string[] | undefined;
  /** Can't be moved, resized or deleted until it's unlocked. */
  locked?: boolean | undefined;
}

export interface DocCard extends CardBase {
  type: "doc";
  docId: string;
  /** Shows the live editor instead of a preview. */
  expanded?: boolean;
}

export interface NoteCard extends CardBase {
  type: "note";
  text: Y.Text;
}

export interface ImageCard extends CardBase {
  type: "image";
  mediaId: string;
  alt?: string | undefined;
}

export interface LinkCard extends CardBase {
  type: "link";
  url: string;
  title?: string | undefined;
  description?: string | undefined;
  /** The page's preview picture, as the page gives it. */
  image?: string | undefined;
}

export interface ColumnCard extends CardBase {
  type: "column";
  title: string;
}

/** One task from a kanban, pinned to the board. The task itself stays on its kanban. */
export interface TaskCard extends CardBase {
  type: "task";
  kanbanId: string;
  taskId: string;
  /** WEB-12, for the summary's [[task:WEB-12]] link. */
  key: string;
}

/** A metric's live chart. Its time range is its own, else the board's. */
export interface ChartCard extends CardBase {
  type: "chart";
  metricId: string;
  /** A range like 24h or 7d; none follows the board's range. */
  range?: string | undefined;
}

/** A table from a data source's schema map: its columns, live from the stored map. */
export interface TableCard extends CardBase {
  type: "table";
  dataSourceId: string;
  /** schema.table, or the table alone where the source has no schemas. */
  table: string;
}

/** A drawing: a rectangle, ellipse, diamond, line, arrow, pen stroke or free text (shapes/shapeModel.ts). */
export interface ShapeCard extends CardBase, ShapeData {
  type: "shape";
  /** Free text's words, or a box shape's label. */
  text?: Y.Text | undefined;
}

export type Card =
  | DocCard
  | NoteCard
  | ImageCard
  | LinkCard
  | ColumnCard
  | TaskCard
  | ChartCard
  | TableCard
  | ShapeCard;

export interface Arrow {
  id: string;
  from: string;
  to: string;
  label?: string | undefined;
  color?: string | undefined;
  /** Its dashes move along it, like an animated arrow in a doc's diagram. */
  animation?: ArrowAnimation | undefined;
  /** Drawn with the arrow tool: hand-drawn, in this style. Arrows without it are drawn plain. */
  sketch?: ArrowSketch | undefined;
}

/** How an arrow drawn with the arrow tool looks (the colour is the arrow's `color`). */
export interface ArrowSketch {
  strokeWidth: number;
  strokeStyle: StrokeStyle;
  roughness: number;
  startHead: Arrowhead;
  endHead: Arrowhead;
}

export type ArrowAnimation = "fast" | "slow";

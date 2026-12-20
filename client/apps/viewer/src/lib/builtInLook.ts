/**
 * The built-in docs look: what shows where neither the organisation, the instance nor the doc has chosen. Organisations
 * and instance administrators can change these (see lib/appearance).
 */

/** The defaults when nothing is chosen. */
export const DEFAULT_ICONS = {
  doc: "file-text",
  board: "layout-dashboard",
  kanban: "square-kanban",
  site: "globe",
  comment: "message-square",
  tag: "hash",
} as const;

/** Colours to pick from; any other #rrggbb works too. The first three are the graph's defaults for docs, comments and tags. */
export const ICON_COLORS: readonly string[] = [
  "#7c3aed",
  "#e8a100",
  "#0acf83",
  "#2563eb",
  "#0891b2",
  "#16a34a",
  "#65a30d",
  "#ea580c",
  "#dc2626",
  "#db2777",
  "#9333ea",
  "#475569",
];

/**
 * A board as text: the outline in Markdown (columns, their cards, the cards around them, then the connections), and
 * everything as JSON. The picture formats are in boardExport.ts.
 */
import type { BoardExportData, BoardItem } from "./boardExport";

/** Reading order: top to bottom, then left to right (things on about the same row count as one row). */
export const readingOrder = (a: BoardItem, b: BoardItem) => Math.round((a.y - b.y) / 40) || a.x - b.x;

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
    case "chart":
      return [
        `- Chart: ${mdText(item.title)}${item.meta ? ` · ${mdText(item.meta)}` : ""}${body ? ` — ${mdText(body)}` : ""}`,
      ];
    case "table":
      return [
        `- Table: ${mdText(item.title)}${item.meta ? ` · ${mdText(item.meta)}` : ""}`,
        ...body.split("\n").map((l) => `  - ${mdText(l)}`),
      ];
    case "shape": {
      // Drawings are listed by what's written on them; lines and strokes without words aren't.
      const [first = "", ...rest] = body.split("\n");
      if (!first) return [];
      const kind = item.shape?.kind === "text" ? "Text" : SHAPE_NAMES[item.shape?.kind ?? "rectangle"];
      return [`- ${kind}: ${mdText(first)}`, ...rest.map((l) => (l.trim() ? `  ${mdText(l)}` : ""))];
    }
    case "note":
    case "column": {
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
      cards: data.items.map(({ image, chart, ...item }) => ({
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

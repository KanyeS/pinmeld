import { type ErLayout, type ErTable, HEADER, ROW } from "./erLayout";

export interface ErPalette {
  text: string;
  muted: string;
  line: string;
  card: string;
  header: string;
  accent: string;
  key: string;
}

/** Colours that read on white, for exports and wherever the theme can't be read. */
export const LIGHT_ER: ErPalette = {
  text: "#18181b",
  muted: "#71717a",
  line: "#a1a1aa",
  card: "#ffffff",
  header: "#f4f4f5",
  accent: "#7c3aed",
  key: "#b45309",
};

/** The theme's colours, as the page shows them. */
export function readErPalette(): ErPalette {
  const style = getComputedStyle(document.documentElement);
  const v = (name: string, fallback: string) => style.getPropertyValue(name).trim() || fallback;
  return {
    text: v("--foreground", LIGHT_ER.text),
    muted: v("--muted-foreground", LIGHT_ER.muted),
    line: v("--border", LIGHT_ER.line),
    card: v("--card", LIGHT_ER.card),
    header: v("--muted", LIGHT_ER.header),
    accent: v("--chart-2", LIGHT_ER.accent),
    key: LIGHT_ER.key,
  };
}

const esc = (s: string) => s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");

/** Cuts text to about `width` pixels of 7px characters. */
function fit(text: string, width: number): string {
  const most = Math.max(3, Math.floor(width / 7));
  return text.length <= most ? text : `${text.slice(0, most - 1)}…`;
}

/**
 * The diagram as SVG: a box per table listing its columns (keys marked), and a line per relation from the referring column
 * to the referred one, with a crow's foot at the referring ("many") end and a bar at the other. Suggested relations are
 * dashed. Boxes carry `data-table` and lines `data-relation`, for a page to make them clickable.
 */
export function erSvg(
  layout: ErLayout,
  tables: ErTable[],
  palette: ErPalette,
  options: { selected?: string | null; faded?: Set<string> } = {},
): string {
  const byKey = new Map(tables.map((t) => [t.key, t]));
  const parts: string[] = [];
  parts.push(
    `<svg xmlns="http://www.w3.org/2000/svg" width="${layout.width}" height="${layout.height}" viewBox="0 0 ${layout.width} ${layout.height}" font-family="ui-sans-serif, system-ui, sans-serif" font-size="12">`,
  );
  for (const l of layout.lines) {
    const dx = Math.max(40, Math.abs(l.x2 - l.x1) / 2);
    const dashed = l.kind === "inferred" ? ` stroke-dasharray="5 4"` : "";
    const colour = l.kind === "inferred" ? palette.muted : palette.line;
    const s = l.out1 * 12;
    const e = l.out2 * 12;
    parts.push(
      `<g data-relation="${esc(l.id)}" fill="none" stroke="${colour}" stroke-width="1.5">`,
      `<path d="M${l.x1} ${l.y1} L${l.x1 + s} ${l.y1} C${l.x1 + s + l.out1 * dx} ${l.y1} ${l.x2 + e + l.out2 * dx} ${l.y2} ${l.x2 + e} ${l.y2} L${l.x2} ${l.y2}"${dashed}/>`,
      // Crow's foot: three prongs meeting the referring column.
      `<path d="M${l.x1 + s} ${l.y1} L${l.x1} ${l.y1 - 6} M${l.x1 + s} ${l.y1} L${l.x1} ${l.y1 + 6}"/>`,
      // One: a bar across the line by the referred column.
      `<path d="M${l.x2 + e / 2} ${l.y2 - 6} L${l.x2 + e / 2} ${l.y2 + 6}"/>`,
      `</g>`,
    );
  }
  for (const box of layout.boxes) {
    const table = byKey.get(box.key);
    const selected = options.selected === box.key;
    const faded = options.faded?.has(box.key);
    parts.push(
      `<g data-table="${esc(box.key)}" style="cursor:pointer"${faded ? ` opacity="0.35"` : ""}>`,
      `<rect x="${box.x}" y="${box.y}" width="${box.w}" height="${box.h}" rx="8" fill="${palette.card}" stroke="${selected ? palette.accent : palette.line}" stroke-width="${selected ? 2.5 : 1}"/>`,
      `<path d="M${box.x} ${box.y + HEADER} L${box.x + box.w} ${box.y + HEADER}" stroke="${palette.line}"/>`,
      `<text x="${box.x + 10}" y="${box.y + 19}" fill="${palette.text}" font-weight="600">${esc(fit(box.key, box.w - 20))}</text>`,
    );
    box.shown.forEach((name, i) => {
      const column = table?.columns.find((c) => c.name === name);
      const y = box.y + HEADER + ROW * i + ROW / 2 + 8;
      const type = column?.type ?? "";
      const typeWidth = Math.min(type.length * 6.2, box.w * 0.45);
      parts.push(
        column?.primaryKey ? `<text x="${box.x + 8}" y="${y}" fill="${palette.key}" font-size="10">PK</text>` : "",
        `<text x="${box.x + 28}" y="${y}" fill="${palette.text}" font-family="ui-monospace, monospace" font-size="11.5">${esc(fit(name, box.w - typeWidth - 44))}</text>`,
        `<text x="${box.x + box.w - 10}" y="${y}" fill="${palette.muted}" font-size="10.5" text-anchor="end">${esc(fit(type, typeWidth + 7))}</text>`,
      );
    });
    if (box.more) {
      const y = box.y + HEADER + ROW * box.shown.length + ROW / 2 + 8;
      parts.push(
        `<text x="${box.x + 28}" y="${y}" fill="${palette.muted}" font-size="11">and ${box.more} more ${box.more === 1 ? "column" : "columns"}</text>`,
      );
    }
    parts.push(`</g>`);
  }
  parts.push(`</svg>`);
  return parts.join("");
}

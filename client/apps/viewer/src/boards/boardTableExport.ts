import { spaceOf } from "@/docs/links";
import { docsApi } from "@/lib/docsApi";
import { type SchemaMap, type SchemaTable, schemaApi } from "@/metrics/schema/schemaApi";
import type { TableCard } from "./boardModel";

/** A table card as an export shows it: the table, its source, and a line per column. */
export interface TableItem {
  title: string;
  body: string;
  meta?: string;
}

/** The table cards' content, by card id, from their sources' schema maps (read once per source). */
export async function tableCardItems(
  orgId: string,
  boardId: string,
  cards: TableCard[],
): Promise<Map<string, TableItem>> {
  const tree = await docsApi.tree(orgId).catch(() => null);
  const space = { orgId, projectId: tree ? spaceOf(tree, boardId) : null };
  const sources = [...new Set(cards.map((c) => c.dataSourceId))];
  const maps = new Map<string, SchemaMap | null>(
    await Promise.all(sources.map(async (id) => [id, await schemaApi.map(space, id).catch(() => null)] as const)),
  );
  return new Map(
    cards.map((card) => {
      const map = maps.get(card.dataSourceId);
      const table = map?.tables.find((t) => t.key === card.table);
      return [card.id, table && map ? tableItem(table, map.sourceName) : { title: card.table, body: "" }] as const;
    }),
  );
}

export function tableItem(table: SchemaTable, sourceName: string): TableItem {
  const lines = table.columns.map(
    (c) => `${c.primaryKey ? "🔑 " : ""}${c.name} ${c.type}${c.note ? ` — ${c.note}` : ""}`,
  );
  return { title: table.key, body: [table.note, ...lines].filter(Boolean).join("\n"), meta: sourceName };
}

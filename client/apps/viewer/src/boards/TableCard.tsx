import { useQuery } from "@tanstack/react-query";
import type { NodeProps } from "@xyflow/react";
import { Database, KeyRound } from "lucide-react";
import { spaceOf } from "@/docs/links";
import { navigate } from "@/lib/router";
import { schemaPath, schemaQueries } from "@/metrics/schema/schemaApi";
import { useBoard } from "./boardContext";
import type { TableCard } from "./boardTypes";
import { type CardNode, Frame } from "./cardFrame";

/** How long after a change a table card says it changed. */
const RECENT_MS = 14 * 24 * 60 * 60 * 1000;

/** A table from a data source's schema map: its columns as the map last read them, and what people wrote about it. */
export function TableCardNode({ id, data, selected }: NodeProps<CardNode>) {
  const card = data.card as TableCard;
  const { orgId, tree, boardId } = useBoard();
  const space = { orgId, projectId: spaceOf(tree, boardId) };
  const map = useQuery(schemaQueries.map(space, card.dataSourceId));
  const table = map.data?.tables.find((t) => t.key === card.table);
  const now = Date.now();
  const changes = (map.data?.changes ?? []).filter(
    (c) => now - new Date(c.at).getTime() < RECENT_MS && mentions(c.text, card.table),
  );

  return (
    <Frame id={id} selected={selected} minWidth={180} minHeight={80}>
      <div className="flex h-full flex-col overflow-hidden">
        <div className="flex items-center gap-2 border-b px-3 py-2">
          <Database className="size-3.5 shrink-0 text-muted-foreground" />
          <button
            type="button"
            className="nodrag min-w-0 flex-1 truncate text-left text-sm font-medium hover:underline"
            title={`${card.table} in the schema map`}
            onClick={() => navigate(schemaPath(space, card.dataSourceId, card.table))}
          >
            {card.table}
          </button>
          {changes.length > 0 && (
            <span
              className="rounded bg-amber-100 px-1.5 text-[11px] text-amber-900 dark:bg-amber-900/40 dark:text-amber-100"
              title={changes.map((c) => c.text).join("\n")}
            >
              changed
            </span>
          )}
        </div>
        {map.isError ? (
          <p className="p-3 text-sm text-muted-foreground">This data source was removed, or you can't see it.</p>
        ) : !map.data ? (
          <p className="p-3 text-sm text-muted-foreground">Loading…</p>
        ) : !table ? (
          <p className="p-3 text-sm text-muted-foreground">
            The table isn't in the schema any more{map.data.readAt ? "" : " (it hasn't been read yet)"}.
          </p>
        ) : (
          <div className="min-h-0 flex-1 overflow-y-auto">
            {table.note && <p className="border-b px-3 py-1.5 text-xs text-muted-foreground">{table.note}</p>}
            <ul className="py-1 text-xs">
              {table.columns.map((c) => (
                <li
                  key={c.name}
                  className="flex items-center gap-1.5 px-3 py-0.5"
                  title={c.note ?? c.comment ?? undefined}
                >
                  {c.primaryKey ? (
                    <KeyRound className="size-3 shrink-0 text-amber-600" aria-label="Primary key" />
                  ) : (
                    <span className="size-3 shrink-0" />
                  )}
                  <span className="min-w-0 flex-1 truncate font-mono">{c.name}</span>
                  <span className="shrink-0 truncate text-muted-foreground">{c.type}</span>
                </li>
              ))}
            </ul>
          </div>
        )}
      </div>
    </Frame>
  );
}

/** Whether a change's sentence is about this table (its key followed by a space or a dot). */
function mentions(text: string, table: string): boolean {
  return text.includes(`${table} `) || text.includes(`${table}.`);
}

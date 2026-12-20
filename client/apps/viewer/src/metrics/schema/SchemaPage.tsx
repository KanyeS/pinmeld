import { Button } from "@pinmeld/ui/components/button";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { cn } from "@pinmeld/ui/lib/utils";
import { useMutation, useQuery } from "@tanstack/react-query";
import { Database, EyeOff, LayoutDashboard, Minus, Plus, RefreshCw } from "lucide-react";
import { useMemo, useState } from "react";
import { ErrorText, Loading } from "@/components/Layout";
import { docPath } from "@/lib/docsApi";
import { useMe } from "@/lib/me";
import { navigate } from "@/lib/router";
import type { Space } from "../metricsApi";
import { erSvg, readErPalette } from "./drawEr";
import { layoutEr, nearTables } from "./erLayout";
import { SchemaDetail } from "./SchemaDetail";
import { keepMap, type SchemaMap, schemaApi, schemaPath, schemaQueries } from "./schemaApi";

/** More tables than this aren't drawn at once: people pick a schema or a table to start from. Same as a map keeps. */
const MOST_DRAWN = 1000;
/** Past this many tables, the diagram and boards of it can be slow: people are told before. */
const SLOW_TABLES = 150;

/**
 * A data source's schema map: its tables, a diagram of how they relate, and a table's columns, keys and relations, with
 * what people wrote about them. Admins read it again, confirm or dismiss suggested relations, and hide tables.
 */
export function SchemaPage({ orgId, sourceId }: { orgId: string; sourceId: string }) {
  const params = new URLSearchParams(window.location.search);
  const space: Space = { orgId, projectId: params.get("projectId") };
  const map = useQuery(schemaQueries.map(space, sourceId));
  const [selected, setSelected] = useState<string | null>(params.get("table"));

  const select = (key: string | null) => {
    setSelected(key);
    window.history.replaceState(null, "", schemaPath(space, sourceId, key ?? undefined));
  };

  if (map.isPending) return <Loading />;
  if (map.isError) {
    return (
      <div className="p-6">
        <ErrorText error={map.error} />
      </div>
    );
  }
  return <Explorer space={space} sourceId={sourceId} map={map.data} selected={selected} onSelect={select} />;
}

function Explorer({
  space,
  sourceId,
  map,
  selected,
  onSelect,
}: {
  space: Space;
  sourceId: string;
  map: SchemaMap;
  selected: string | null;
  onSelect: (key: string | null) => void;
}) {
  const { me } = useMe();
  const [search, setSearch] = useState("");
  const [schema, setSchema] = useState("");
  const [focus, setFocus] = useState(0);
  const [zoom, setZoom] = useState(1);
  const schemas = useMemo(() => [...new Set(map.tables.map((t) => t.schema))].filter(Boolean).sort(), [map.tables]);
  const listed = map.tables.filter(
    (t) => (!schema || t.schema === schema) && (!search || t.key.toLowerCase().includes(search.toLowerCase())),
  );
  const refresh = useMutation({
    mutationFn: () => schemaApi.refresh(space, sourceId),
    onSuccess: (m) => keepMap(space, sourceId, m),
  });
  const board = useMutation({
    mutationFn: (table: string | null) =>
      schemaApi.board(space, sourceId, { folder: "", table, hops: table ? Math.max(1, focus) : undefined }),
    onSuccess: (b) => navigate(docPath(space.orgId, b.boardId)),
  });

  const drawn = useMemo(() => {
    const near = selected && focus > 0 ? nearTables(map.relations, selected, focus) : null;
    return map.tables.filter((t) => (near ? near.has(t.key) : !schema || t.schema === schema));
  }, [map.tables, map.relations, selected, focus, schema]);
  const tooMany = drawn.length > MOST_DRAWN;
  const svg = useMemo(() => {
    if (tooMany || drawn.length === 0) return "";
    const layout = layoutEr(drawn, map.relations);
    return erSvg(layout, drawn, readErPalette(), { selected });
  }, [drawn, map.relations, selected, tooMany]);
  const table = map.tables.find((t) => t.key === selected) ?? null;

  return (
    <div className="flex h-full min-h-0 flex-col">
      <Header
        map={map}
        boards={!!me.features.boards}
        focused={!!selected && focus > 0}
        making={board.isPending}
        reading={refresh.isPending}
        onBoard={() => {
          const table = selected && focus > 0 ? selected : null;
          const count = table ? drawn.length : map.tables.length;
          if (
            count > SLOW_TABLES &&
            !window.confirm(
              `A board of ${count} tables may be slow to open and move around, for everyone who opens it. Make it anyway?`,
            )
          )
            return;
          board.mutate(table);
        }}
        onRefresh={() => refresh.mutate()}
      />
      {(map.error || board.error || map.truncated) && (
        <div className="space-y-1 border-b bg-muted/40 px-5 py-2 text-sm">
          {map.error && <p className="text-destructive">The last read failed: {map.error}</p>}
          {board.error && <ErrorText error={board.error} />}
          {map.truncated && (
            <p className="text-muted-foreground">
              The database has more than 1,000 tables, more than a map keeps: an Admin can choose which schemas to show
              in the data source's settings.
            </p>
          )}
        </div>
      )}

      <div className="flex min-h-0 flex-1">
        <aside className="flex w-64 shrink-0 flex-col border-r">
          <div className="space-y-2 p-3">
            <Input placeholder="Find a table" value={search} onChange={(e) => setSearch(e.target.value)} />
            {schemas.length > 1 && (
              <NativeSelect value={schema} onChange={(e) => setSchema(e.target.value)} aria-label="Schema">
                <NativeSelectOption value="">Every schema</NativeSelectOption>
                {schemas.map((s) => (
                  <NativeSelectOption key={s} value={s}>
                    {s}
                  </NativeSelectOption>
                ))}
              </NativeSelect>
            )}
          </div>
          <ul className="min-h-0 flex-1 overflow-y-auto pb-3 text-sm">
            {listed.map((t) => (
              <li key={t.key}>
                <button
                  type="button"
                  className={cn(
                    "flex w-full items-center gap-2 px-3 py-1 text-left hover:bg-muted",
                    t.key === selected && "bg-muted font-medium",
                  )}
                  onClick={() => onSelect(t.key === selected ? null : t.key)}
                >
                  <span className="min-w-0 flex-1 truncate">{t.key}</span>
                  {t.hidden && <EyeOff className="size-3.5 text-muted-foreground" aria-label="Hidden" />}
                  {t.kind === "view" && <span className="text-[11px] text-muted-foreground">view</span>}
                </button>
              </li>
            ))}
            {listed.length === 0 && <li className="px-3 text-muted-foreground">No tables match.</li>}
          </ul>
          {map.changes.length > 0 && (
            <details className="max-h-64 overflow-y-auto border-t p-3 text-xs">
              <summary className="cursor-pointer font-medium">Changes ({map.changes.length})</summary>
              <ul className="mt-2 space-y-1">
                {map.changes.map((c) => (
                  <li key={`${c.at}${c.text}`}>
                    <span className="text-muted-foreground">{new Date(c.at).toLocaleDateString()}</span> {c.text}
                  </li>
                ))}
              </ul>
            </details>
          )}
        </aside>

        <main className="relative min-w-0 flex-1 overflow-auto bg-muted/20">
          <div className="sticky top-0 left-0 z-10 flex w-fit items-center gap-1 p-2">
            <Button
              variant="outline"
              size="icon-sm"
              title="Smaller"
              onClick={() => setZoom((z) => Math.max(0.3, z - 0.15))}
            >
              <Minus className="size-4" />
            </Button>
            <Button
              variant="outline"
              size="icon-sm"
              title="Bigger"
              onClick={() => setZoom((z) => Math.min(2, z + 0.15))}
            >
              <Plus className="size-4" />
            </Button>
            {selected && (
              <NativeSelect
                value={String(focus)}
                onChange={(e) => setFocus(Number(e.target.value))}
                aria-label="Show"
                className="w-auto"
              >
                <NativeSelectOption value="0">Every table</NativeSelectOption>
                <NativeSelectOption value="1">{selected} and its neighbours</NativeSelectOption>
                <NativeSelectOption value="2">…two relations away</NativeSelectOption>
                <NativeSelectOption value="3">…three relations away</NativeSelectOption>
              </NativeSelect>
            )}
          </div>
          {!tooMany && drawn.length > SLOW_TABLES && (
            <p className="px-4 pt-3 text-xs text-amber-700 dark:text-amber-400">
              {drawn.length} tables: the diagram may be slow. Choose a schema, or a table and its neighbours, for a
              smaller one.
            </p>
          )}
          {tooMany ? (
            <p className="p-6 text-sm text-muted-foreground">
              {drawn.length} tables are too many to draw at once: choose a schema, or a table and show its neighbours.
            </p>
          ) : drawn.length === 0 ? (
            <p className="p-6 text-sm text-muted-foreground">
              {map.readAt ? "This source has no tables." : "The schema hasn't been read yet."}
            </p>
          ) : (
            <div
              className="px-4 pb-6 [&_svg]:h-auto [&_svg]:w-full"
              style={{ width: `${zoom * 100}%`, minWidth: 400 }}
              role="presentation"
              onClick={(e) => {
                const key = (e.target as Element).closest("[data-table]")?.getAttribute("data-table");
                if (key) onSelect(key);
              }}
              // biome-ignore lint/security/noDangerouslySetInnerHtml: the SVG is built here, every name escaped
              dangerouslySetInnerHTML={{ __html: svg }}
            />
          )}
        </main>

        {table && (
          <SchemaDetail
            space={space}
            sourceId={sourceId}
            map={map}
            table={table}
            onSelect={onSelect}
            onBoard={me.features.boards ? () => board.mutate(table.key) : undefined}
          />
        )}
      </div>
    </div>
  );
}

function Header({
  map,
  boards,
  focused,
  making,
  reading,
  onBoard,
  onRefresh,
}: {
  map: SchemaMap;
  boards: boolean;
  focused: boolean;
  making: boolean;
  reading: boolean;
  onBoard: () => void;
  onRefresh: () => void;
}) {
  return (
    <header className="flex flex-wrap items-center gap-3 border-b px-5 py-3">
      <Database className="size-5 text-muted-foreground" />
      <div className="min-w-0">
        <h1 className="truncate font-heading text-lg font-semibold">{map.sourceName}</h1>
        <p className="text-xs text-muted-foreground">
          {map.tables.length} {map.tables.length === 1 ? "table" : "tables"}, {map.relations.length}{" "}
          {map.relations.length === 1 ? "relation" : "relations"}
          {map.readAt ? ` · read ${new Date(map.readAt).toLocaleString()}` : " · not read yet"}
        </p>
      </div>
      <div className="ml-auto flex items-center gap-2">
        {boards && (
          <Button
            variant="outline"
            size="sm"
            disabled={making}
            title="A board with a card per table and arrows for relations"
            onClick={onBoard}
          >
            <LayoutDashboard className="size-4" />
            {focused ? "Board of these tables" : "Board of the schema"}
          </Button>
        )}
        {map.canManage && (
          <Button variant="outline" size="sm" disabled={reading} onClick={onRefresh}>
            <RefreshCw className={cn("size-4", reading && "animate-spin")} /> Read again
          </Button>
        )}
      </div>
    </header>
  );
}

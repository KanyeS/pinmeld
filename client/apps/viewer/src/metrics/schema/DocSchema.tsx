import { QueryClientProvider, useQuery } from "@tanstack/react-query";
import { KeyRound } from "lucide-react";
import { useMemo } from "react";
import { createRoot, type Root } from "react-dom/client";
import { queryClient } from "@/lib/query";
import { navigate } from "@/lib/router";
import { metricQueries, type Space } from "../metricsApi";
import { erSvg, readErPalette } from "./drawEr";
import { layoutEr, nearTables } from "./erLayout";
import { type SchemaMap, schemaPath, schemaQueries } from "./schemaApi";

interface Ref {
  kind: "table" | "schema";
  source: string;
  table: string | null;
  hops: number;
}

/**
 * Draws a rendered doc's `![[table:Source/schema.table]]` (the table's columns) and `![[schema:Source]]` (the diagram,
 * or part of it around a table), from the schema maps of the data sources shared with the doc's space. Returns a
 * function that takes them down again.
 */
export function mountDocSchemas(root: HTMLElement, space: Space): () => void {
  const mounted: Root[] = [];
  for (const el of root.querySelectorAll<HTMLElement>(".doc-schema-embed")) {
    const ref: Ref = {
      kind: el.dataset.kind === "schema" ? "schema" : "table",
      source: el.dataset.source ?? "",
      table: el.dataset.table || null,
      hops: Number(el.dataset.hops) || 1,
    };
    const host = document.createElement("div");
    el.replaceChildren(host);
    const view = createRoot(host);
    mounted.push(view);
    view.render(
      <QueryClientProvider client={queryClient}>
        <DocSchema space={space} ref_={ref} />
      </QueryClientProvider>,
    );
  }
  return () => {
    queueMicrotask(() => {
      for (const view of mounted) view.unmount();
    });
  };
}

function DocSchema({ space, ref_: ref }: { space: Space; ref_: Ref }) {
  const sources = useQuery(metricQueries.usable(space));
  const source = sources.data?.find((s) => s.name.toLowerCase() === ref.source.toLowerCase());
  const map = useQuery({ ...schemaQueries.map(space, source?.id ?? ""), enabled: !!source });
  const open = () => source && navigate(schemaPath(space, source.id, ref.table ?? undefined));

  if (sources.isSuccess && !source) {
    return (
      <p className="text-sm text-muted-foreground">
        There's no data source called “{ref.source}” shared with this space.
      </p>
    );
  }
  if (map.error || sources.error)
    return <p className="text-sm text-destructive">{(map.error ?? sources.error)?.message}</p>;
  if (!map.data) return <p className="text-sm text-muted-foreground">Loading…</p>;
  return ref.kind === "table" ? (
    <TableView map={map.data} table={ref.table ?? ""} onOpen={open} />
  ) : (
    <DiagramView map={map.data} table={ref.table} hops={ref.hops} onOpen={open} />
  );
}

function TableView({ map, table: key, onOpen }: { map: SchemaMap; table: string; onOpen: () => void }) {
  const table = map.tables.find((t) => t.key === key);
  if (!table)
    return (
      <p className="text-sm text-muted-foreground">
        {map.sourceName} has no table “{key}”.
      </p>
    );
  return (
    <div className="doc-schema-table">
      <button type="button" className="mb-1 font-medium hover:underline" onClick={onOpen}>
        {table.key} <span className="font-normal text-muted-foreground">· {map.sourceName}</span>
      </button>
      {table.note && <p className="mb-1 text-sm text-muted-foreground">{table.note}</p>}
      <table>
        <thead>
          <tr>
            <th>Column</th>
            <th>Type</th>
            <th>About</th>
          </tr>
        </thead>
        <tbody>
          {table.columns.map((c) => (
            <tr key={c.name}>
              <td>
                <span className="inline-flex items-center gap-1 font-mono">
                  {c.primaryKey && <KeyRound className="size-3 text-amber-600" aria-label="Primary key" />}
                  {c.name}
                </span>
              </td>
              <td className="text-muted-foreground">{c.type}</td>
              <td>{c.note ?? c.comment ?? ""}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function DiagramView({
  map,
  table,
  hops,
  onOpen,
}: {
  map: SchemaMap;
  table: string | null;
  hops: number;
  onOpen: () => void;
}) {
  const svg = useMemo(() => {
    const near = table ? nearTables(map.relations, table, hops) : null;
    const tables = map.tables.filter((t) => !near || near.has(t.key));
    if (tables.length === 0 || tables.length > 150) return "";
    return erSvg(layoutEr(tables, map.relations), tables, readErPalette(), { selected: table });
  }, [map, table, hops]);
  if (!svg) {
    return (
      <p className="text-sm text-muted-foreground">
        {map.tables.length > 150 ? "Too many tables to draw: name one to centre on." : "No tables to draw."}
      </p>
    );
  }
  return (
    <button
      type="button"
      className="block w-full overflow-x-auto text-left [&_svg]:h-auto [&_svg]:max-w-full"
      title={`${map.sourceName} in the schema map`}
      onClick={onOpen}
      // biome-ignore lint/security/noDangerouslySetInnerHtml: the SVG is built here, every name escaped
      dangerouslySetInnerHTML={{ __html: svg }}
    />
  );
}

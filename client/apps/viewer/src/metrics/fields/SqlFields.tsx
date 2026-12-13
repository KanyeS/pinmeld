/** SQL databases: a chart built from a table, its columns and the tables it refers to; or SQL by hand (organisation Admins). */
import { FieldDescription } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { useQuery } from "@tanstack/react-query";
import { ErrorText } from "@/components/Layout";
import { type CatalogEntry, metricQueries } from "../metricsApi";
import { schemaPath } from "../schema/schemaApi";
import { Chips, Choose, type KindFieldProps, ModeSwitch, type Option, OverSelect, RawQuery, text } from "./common";

interface Measure {
  fn: string;
  column?: string;
}

const SQL_EXAMPLE = `SELECT date_trunc('day', created_at) AS day, count(*) AS orders
FROM orders
WHERE created_at >= @from AND created_at < @to
GROUP BY 1
ORDER BY 1`;

/** A measure as a chip's value, and back. */
export const measureKey = (m: Measure) => (m.column ? `${m.fn}\u0000${m.column}` : m.fn);

export function measureOf(key: string): Measure {
  const [fn = "count", column] = key.split("\u0000");
  return column ? { fn, column } : { fn };
}

/** What can be measured in a table: rows, and each column's sum, average, extremes or distinct values. */
export function measureOptions(columns: CatalogEntry[]): Option[] {
  const options: Option[] = [{ value: "count", label: "Count of rows" }];
  for (const c of columns) {
    if (c.kind === "column:number") {
      options.push(
        { value: measureKey({ fn: "sum", column: c.name }), label: `Sum of ${c.name}` },
        { value: measureKey({ fn: "avg", column: c.name }), label: `Average ${c.name}` },
        { value: measureKey({ fn: "max", column: c.name }), label: `Largest ${c.name}` },
        { value: measureKey({ fn: "min", column: c.name }), label: `Smallest ${c.name}` },
      );
    }
    options.push({ value: measureKey({ fn: "count_distinct", column: c.name }), label: `Distinct ${c.name}` });
  }
  return options;
}

export function SqlFields({ space, sourceId, query, set, onRun, onChart }: KindFieldProps) {
  const raw = typeof query.sql === "string";
  return (
    <div className="space-y-3">
      <ModeSwitch
        raw={raw}
        rawLabel="Write SQL"
        onChange={(r) => set(r ? { sql: SQL_EXAMPLE } : { measures: [{ fn: "count" }], over: "time" })}
      />
      {raw ? (
        <RawQuery
          id="metric-sql"
          label="SQL"
          rows={8}
          value={text(query.sql)}
          onChange={(sql) => set({ sql })}
          onRun={onRun}
        >
          Only organisation Admins can save hand-written SQL. One statement that reads; it runs read-only. @from and @to
          are the chart's range. Ctrl+Enter to run.
        </RawQuery>
      ) : (
        <SqlBuilderFields space={space} sourceId={sourceId} query={query} set={set} onChart={onChart} />
      )}
    </div>
  );
}

function SqlBuilderFields({ space, sourceId, query, set, onChart }: Omit<KindFieldProps, "onRun">) {
  const table = text(query.table);
  const tables = useQuery(metricQueries.catalog(space, sourceId, ""));
  const columns = useQuery({ ...metricQueries.catalog(space, sourceId, table), enabled: !!table });
  const all = columns.data?.entries ?? [];
  const own = all.filter((c) => c.description === table);
  const over = query.over === "total" ? "total" : "time";
  const measures = Array.isArray(query.measures) ? (query.measures as Measure[]) : [];
  const breakdown = (query.breakdown ?? null) as { table?: string; column: string } | null;
  const filter = (query.filter ?? null) as { column: string; match: string; value: string } | null;
  const update = (change: Record<string, unknown>) => {
    const next = { ...query, ...change };
    for (const k of Object.keys(next)) if (next[k] === null || next[k] === "") delete next[k];
    set(next);
  };
  const breakdownKey = breakdown ? `${breakdown.table ?? table}\u0000${breakdown.column}` : "";

  return (
    <>
      <Choose
        id="metric-sql-table"
        label="Table"
        className="w-72"
        value={table}
        none="Choose a table…"
        options={(tables.data?.entries ?? []).map((t) => ({
          value: t.name,
          label: t.kind === "view" ? `${t.name} (view)` : t.name,
        }))}
        onChange={(t) => set({ table: t, measures: [{ fn: "count" }], over })}
      />
      <a
        className="self-end pb-2 text-xs text-muted-foreground underline-offset-2 hover:underline"
        href={schemaPath(space, sourceId, table || undefined)}
        target="_blank"
        rel="noreferrer"
        title="The tables, their columns and how they relate, in a new tab"
      >
        Schema map
      </a>
      {table && (
        <>
          <Chips
            id="metric-sql-measures"
            label="Measure"
            values={measures.map(measureKey)}
            options={measureOptions(own)}
            max={breakdown && over === "time" ? 1 : 5}
            placeholder="Add a measure…"
            onChange={(keys) => update({ measures: keys.map(measureOf) })}
          />
          <div className="flex flex-wrap items-end gap-3">
            <OverSelect id="metric-sql-over" value={over} onChange={(o) => update({ over: o })} onChart={onChart} />
            <Choose
              id="metric-sql-date"
              label="Date column"
              value={text(query.date)}
              none={over === "time" ? "Choose a date column…" : "None (every row)"}
              options={own.filter((c) => c.kind === "column:date").map((c) => ({ value: c.name, label: c.name }))}
              onChange={(date) => update({ date })}
            />
            <Choose
              id="metric-sql-by"
              label="By"
              value={breakdownKey}
              none={over === "time" ? "Nothing (one line each)" : "Nothing (one row)"}
              options={all
                .filter((c) => c.kind !== "column:date")
                .map((c) => ({
                  value: `${c.description}\u0000${c.name}`,
                  label: c.description === table ? c.name : `${c.description}.${c.name}`,
                }))}
              onChange={(v) => {
                const [t, column] = v.split("\u0000");
                update({ breakdown: column ? { table: t, column } : null });
              }}
            />
          </div>
          <div className="flex flex-wrap items-end gap-2">
            <Choose
              id="metric-sql-filter"
              label="Only where"
              className="w-48"
              value={filter?.column ?? ""}
              none="Every row"
              options={own.map((c) => ({ value: c.name, label: c.name }))}
              onChange={(c) =>
                update({
                  filter: c ? { column: c, match: filter?.match ?? "exact", value: filter?.value ?? "" } : null,
                })
              }
            />
            {filter && (
              <>
                <NativeSelect
                  aria-label="How it matches"
                  className="w-32"
                  value={filter.match}
                  onChange={(e) => update({ filter: { ...filter, match: e.target.value } })}
                >
                  <NativeSelectOption value="exact">is</NativeSelectOption>
                  <NativeSelectOption value="contains">contains</NativeSelectOption>
                </NativeSelect>
                <Input
                  aria-label="Value"
                  className="w-48"
                  value={filter.value}
                  onChange={(e) => update({ filter: { ...filter, value: e.target.value } })}
                />
              </>
            )}
          </div>
          <FieldDescription>
            "By" can be a column of a table this one refers to; Pinmeld follows the relation and each row is counted
            once.
          </FieldDescription>
        </>
      )}
      <ErrorText error={tables.error ?? columns.error} />
    </>
  );
}

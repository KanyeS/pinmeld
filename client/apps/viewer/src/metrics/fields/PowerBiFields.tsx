/** Power BI: measures over a date column, broken down by any column; or DAX by hand (organisation Admins). */
import { Field, FieldDescription, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { useQuery } from "@tanstack/react-query";
import { ErrorText } from "@/components/Layout";
import { type CatalogEntry, metricQueries } from "../metricsApi";
import { Chips, Choose, type KindFieldProps, ModeSwitch, OverSelect, RawQuery, strings, text } from "./common";

interface ColumnRef {
  table: string;
  column: string;
}

/** A column as a select's value: table and column, apart. */
export const columnKey = (c: ColumnRef) => `${c.table}\u0000${c.column}`;

export function columnRef(value: unknown): ColumnRef | null {
  if (typeof value === "string") {
    // "Table[Column]" or 'Table'[Column], as people write them.
    const m = /^'?(.+?)'?\[(.+)\]$/.exec(value.trim());
    if (m?.[1] && m[2]) return { table: m[1], column: m[2] };
    const [table, column] = value.split("\u0000");
    return table && column ? { table, column } : null;
  }
  const v = value as Partial<ColumnRef> | null;
  return v && typeof v.table === "string" && typeof v.column === "string" ? { table: v.table, column: v.column } : null;
}

const DAX_EXAMPLE = `EVALUATE
SUMMARIZECOLUMNS(
    'Date'[Date],
    FILTER(ALL('Date'[Date]), 'Date'[Date] >= {{from}} && 'Date'[Date] <= {{to}}),
    "Sales", [Total Sales]
)`;

export function PowerBiFields({ space, sourceId, query, set, onRun, onChart }: KindFieldProps) {
  const catalog = useQuery(metricQueries.catalog(space, sourceId, ""));
  const raw = typeof query.dax === "string";
  return (
    <div className="space-y-3">
      <ModeSwitch
        raw={raw}
        rawLabel="Write DAX"
        onChange={(r) => set(r ? { dax: DAX_EXAMPLE } : { measures: [], over: "time" })}
      />
      {raw ? (
        <RawQuery
          id="metric-dax"
          label="DAX"
          rows={8}
          value={text(query.dax)}
          onChange={(dax) => set({ dax })}
          onRun={onRun}
        >
          Only organisation Admins can save hand-written DAX. {"{{from}}"} and {"{{to}}"} are the chart's range, as DAX
          date-times. Ctrl+Enter to run.
        </RawQuery>
      ) : (
        <Builder
          query={query}
          set={set}
          onChart={onChart}
          entries={catalog.data?.entries ?? []}
          typed={catalog.isError || (catalog.isSuccess && catalog.data.entries.length === 0)}
        />
      )}
      <ErrorText error={catalog.error} />
    </div>
  );
}

/** The model's measures, and its columns with whether each is a date. */
function modelFields(entries: CatalogEntry[]) {
  return {
    measures: entries
      .filter((e) => e.kind === "measure")
      .map((e) => ({ value: e.name, label: e.description ? `${e.name} (${e.description})` : e.name })),
    columns: entries
      .filter((e) => e.kind?.startsWith("column:"))
      .map((e) => ({
        value: columnKey({ table: e.description ?? "", column: e.name }),
        label: `${e.description}[${e.name}]`,
        date: e.kind === "column:date",
      })),
  };
}

/** Measures, over time or totals, and the columns: picked from the model, or typed when it can't list them. */
function Builder({
  query,
  set,
  onChart,
  entries,
  typed,
}: Pick<KindFieldProps, "query" | "set" | "onChart"> & { entries: CatalogEntry[]; typed: boolean }) {
  const { measures, columns } = modelFields(entries);
  const over = query.over === "total" ? "total" : "time";
  const date = columnRef(query.date);
  const breakdown = columnRef(query.breakdown);
  const chosen = strings(query.measures);
  const oneMeasure = over === "time" && breakdown !== null;
  const update = (change: Record<string, unknown>) => {
    const next = { ...query, ...change };
    for (const k of Object.keys(next)) if (next[k] === null || next[k] === undefined) delete next[k];
    set(next);
  };

  return (
    <>
      {typed ? (
        <Field>
          <FieldLabel htmlFor="metric-pbi-measure">Measures</FieldLabel>
          <Input
            id="metric-pbi-measure"
            placeholder="Total Sales, Orders"
            defaultValue={chosen.join(", ")}
            onBlur={(e) => update({ measures: splitNames(e.target.value) })}
          />
          <FieldDescription>The model's measure names, separated by commas.</FieldDescription>
        </Field>
      ) : (
        <Chips
          id="metric-pbi-measure"
          label="Measures"
          values={chosen}
          options={measures}
          max={oneMeasure ? 1 : 5}
          placeholder="Add a measure…"
          onChange={(m) => update({ measures: m })}
        />
      )}
      <div className="flex flex-wrap items-end gap-3">
        <OverSelect id="metric-pbi-over" value={over} onChange={(o) => update({ over: o })} onChart={onChart} />
        {typed ? (
          <>
            <TypedColumn id="metric-pbi-date" label="Date column" value={date} onChange={(c) => update({ date: c })} />
            <TypedColumn
              id="metric-pbi-by"
              label="By"
              placeholder="'Product'[Category]"
              value={breakdown}
              onChange={(c) => update({ breakdown: c })}
            />
          </>
        ) : (
          <>
            <Choose
              id="metric-pbi-date"
              label="Date column"
              value={date ? columnKey(date) : ""}
              none={over === "time" ? "Choose a date column…" : "None (all time, not the chart's range)"}
              options={columns.filter((c) => c.date)}
              onChange={(v) => update({ date: columnRef(v) })}
            />
            <Choose
              id="metric-pbi-by"
              label="By"
              value={breakdown ? columnKey(breakdown) : ""}
              none={over === "time" ? "Nothing (one line each)" : "Nothing (one row)"}
              options={columns.filter((c) => !c.date)}
              onChange={(v) => update({ breakdown: columnRef(v) })}
            />
          </>
        )}
      </div>
      {oneMeasure && chosen.length > 1 && (
        <FieldDescription className="text-destructive">
          Broken down over time, a chart shows one measure.
        </FieldDescription>
      )}
    </>
  );
}

export const splitNames = (value: string) =>
  value
    .split(",")
    .map((m) => m.trim())
    .filter(Boolean);

function TypedColumn({
  id,
  label,
  value,
  onChange,
  placeholder = "'Date'[Date]",
}: {
  id: string;
  label: string;
  placeholder?: string;
  value: ColumnRef | null;
  onChange: (c: ColumnRef | null) => void;
}) {
  return (
    <Field className="w-56">
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
      <Input
        id={id}
        placeholder={placeholder}
        defaultValue={value ? `'${value.table}'[${value.column}]` : ""}
        onBlur={(e) => onChange(columnRef(e.target.value))}
      />
    </Field>
  );
}

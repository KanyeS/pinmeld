/** Web analytics: Plausible and Umami (fixed metrics and dimensions), PostHog (events), and any JSON API. */
import { Field, FieldDescription, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { useQuery } from "@tanstack/react-query";
import { ErrorText } from "@/components/Layout";
import { type CatalogEntry, metricQueries } from "../metricsApi";
import { Chips, Choose, type KindFieldProps, ModeSwitch, OverSelect, RawQuery, strings, text } from "./common";
import { splitNames } from "./PowerBiFields";

const options = (entries: CatalogEntry[], kind: string) =>
  entries.filter((e) => e.kind === kind).map((e) => ({ value: e.name, label: e.description ?? e.name }));

/** Removes empty values, so the query sent has only what's chosen. */
function merged(query: Record<string, unknown>, change: Record<string, unknown>) {
  const next = { ...query, ...change };
  for (const k of Object.keys(next)) if (next[k] === null || next[k] === undefined || next[k] === "") delete next[k];
  return next;
}

interface BuilderOptions {
  /** Whether it can break a chart down over time (Umami can't). */
  breakdownOverTime: boolean;
  /** The filter matches it can do; none means no filter. */
  matches: { match: string; label: string }[];
  note?: string;
}

const KIND_OPTIONS: Record<string, BuilderOptions> = {
  plausible: {
    breakdownOverTime: true,
    matches: [
      { match: "exact", label: "is" },
      { match: "contains", label: "contains" },
    ],
    note: "Ranges of up to three days are shown hour by hour.",
  },
  umami: {
    breakdownOverTime: false,
    matches: [],
    note: "Over time, Umami has pageviews and visitors. Broken down, it counts one thing a row.",
  },
  crux: {
    breakdownOverTime: true,
    matches: [],
    note: "A point a week, each the 28 days up to it, for about the last nine months. Totals are the latest week.",
  },
  sentry: { breakdownOverTime: true, matches: [], note: "Ranges of up to three days are shown hour by hour." },
};

/** Metrics, over time or totals, by a dimension, filtered: for kinds with a fixed list of each. */
export function MetricsBuilderFields({
  space,
  sourceId,
  query,
  set,
  onChart,
  kind,
  metricShown,
}: KindFieldProps & { kind: string; metricShown?: (entry: CatalogEntry) => boolean }) {
  const catalog = useQuery(metricQueries.catalog(space, sourceId, ""));
  const entries = (catalog.data?.entries ?? []).filter((e) => e.kind !== "metric" || !metricShown || metricShown(e));
  const opts = KIND_OPTIONS[kind] ?? KIND_OPTIONS.plausible;
  const over = query.over === "total" ? "total" : "time";
  const breakdown = text(query.breakdown);
  const metrics = strings(query.metrics);
  const filter = (query.filter ?? {}) as { dimension?: string; match?: string; value?: string };
  const oneMetric = !!breakdown && (over === "time" || !opts?.breakdownOverTime);
  const update = (change: Record<string, unknown>) => set(merged(query, change));
  return (
    <div className="space-y-3">
      <Chips
        id="metric-builder-metrics"
        label="Metrics"
        values={metrics}
        options={options(entries, "metric")}
        max={oneMetric ? 1 : 5}
        placeholder="Add a metric…"
        onChange={(m) => update({ metrics: m })}
      />
      <div className="flex flex-wrap items-end gap-3">
        <OverSelect
          id="metric-builder-over"
          value={over}
          onChange={(o) => update({ over: o, breakdown: o === "time" && !opts?.breakdownOverTime ? null : breakdown })}
          onChart={onChart}
        />
        {(over === "total" || opts?.breakdownOverTime) && (
          <Choose
            id="metric-builder-by"
            label="By"
            value={breakdown}
            none={over === "time" ? "Nothing (one line each)" : "Nothing (one row)"}
            options={options(entries, "dimension")}
            onChange={(b) => update({ breakdown: b })}
          />
        )}
      </div>
      {opts && opts.matches.length > 0 && (
        <div className="flex flex-wrap items-end gap-2">
          <Choose
            id="metric-builder-filter"
            label="Only where"
            className="w-48"
            value={filter.dimension ?? ""}
            none="Everything"
            options={options(entries, "dimension")}
            onChange={(d) =>
              update({ filter: d ? { dimension: d, match: filter.match ?? "exact", value: filter.value ?? "" } : null })
            }
          />
          {filter.dimension && (
            <>
              <NativeSelect
                aria-label="How it matches"
                className="w-36"
                value={filter.match ?? "exact"}
                onChange={(e) => update({ filter: { ...filter, match: e.target.value } })}
              >
                {opts.matches.map((m) => (
                  <NativeSelectOption key={m.match} value={m.match}>
                    {m.label}
                  </NativeSelectOption>
                ))}
              </NativeSelect>
              <Input
                aria-label="Value"
                className="w-56"
                placeholder="/blog"
                value={filter.value ?? ""}
                onChange={(e) => update({ filter: { ...filter, value: e.target.value } })}
              />
            </>
          )}
        </div>
      )}
      {opts?.note && <FieldDescription>{opts.note}</FieldDescription>}
      <ErrorText error={catalog.error} />
    </div>
  );
}

export const PlausibleFields = (props: KindFieldProps) => <MetricsBuilderFields {...props} kind="plausible" />;
export const UmamiFields = (props: KindFieldProps) => <MetricsBuilderFields {...props} kind="umami" />;

const HOGQL_EXAMPLE = `SELECT toStartOfDay(timestamp) AS day, count() AS pageviews
FROM events
WHERE event = '$pageview' AND timestamp >= {{from}} AND timestamp < {{to}}
GROUP BY day
ORDER BY day`;

/** PostHog: events counted or as unique users, by a property; or HogQL by hand (organisation Admins). */
export function PostHogFields({ space, sourceId, query, set, onRun, onChart }: KindFieldProps) {
  const catalog = useQuery(metricQueries.catalog(space, sourceId, ""));
  const entries = catalog.data?.entries ?? [];
  const raw = typeof query.hogql === "string";
  const over = query.over === "total" ? "total" : "time";
  const breakdown = text(query.breakdown);
  const update = (change: Record<string, unknown>) => set(merged(query, change));
  return (
    <div className="space-y-3">
      <ModeSwitch
        raw={raw}
        rawLabel="Write HogQL"
        onChange={(r) => set(r ? { hogql: HOGQL_EXAMPLE } : { events: ["$pageview"], over: "time" })}
      />
      {raw ? (
        <RawQuery
          id="metric-hogql"
          label="HogQL"
          rows={7}
          value={text(query.hogql)}
          onChange={(hogql) => set({ hogql })}
          onRun={onRun}
        >
          Only organisation Admins can save hand-written HogQL. {"{{from}}"} and {"{{to}}"} are the chart's range.
          Ctrl+Enter to run.
        </RawQuery>
      ) : (
        <>
          <Chips
            id="metric-posthog-events"
            label="Events"
            values={strings(query.events)}
            options={options(entries, "event")}
            max={breakdown ? 1 : 5}
            placeholder="Add an event…"
            onChange={(events) => update({ events })}
          />
          <div className="flex flex-wrap items-end gap-3">
            <Choose
              id="metric-posthog-math"
              label="Count"
              className="w-40"
              value={query.math === "dau" ? "dau" : "total"}
              options={[
                { value: "total", label: "Events" },
                { value: "dau", label: "Unique users" },
              ]}
              onChange={(math) => update({ math })}
            />
            <OverSelect id="metric-posthog-over" value={over} onChange={(o) => update({ over: o })} onChart={onChart} />
            <Choose
              id="metric-posthog-by"
              label="By"
              value={breakdown}
              none={over === "time" ? "Nothing (one line each)" : "Nothing (one row each)"}
              options={options(entries, "property")}
              onChange={(b) => update({ breakdown: b })}
            />
          </div>
        </>
      )}
      <ErrorText error={catalog.error} />
    </div>
  );
}

/** Any JSON API: the path under the source's address, where the rows are, and which fields to keep. */
export function HttpJsonFields({ space, sourceId, query, set }: KindFieldProps) {
  const catalog = useQuery(metricQueries.catalog(space, sourceId, ""));
  const update = (change: Record<string, unknown>) => set(merged(query, change));
  return (
    <div className="space-y-3">
      <Field>
        <FieldLabel htmlFor="metric-json-path">Path</FieldLabel>
        <Input
          id="metric-json-path"
          className="font-mono text-sm"
          placeholder="stats/daily?from={{from}}&to={{to}}"
          value={text(query.path)}
          onChange={(e) => update({ path: e.target.value })}
        />
        <FieldDescription>
          Under the source's address. {"{{from}}"} and {"{{to}}"} are the range as ISO dates and times; {"{{fromUnix}}"}{" "}
          and {"{{toUnix}}"}, in seconds.
        </FieldDescription>
      </Field>
      <div className="grid gap-3 sm:grid-cols-3">
        <Field>
          <FieldLabel htmlFor="metric-json-rows">Rows are at</FieldLabel>
          <Input
            id="metric-json-rows"
            className="font-mono text-sm"
            placeholder="data.items"
            list="metric-json-rows-found"
            value={text(query.rows)}
            onChange={(e) => update({ rows: e.target.value })}
          />
          <datalist id="metric-json-rows-found">
            {catalog.data?.entries.map((e) => (
              <option key={e.name} value={e.name}>
                {e.description}
              </option>
            ))}
          </datalist>
        </Field>
        <Field>
          <FieldLabel htmlFor="metric-json-time">Time field</FieldLabel>
          <Input
            id="metric-json-time"
            className="font-mono text-sm"
            placeholder="date"
            value={text(query.time)}
            onChange={(e) => update({ time: e.target.value })}
          />
        </Field>
        <Field>
          <FieldLabel htmlFor="metric-json-fields">Fields to keep</FieldLabel>
          <Input
            id="metric-json-fields"
            className="font-mono text-sm"
            placeholder="visits, orders"
            defaultValue={strings(query.fields).join(", ")}
            onBlur={(e) => update({ fields: splitNames(e.target.value) })}
          />
        </Field>
      </div>
      <FieldDescription>
        Empty "rows are at" means the answer is the list. Without fields to keep, every field is a column.
      </FieldDescription>
      <ErrorText error={catalog.error} />
    </div>
  );
}

/** ChurnZero: an entity's rows, counted or added up, by a field or over time by a date field, filtered in OData. */
export function ChurnZeroFields({ space, sourceId, query, set, onChart }: KindFieldProps) {
  const catalog = useQuery(metricQueries.catalog(space, sourceId, ""));
  const update = (change: Record<string, unknown>) => set(merged(query, change));
  const entries = catalog.data?.entries ?? [];
  const fields = entries.filter((e) => e.kind === "field");
  const measure = text(query.measure) || "count";
  const over = query.over === "time" ? "time" : "total";
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-end gap-3">
        <Field className="w-auto">
          <FieldLabel htmlFor="metric-cz-entity">Read</FieldLabel>
          <Input
            id="metric-cz-entity"
            className="w-44 font-mono text-sm"
            list="metric-cz-entities"
            placeholder="Account"
            value={text(query.entity)}
            onChange={(e) => update({ entity: e.target.value.trim() })}
          />
          <datalist id="metric-cz-entities">
            {entries
              .filter((e) => e.kind === "entity")
              .map((e) => (
                <option key={e.name} value={e.name}>
                  {e.description}
                </option>
              ))}
          </datalist>
        </Field>
        <Choose
          id="metric-cz-measure"
          label="Measure"
          className="w-40"
          value={measure}
          options={[
            { value: "count", label: "Count of rows" },
            { value: "sum", label: "Sum of" },
            { value: "avg", label: "Average of" },
            { value: "min", label: "Smallest" },
            { value: "max", label: "Largest" },
          ]}
          onChange={(v) => update({ measure: v === "count" ? undefined : v })}
        />
        {measure !== "count" && (
          <FieldInput
            id="metric-cz-field"
            label="Field"
            value={text(query.field)}
            fields={fields}
            only="number"
            onChange={(v) => update({ field: v })}
          />
        )}
        <OverSelect id="metric-cz-over" value={over} onChange={(v) => update({ over: v })} onChart={onChart} />
      </div>
      <div className="flex flex-wrap items-end gap-3">
        <FieldInput
          id="metric-cz-group"
          label="Group by"
          value={text(query.groupBy)}
          fields={fields}
          placeholder="OwnerUserAccount"
          onChange={(v) => update({ groupBy: v })}
        />
        {over === "time" && (
          <FieldInput
            id="metric-cz-date"
            label="Date field"
            value={text(query.dateField)}
            fields={fields}
            only="date"
            placeholder="StartDate"
            onChange={(v) => update({ dateField: v })}
          />
        )}
      </div>
      <Field>
        <FieldLabel htmlFor="metric-cz-filter">Filter (OData)</FieldLabel>
        <Input
          id="metric-cz-filter"
          className="font-mono text-sm"
          placeholder="IsActive eq true and TotalContractAmount gt 10000"
          value={text(query.filter)}
          onChange={(e) => update({ filter: e.target.value })}
        />
        <FieldDescription>
          ChurnZero filters the rows before Pinmeld counts them; ChurnZero's Generate Query tool (Admin → API Keys)
          writes these. Over time, only rows whose date falls in the chart's range are read. At most 10,000 rows.
        </FieldDescription>
      </Field>
      <ErrorText error={catalog.error} />
    </div>
  );
}

function FieldInput({
  id,
  label,
  value,
  fields,
  only,
  placeholder,
  onChange,
}: {
  id: string;
  label: string;
  value: string;
  fields: CatalogEntry[];
  /** Offer only fields of this kind (from an Account's row). */
  only?: string;
  placeholder?: string;
  onChange: (value: string) => void;
}) {
  return (
    <Field className="w-auto">
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
      <Input
        id={id}
        className="w-52 font-mono text-sm"
        list={`${id}-list`}
        placeholder={placeholder}
        value={value}
        onChange={(e) => onChange(e.target.value.trim())}
      />
      <datalist id={`${id}-list`}>
        {fields
          .filter((f) => !only || f.description === only)
          .map((f) => (
            <option key={f.name} value={f.name}>
              {f.description}
            </option>
          ))}
      </datalist>
    </Field>
  );
}

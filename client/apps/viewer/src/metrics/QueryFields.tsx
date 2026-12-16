import { Button } from "@pinmeld/ui/components/button";
import { Field, FieldDescription, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Textarea } from "@pinmeld/ui/components/textarea";
import { useQuery } from "@tanstack/react-query";
import { type JSX, type KeyboardEvent, useEffect, useState } from "react";
import { ErrorText } from "@/components/Layout";
import type { ChartKind } from "./chartModel";
import { ChurnZeroFields, HttpJsonFields, PlausibleFields, PostHogFields, UmamiFields } from "./fields/AnalyticsFields";
import type { KindFieldProps } from "./fields/common";
import { PowerBiFields } from "./fields/PowerBiFields";
import { CruxFields, SentryFields } from "./fields/QualityFields";
import { SqlFields } from "./fields/SqlFields";
import { type Draft, EMPTY, EXPR_TYPES, grafanaQueries } from "./metricDraft";
import { metricQueries, type Space } from "./metricsApi";

function PromFields({
  space,
  sourceId,
  draft,
  setDraft,
  onRun,
}: {
  space: Space;
  sourceId: string;
  draft: Draft;
  setDraft: (d: Draft) => void;
  onRun: () => void;
}) {
  const [search, setSearch] = useState("");
  const catalog = useQuery({ ...metricQueries.catalog(space, sourceId, search), enabled: search.length >= 2 });
  return (
    <div className="space-y-3">
      <Field>
        <FieldLabel htmlFor="metric-promql">PromQL</FieldLabel>
        <Textarea
          id="metric-promql"
          rows={3}
          className="font-mono text-sm"
          placeholder="sum by (route) (rate(http_requests_total[5m]))"
          value={draft.promql}
          onChange={(e) => setDraft({ ...draft, promql: e.target.value })}
          onKeyDown={(e) => {
            if (e.key === "Enter" && (e.metaKey || e.ctrlKey)) {
              e.preventDefault();
              onRun();
            }
          }}
        />
        <FieldDescription>Ctrl+Enter to run it. Each series it returns is a line.</FieldDescription>
      </Field>
      <div className="grid gap-3 sm:grid-cols-2">
        <Field>
          <FieldLabel htmlFor="metric-legend">Series names</FieldLabel>
          <Input
            id="metric-legend"
            placeholder="{{route}}"
            value={draft.legend}
            onChange={(e) => setDraft({ ...draft, legend: e.target.value })}
          />
          <FieldDescription>Labels in double braces, e.g. {"{{job}}"}. Empty: the full label set.</FieldDescription>
        </Field>
        <Field>
          <FieldLabel htmlFor="metric-find">Find a metric</FieldLabel>
          <Input
            id="metric-find"
            placeholder="http_requests"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
          />
          {catalog.data && (
            <ul className="mt-1 max-h-32 overflow-auto rounded border text-sm">
              {catalog.data.entries.map((m) => (
                <li key={m.name}>
                  <button
                    type="button"
                    className="w-full truncate px-2 py-0.5 text-left font-mono hover:bg-muted"
                    onClick={() => setDraft({ ...draft, promql: draft.promql ? `${draft.promql}${m.name}` : m.name })}
                  >
                    {m.name}
                  </button>
                </li>
              ))}
              {catalog.data.entries.length === 0 && (
                <li className="px-2 py-1 text-muted-foreground">No metric names match.</li>
              )}
            </ul>
          )}
          <ErrorText error={catalog.error} />
        </Field>
      </div>
    </div>
  );
}

/** The fields of kinds whose query the editor holds as it's sent (`Draft.other`). */
const KIND_FIELDS: Record<string, (props: KindFieldProps) => JSX.Element> = {
  powerbi: PowerBiFields,
  posthog: PostHogFields,
  plausible: PlausibleFields,
  umami: UmamiFields,
  "http-json": HttpJsonFields,
  postgres: SqlFields,
  mysql: SqlFields,
  sqlserver: SqlFields,
  crux: CruxFields,
  sentry: SentryFields,
  churnzero: ChurnZeroFields,
};

/** The query's fields for the source's kind. */
export function QueryFields({
  kind,
  onChart,
  ...props
}: {
  space: Space;
  kind: string;
  sourceId: string;
  draft: Draft;
  setDraft: (d: Draft) => void;
  onRun: () => void;
  /** Suggests how to show it, when the query's shape changes (totals are a table). */
  onChart: (chart: ChartKind) => void;
}) {
  const Fields = KIND_FIELDS[kind];
  if (Fields)
    return (
      <Fields
        space={props.space}
        sourceId={props.sourceId}
        query={props.draft.other}
        set={(other) => props.setDraft({ ...props.draft, other })}
        onRun={props.onRun}
        onChart={onChart}
      />
    );
  if (kind === "sample") return <SampleFields {...props} />;
  if (kind === "google") return <GoogleFields {...props} onChart={onChart} />;
  if (kind === "grafana") return <GrafanaFields {...props} />;
  return <PromFields {...props} />;
}

const MATCHES = [
  { match: "exact", label: "is" },
  { match: "contains", label: "contains" },
  { match: "beginsWith", label: "begins with" },
] as const;

/** Google Analytics or Search Console: metrics picked from the property's own, over time or as totals. */
function GoogleFields({
  space,
  sourceId,
  draft,
  setDraft,
  onChart,
}: {
  space: Space;
  sourceId: string;
  draft: Draft;
  setDraft: (d: Draft) => void;
  onChart: (chart: ChartKind) => void;
}) {
  const catalog = useQuery(metricQueries.catalog(space, sourceId, ""));
  const entries = catalog.data?.entries ?? [];
  const apis = (["ga4", "searchconsole"] as const).filter((a) => entries.some((e) => e.kind?.startsWith(`${a}:`)));
  // biome-ignore lint/correctness/useExhaustiveDependencies: only when the list arrives
  useEffect(() => {
    const first = apis[0];
    if (first && !apis.includes(draft.googleApi)) setDraft({ ...draft, googleApi: first });
  }, [apis.length]);
  const of = (kind: string) => entries.filter((e) => e.kind === `${draft.googleApi}:${kind}`);
  const metrics = of("metric");
  const dimensions = of("dimension");
  const label = (name: string) => entries.find((e) => e.name === name)?.description ?? name;
  const oneMetric = draft.googleOver === "time" && !!draft.googleBreakdown;
  const set = (change: Partial<Draft>) => setDraft({ ...draft, ...change });

  return (
    <div className="space-y-3">
      {apis.length > 1 && (
        <div className="flex gap-2">
          {apis.map((a) => (
            <Button
              key={a}
              type="button"
              size="sm"
              variant={draft.googleApi === a ? "default" : "outline"}
              onClick={() => setDraft({ ...EMPTY, googleApi: a })}
            >
              {a === "ga4" ? "Google Analytics" : "Search Console"}
            </Button>
          ))}
        </div>
      )}
      <Field>
        <FieldLabel htmlFor="metric-google-add">Metrics</FieldLabel>
        <div className="flex flex-wrap items-center gap-1.5">
          {draft.googleMetrics.map((m) => (
            <span key={m} className="inline-flex items-center gap-1 rounded-full bg-muted px-2.5 py-0.5 text-sm">
              {label(m)}
              <button
                type="button"
                aria-label={`Remove ${label(m)}`}
                className="text-muted-foreground hover:text-foreground"
                onClick={() => set({ googleMetrics: draft.googleMetrics.filter((x) => x !== m) })}
              >
                ×
              </button>
            </span>
          ))}
          {draft.googleMetrics.length < (oneMetric ? 1 : 5) && (
            <NativeSelect
              id="metric-google-add"
              className="w-56"
              value=""
              onChange={(e) => e.target.value && set({ googleMetrics: [...draft.googleMetrics, e.target.value] })}
            >
              <NativeSelectOption value="">Add a metric…</NativeSelectOption>
              {metrics
                .filter((m) => !draft.googleMetrics.includes(m.name))
                .map((m) => (
                  <NativeSelectOption key={m.name} value={m.name}>
                    {m.description ?? m.name}
                  </NativeSelectOption>
                ))}
            </NativeSelect>
          )}
        </div>
        {oneMetric && draft.googleMetrics.length > 1 && (
          <FieldDescription className="text-destructive">
            Broken down over time, a chart shows one metric.
          </FieldDescription>
        )}
      </Field>
      <div className="flex flex-wrap items-end gap-3">
        <Field className="w-auto">
          <FieldLabel htmlFor="metric-google-over">Show</FieldLabel>
          <NativeSelect
            id="metric-google-over"
            value={draft.googleOver}
            onChange={(e) => {
              const over = e.target.value === "total" ? "total" : "time";
              set({ googleOver: over });
              onChart(over === "total" ? "table" : "line");
            }}
          >
            <NativeSelectOption value="time">Over time</NativeSelectOption>
            <NativeSelectOption value="total">Totals, biggest first</NativeSelectOption>
          </NativeSelect>
        </Field>
        <Field className="w-auto">
          <FieldLabel htmlFor="metric-google-breakdown">By</FieldLabel>
          <NativeSelect
            id="metric-google-breakdown"
            className="w-56"
            value={draft.googleBreakdown}
            onChange={(e) => set({ googleBreakdown: e.target.value })}
          >
            <NativeSelectOption value="">
              {draft.googleOver === "time" ? "Nothing (one line each)" : "Nothing (one row)"}
            </NativeSelectOption>
            {dimensions.map((d) => (
              <NativeSelectOption key={d.name} value={d.name}>
                {d.description ?? d.name}
              </NativeSelectOption>
            ))}
          </NativeSelect>
        </Field>
      </div>
      <div className="flex flex-wrap items-end gap-2">
        <Field className="w-auto">
          <FieldLabel htmlFor="metric-google-filter">Only where</FieldLabel>
          <NativeSelect
            id="metric-google-filter"
            className="w-48"
            value={draft.googleFilter.dimension}
            onChange={(e) => set({ googleFilter: { ...draft.googleFilter, dimension: e.target.value } })}
          >
            <NativeSelectOption value="">Everything</NativeSelectOption>
            {dimensions.map((d) => (
              <NativeSelectOption key={d.name} value={d.name}>
                {d.description ?? d.name}
              </NativeSelectOption>
            ))}
          </NativeSelect>
        </Field>
        {draft.googleFilter.dimension && (
          <>
            <NativeSelect
              aria-label="How it matches"
              className="w-36"
              value={draft.googleFilter.match}
              onChange={(e) =>
                set({
                  googleFilter: { ...draft.googleFilter, match: e.target.value as Draft["googleFilter"]["match"] },
                })
              }
            >
              {MATCHES.filter((m) => draft.googleApi === "ga4" || m.match !== "beginsWith").map((m) => (
                <NativeSelectOption key={m.match} value={m.match}>
                  {m.label}
                </NativeSelectOption>
              ))}
            </NativeSelect>
            <Input
              aria-label="Value"
              className="w-56"
              placeholder={draft.googleApi === "ga4" ? "/pricing" : "https://www.example.com/pricing"}
              value={draft.googleFilter.value}
              onChange={(e) => set({ googleFilter: { ...draft.googleFilter, value: e.target.value } })}
            />
          </>
        )}
      </div>
      <FieldDescription>
        {draft.googleApi === "ga4"
          ? "Days are in UTC; ranges of up to three days are shown hour by hour."
          : "Search Console's numbers arrive two or three days late, a day at a time."}
      </FieldDescription>
      <ErrorText error={catalog.error} />
    </div>
  );
}

/** A query through Grafana: one of its data sources, then PromQL or LogQL in a form, or any targets as JSON. */
function GrafanaFields({
  space,
  sourceId,
  draft,
  setDraft,
  onRun,
}: {
  space: Space;
  sourceId: string;
  draft: Draft;
  setDraft: (d: Draft) => void;
  onRun: () => void;
}) {
  const catalog = useQuery(metricQueries.catalog(space, sourceId, ""));
  const entries = catalog.data?.entries ?? [];
  // A new query starts on Grafana's default data source (listed first).
  // biome-ignore lint/correctness/useExhaustiveDependencies: only when the list arrives
  useEffect(() => {
    const first = entries[0];
    if (!draft.grafanaUid && !draft.grafanaAdvanced && first) setDraft({ ...draft, grafanaUid: first.name });
  }, [entries.length]);
  const type = entries.find((e) => e.name === draft.grafanaUid)?.kind ?? "";
  const runKey = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === "Enter" && (e.metaKey || e.ctrlKey)) {
      e.preventDefault();
      onRun();
    }
  };

  if (draft.grafanaAdvanced || (type && !EXPR_TYPES.has(type))) {
    const json =
      draft.grafanaAdvanced || draft.grafanaJson
        ? draft.grafanaJson
        : JSON.stringify([{ refId: "A", datasource: { uid: draft.grafanaUid } }], null, 2);
    return (
      <div className="space-y-3">
        {!draft.grafanaAdvanced && <GrafanaSourcePicker entries={entries} draft={draft} setDraft={setDraft} />}
        <Field>
          <FieldLabel htmlFor="metric-grafana-json">Grafana queries (JSON)</FieldLabel>
          <Textarea
            id="metric-grafana-json"
            rows={8}
            className="font-mono text-xs"
            value={json}
            onChange={(e) => setDraft({ ...draft, grafanaAdvanced: true, grafanaJson: e.target.value })}
            onKeyDown={runKey}
          />
          <FieldDescription>
            The panel's queries as Grafana sends them: in Grafana, open the panel's menu, Inspect, then Query. Each
            needs its data source's uid. Ctrl+Enter to run.
          </FieldDescription>
        </Field>
        {draft.grafanaAdvanced && (
          <Button
            type="button"
            variant="link"
            className="h-auto px-0"
            onClick={() => setDraft({ ...EMPTY, grafanaUid: entries[0]?.name ?? "" })}
          >
            Start again with the form
          </Button>
        )}
        <ErrorText error={catalog.error} />
      </div>
    );
  }

  return (
    <div className="space-y-3">
      <GrafanaSourcePicker entries={entries} draft={draft} setDraft={setDraft} />
      <Field>
        <FieldLabel htmlFor="metric-promql">{type === "loki" ? "LogQL" : "PromQL"}</FieldLabel>
        <Textarea
          id="metric-promql"
          rows={3}
          className="font-mono text-sm"
          placeholder={
            type === "loki"
              ? 'sum(count_over_time({app="shop"}[5m]))'
              : "sum by (job) (rate(http_requests_total[$__rate_interval]))"
          }
          value={draft.promql}
          onChange={(e) => setDraft({ ...draft, promql: e.target.value })}
          onKeyDown={runKey}
        />
        <FieldDescription>Ctrl+Enter to run it. Grafana's $__rate_interval and $__interval work here.</FieldDescription>
      </Field>
      <div className="flex flex-wrap items-end gap-3">
        <Field className="max-w-xs">
          <FieldLabel htmlFor="metric-legend">Series names</FieldLabel>
          <Input
            id="metric-legend"
            placeholder="{{job}}"
            value={draft.legend}
            onChange={(e) => setDraft({ ...draft, legend: e.target.value })}
          />
        </Field>
        <Button
          type="button"
          variant="link"
          className="h-auto px-0"
          onClick={() =>
            setDraft({
              ...draft,
              grafanaAdvanced: true,
              grafanaJson: JSON.stringify(
                grafanaQueries(draft) ?? [{ refId: "A", datasource: { uid: draft.grafanaUid } }],
                null,
                2,
              ),
            })
          }
        >
          Edit as JSON
        </Button>
      </div>
      <ErrorText error={catalog.error} />
    </div>
  );
}

function GrafanaSourcePicker({
  entries,
  draft,
  setDraft,
}: {
  entries: { name: string; description?: string | null; kind?: string | null }[];
  draft: Draft;
  setDraft: (d: Draft) => void;
}) {
  return (
    <Field>
      <FieldLabel htmlFor="metric-grafana-source">Grafana data source</FieldLabel>
      <NativeSelect
        id="metric-grafana-source"
        value={draft.grafanaUid}
        onChange={(e) => setDraft({ ...draft, grafanaUid: e.target.value, grafanaJson: "" })}
      >
        {entries.map((e) => (
          <NativeSelectOption key={e.name} value={e.name}>
            {e.description ?? e.name} ({e.kind})
          </NativeSelectOption>
        ))}
      </NativeSelect>
    </Field>
  );
}

function SampleFields({
  space,
  sourceId,
  draft,
  setDraft,
}: {
  space: Space;
  sourceId: string;
  draft: Draft;
  setDraft: (d: Draft) => void;
}) {
  const catalog = useQuery(metricQueries.catalog(space, sourceId, ""));
  return (
    <fieldset className="space-y-1">
      <legend className="mb-1 text-sm font-medium">Series</legend>
      <div className="grid gap-1 sm:grid-cols-2">
        {catalog.data?.entries.map((e) => (
          <label key={e.name} className="flex items-center gap-2 text-sm">
            <input
              type="checkbox"
              checked={draft.series.includes(e.name)}
              onChange={(ev) =>
                setDraft({
                  ...draft,
                  series: ev.target.checked ? [...draft.series, e.name] : draft.series.filter((s) => s !== e.name),
                })
              }
            />
            {e.description ?? e.name} <span className="text-muted-foreground">({e.kind})</span>
          </label>
        ))}
      </div>
    </fieldset>
  );
}

import { Button } from "@pinmeld/ui/components/button";
import { Dialog, DialogContent, DialogDescription, DialogTitle } from "@pinmeld/ui/components/dialog";
import { Field, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { useQuery } from "@tanstack/react-query";
import { type FormEvent, useEffect, useState } from "react";
import { ErrorText } from "@/components/Layout";
import { useAction } from "@/lib/query";
import { CHART_KINDS, type ChartKind, type MetricView, readView } from "./chartModel";
import { MetricChart } from "./MetricChart";
import { type Draft, EMPTY, fromQuery, ready, toQuery } from "./metricDraft";
import {
  type Metric,
  type MetricResult,
  metricQueries,
  metricsApi,
  RANGES,
  rangeName,
  type Space,
  type UsableDataSource,
} from "./metricsApi";
import { QueryFields } from "./QueryFields";

/**
 * Makes or changes a metric: pick a data source shared with the space, write its query (or pick fields), see it drawn,
 * name it and choose how it's shown. Calls `onSaved` with the metric.
 */
export function MetricEditor({
  space,
  metric,
  open,
  onOpenChange,
  onSaved,
}: {
  space: Space;
  metric?: Metric;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  onSaved: (metric: Metric) => void;
}) {
  const sources = useQuery({ ...metricQueries.usable(space), enabled: open });
  const [sourceId, setSourceId] = useState(metric?.dataSourceId ?? "");
  const [draft, setDraft] = useState<Draft>(metric ? fromQuery(metric.query) : EMPTY);
  const [name, setName] = useState(metric?.name ?? "");
  const [view, setView] = useState<MetricView>(metric ? readView(metric.view) : {});
  const [range, setRange] = useState(metric?.defaultRange ?? "7d");
  const [preview, setPreview] = useState<MetricResult | null>(null);
  const [previewError, setPreviewError] = useState<Error | null>(null);
  const { run, error, pending } = useAction();

  const source: UsableDataSource | undefined = sources.data?.find((s) => s.id === sourceId);
  useEffect(() => {
    const first = sources.data?.[0];
    if (!sourceId && first) setSourceId(first.id);
  }, [sourceId, sources.data]);

  const runPreview = async () => {
    if (!source || !ready(source.kind, draft)) return;
    setPreviewError(null);
    try {
      setPreview(await metricsApi.preview(space, source.id, toQuery(source.kind, draft), range));
    } catch (e) {
      setPreview(null);
      setPreviewError(e instanceof Error ? e : new Error(String(e)));
    }
  };

  // The sample data previews as you pick; PromQL when you ask (or pause typing).
  // biome-ignore lint/correctness/useExhaustiveDependencies: runPreview reads the values listed
  useEffect(() => {
    if (!open || !source || !ready(source.kind, draft)) return;
    const timer = setTimeout(() => void runPreview(), source.kind === "sample" ? 0 : 800);
    return () => clearTimeout(timer);
  }, [open, source?.id, draft, range]);

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (!source) return;
    const body = { name: name.trim(), query: toQuery(source.kind, draft), view, defaultRange: range };
    const saved = await run(() =>
      metric
        ? metricsApi.updateMetric(metric.id, body)
        : metricsApi.createMetric(space, { ...body, dataSourceId: source.id }),
    );
    if (saved.ok) {
      onSaved(saved.value);
      onOpenChange(false);
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-h-[90vh] overflow-y-auto sm:max-w-3xl">
        <DialogTitle>{metric ? `Change ${metric.name}` : "New chart"}</DialogTitle>
        <DialogDescription>
          A chart of a data source, kept up to date. It can go on any board or in any doc in this space.
        </DialogDescription>
        {sources.data?.length === 0 ? (
          <p className="text-sm text-muted-foreground">
            No data sources are shared with this space yet. An organisation Admin connects them in the organisation's
            settings, under Data sources, and chooses where they can be charted.
          </p>
        ) : (
          <form onSubmit={save} className="space-y-4">
            <div className="grid gap-4 sm:grid-cols-2">
              <Field>
                <FieldLabel htmlFor="metric-source">Data source</FieldLabel>
                <NativeSelect
                  id="metric-source"
                  value={sourceId}
                  disabled={!!metric}
                  onChange={(e) => {
                    setSourceId(e.target.value);
                    setDraft(EMPTY);
                    setPreview(null);
                  }}
                >
                  {sources.data?.map((s) => (
                    <NativeSelectOption key={s.id} value={s.id}>
                      {s.name} ({s.kindName})
                    </NativeSelectOption>
                  ))}
                </NativeSelect>
              </Field>
              <Field>
                <FieldLabel htmlFor="metric-name">Name</FieldLabel>
                <Input
                  id="metric-name"
                  required
                  maxLength={100}
                  placeholder="Request rate"
                  value={name}
                  onChange={(e) => setName(e.target.value)}
                />
              </Field>
            </div>

            {source && (
              <QueryFields
                space={space}
                kind={source.kind}
                sourceId={source.id}
                draft={draft}
                setDraft={setDraft}
                onRun={() => void runPreview()}
                onChart={(chart) => setView({ ...view, chart })}
              />
            )}

            <div className="flex flex-wrap items-end gap-3">
              <Field className="w-auto">
                <FieldLabel htmlFor="metric-chart">Show as</FieldLabel>
                <NativeSelect
                  id="metric-chart"
                  value={view.chart ?? "line"}
                  onChange={(e) => setView({ ...view, chart: e.target.value as ChartKind })}
                >
                  {CHART_KINDS.map((k) => (
                    <NativeSelectOption key={k.kind} value={k.kind}>
                      {k.label}
                    </NativeSelectOption>
                  ))}
                </NativeSelect>
              </Field>
              <Field className="w-auto">
                <FieldLabel htmlFor="metric-range">Time</FieldLabel>
                <NativeSelect id="metric-range" value={range} onChange={(e) => setRange(e.target.value)}>
                  {RANGES.map((r) => (
                    <NativeSelectOption key={r} value={r}>
                      {rangeName(r)}
                    </NativeSelectOption>
                  ))}
                </NativeSelect>
              </Field>
              <Field className="w-32">
                <FieldLabel htmlFor="metric-unit">Unit</FieldLabel>
                <Input
                  id="metric-unit"
                  maxLength={16}
                  placeholder="ms, %, req/s"
                  value={view.unit ?? ""}
                  onChange={(e) => setView({ ...view, unit: e.target.value || undefined })}
                />
              </Field>
            </div>

            <div className="h-64 rounded-lg border p-3">
              {preview ? (
                <MetricChart result={preview} view={view} />
              ) : (
                <div className="flex h-full items-center justify-center text-sm text-muted-foreground">
                  {previewError ? <ErrorText error={previewError} /> : "The chart shows here."}
                </div>
              )}
            </div>

            <div className="flex items-center gap-3">
              <Button type="submit" disabled={pending || !source || !ready(source.kind, draft) || !name.trim()}>
                {metric ? "Save" : "Add chart"}
              </Button>
              <Button type="button" variant="ghost" onClick={() => onOpenChange(false)}>
                Cancel
              </Button>
              <ErrorText error={error ?? sources.error} />
            </div>
          </form>
        )}
      </DialogContent>
    </Dialog>
  );
}

/** Web quality: Core Web Vitals from the Chrome UX Report, and Sentry's errors and transactions. */
import { Field, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { useQuery } from "@tanstack/react-query";
import { metricQueries } from "../metricsApi";
import { MetricsBuilderFields } from "./AnalyticsFields";
import { Choose, type KindFieldProps, text } from "./common";

/** Keeps only what's chosen: empty values are dropped from the query. */
function change(
  query: Record<string, unknown>,
  set: (q: Record<string, unknown>) => void,
  values: Record<string, unknown>,
) {
  const next = { ...query, ...values };
  for (const k of Object.keys(next)) if (next[k] === "" || next[k] === null) delete next[k];
  set(next);
}

export function CruxFields(props: KindFieldProps) {
  const { query, set } = props;
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-end gap-3">
        <Field className="w-96">
          <FieldLabel htmlFor="metric-crux-url">Page</FieldLabel>
          <Input
            id="metric-crux-url"
            placeholder="Empty for the whole site, or https://www.example.com/pricing"
            value={text(query.url)}
            onChange={(e) => change(query, set, { url: e.target.value })}
          />
        </Field>
        {query.breakdown !== "formFactor" && (
          <Field className="w-40">
            <FieldLabel htmlFor="metric-crux-device">Devices</FieldLabel>
            <NativeSelect
              id="metric-crux-device"
              value={text(query.formFactor)}
              onChange={(e) => change(query, set, { formFactor: e.target.value })}
            >
              <NativeSelectOption value="">All of them</NativeSelectOption>
              <NativeSelectOption value="PHONE">Phones</NativeSelectOption>
              <NativeSelectOption value="DESKTOP">Desktops</NativeSelectOption>
              <NativeSelectOption value="TABLET">Tablets</NativeSelectOption>
            </NativeSelect>
          </Field>
        )}
      </div>
      <MetricsBuilderFields {...props} kind="crux" />
    </div>
  );
}

const ERROR_METRICS = new Set(["count()", "count_unique(user)", "count_unique(issue)"]);

export function SentryFields(props: KindFieldProps) {
  const { space, sourceId, query, set } = props;
  const catalog = useQuery(metricQueries.catalog(space, sourceId, ""));
  const projects = (catalog.data?.entries ?? []).filter((e) => e.kind === "project");
  const dataset = query.dataset === "transactions" ? "transactions" : "errors";
  return (
    <div className="space-y-3">
      <div className="flex flex-wrap items-end gap-3">
        <Field className="w-40">
          <FieldLabel htmlFor="metric-sentry-dataset">Chart</FieldLabel>
          <NativeSelect
            id="metric-sentry-dataset"
            value={dataset}
            onChange={(e) =>
              change(query, set, {
                dataset: e.target.value,
                metrics:
                  e.target.value === "errors"
                    ? (Array.isArray(query.metrics) ? (query.metrics as string[]) : []).filter((m) =>
                        ERROR_METRICS.has(m),
                      )
                    : query.metrics,
              })
            }
          >
            <NativeSelectOption value="errors">Errors</NativeSelectOption>
            <NativeSelectOption value="transactions">Transactions</NativeSelectOption>
          </NativeSelect>
        </Field>
        <Choose
          id="metric-sentry-project"
          label="Project"
          className="w-56"
          value={text(query.project)}
          none="Every project"
          options={projects.map((p) => ({ value: p.name, label: p.description ?? p.name }))}
          onChange={(p) => change(query, set, { project: p })}
        />
        <Field className="w-80">
          <FieldLabel htmlFor="metric-sentry-query">Search</FieldLabel>
          <Input
            id="metric-sentry-query"
            placeholder="level:error browser.name:Chrome"
            maxLength={500}
            value={text(query.query)}
            onChange={(e) => change(query, set, { query: e.target.value })}
          />
        </Field>
      </div>
      <MetricsBuilderFields
        {...props}
        kind="sentry"
        metricShown={(e) => dataset === "transactions" || ERROR_METRICS.has(e.name)}
      />
    </div>
  );
}

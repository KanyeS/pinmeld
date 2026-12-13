/** Pieces the builders of several kinds share: metric chips, over time or totals, and a raw-query box. */
import { Button } from "@pinmeld/ui/components/button";
import { Field, FieldDescription, FieldLabel } from "@pinmeld/ui/components/field";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Textarea } from "@pinmeld/ui/components/textarea";
import type { ReactNode } from "react";
import type { ChartKind } from "../chartModel";
import type { Space } from "../metricsApi";

/** What every kind's fields are given. `query` is the query as it's sent; `set` replaces it. */
export interface KindFieldProps {
  space: Space;
  sourceId: string;
  query: Record<string, unknown>;
  set: (query: Record<string, unknown>) => void;
  onRun: () => void;
  onChart: (chart: ChartKind) => void;
}

export interface Option {
  value: string;
  label: string;
}

export const strings = (v: unknown): string[] =>
  Array.isArray(v) ? v.filter((x): x is string => typeof x === "string") : [];

export const text = (v: unknown): string => (typeof v === "string" ? v : "");

/** Chosen values as removable chips, and a list to add more from, up to `max`. */
export function Chips({
  id,
  label,
  values,
  options,
  max,
  onChange,
  placeholder = "Add…",
}: {
  id: string;
  label: string;
  values: string[];
  options: Option[];
  max: number;
  onChange: (values: string[]) => void;
  placeholder?: string;
}) {
  const name = (v: string) => options.find((o) => o.value === v)?.label ?? v;
  return (
    <Field>
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
      <div className="flex flex-wrap items-center gap-1.5">
        {values.map((v) => (
          <span key={v} className="inline-flex items-center gap-1 rounded-full bg-muted px-2.5 py-0.5 text-sm">
            {name(v)}
            <button
              type="button"
              aria-label={`Remove ${name(v)}`}
              className="text-muted-foreground hover:text-foreground"
              onClick={() => onChange(values.filter((x) => x !== v))}
            >
              ×
            </button>
          </span>
        ))}
        {values.length < max && (
          <NativeSelect
            id={id}
            className="w-56"
            value=""
            onChange={(e) => e.target.value && onChange([...values, e.target.value])}
          >
            <NativeSelectOption value="">{placeholder}</NativeSelectOption>
            {options
              .filter((o) => !values.includes(o.value))
              .map((o) => (
                <NativeSelectOption key={o.value} value={o.value}>
                  {o.label}
                </NativeSelectOption>
              ))}
          </NativeSelect>
        )}
      </div>
    </Field>
  );
}

/** A labelled list to choose one from; `none` is the empty choice's words. */
export function Choose({
  id,
  label,
  value,
  options,
  onChange,
  none,
  className = "w-56",
}: {
  id: string;
  label: string;
  value: string;
  options: Option[];
  onChange: (value: string) => void;
  none?: string;
  className?: string;
}) {
  return (
    <Field className="w-auto">
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
      <NativeSelect id={id} className={className} value={value} onChange={(e) => onChange(e.target.value)}>
        {none !== undefined && <NativeSelectOption value="">{none}</NativeSelectOption>}
        {options.map((o) => (
          <NativeSelectOption key={o.value} value={o.value}>
            {o.label}
          </NativeSelectOption>
        ))}
      </NativeSelect>
    </Field>
  );
}

/** Over time or totals; switching suggests a line or a table. */
export function OverSelect({
  id,
  value,
  onChange,
  onChart,
}: {
  id: string;
  value: "time" | "total";
  onChange: (over: "time" | "total") => void;
  onChart: (chart: ChartKind) => void;
}) {
  return (
    <Choose
      id={id}
      label="Show"
      className="w-48"
      value={value}
      options={[
        { value: "time", label: "Over time" },
        { value: "total", label: "Totals, biggest first" },
      ]}
      onChange={(v) => {
        const over = v === "total" ? "total" : "time";
        onChange(over);
        onChart(over === "total" ? "table" : "line");
      }}
    />
  );
}

/** A hand-written query (SQL, DAX, HogQL) in a monospace box; Ctrl+Enter runs it. */
export function RawQuery({
  id,
  label,
  value,
  onChange,
  onRun,
  placeholder,
  rows = 6,
  children,
}: {
  id: string;
  label: string;
  value: string;
  onChange: (value: string) => void;
  onRun: () => void;
  placeholder?: string;
  rows?: number;
  children?: ReactNode;
}) {
  return (
    <Field>
      <FieldLabel htmlFor={id}>{label}</FieldLabel>
      <Textarea
        id={id}
        rows={rows}
        className="font-mono text-xs"
        placeholder={placeholder}
        value={value}
        onChange={(e) => onChange(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Enter" && (e.metaKey || e.ctrlKey)) {
            e.preventDefault();
            onRun();
          }
        }}
      />
      {children && <FieldDescription>{children}</FieldDescription>}
    </Field>
  );
}

/** Build it from fields, or write it by hand. */
export function ModeSwitch({
  raw,
  rawLabel,
  onChange,
}: {
  raw: boolean;
  rawLabel: string;
  onChange: (raw: boolean) => void;
}) {
  return (
    <div className="flex gap-2">
      <Button type="button" size="sm" variant={raw ? "outline" : "default"} onClick={() => raw && onChange(false)}>
        Build it
      </Button>
      <Button type="button" size="sm" variant={raw ? "default" : "outline"} onClick={() => !raw && onChange(true)}>
        {rawLabel}
      </Button>
    </div>
  );
}

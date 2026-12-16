import { Button } from "@pinmeld/ui/components/button";
import { DatePicker } from "@pinmeld/ui/components/date-picker";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { ExternalLink, Plus, Trash2 } from "lucide-react";
import { type FormEvent, useEffect, useState } from "react";
import {
  cleanOptions,
  FIELD_TYPE_LABELS,
  FIELD_TYPES,
  type FieldDef,
  type FieldType,
  type FieldValue,
  parseFieldValue,
} from "./kanbanFields";

/** One custom field's value on a task, edited in place. */
export function FieldValueInput({
  field,
  value,
  disabled,
  onChange,
}: {
  field: FieldDef;
  value: FieldValue | undefined;
  disabled: boolean;
  onChange: (value: FieldValue | undefined) => void;
}) {
  const label = `${field.name}`;
  switch (field.type) {
    case "checkbox":
      return (
        <input
          type="checkbox"
          aria-label={label}
          checked={value === true}
          disabled={disabled}
          onChange={(e) => onChange(e.target.checked ? true : undefined)}
        />
      );
    case "date":
      return (
        <DatePicker
          value={typeof value === "string" ? value : undefined}
          onChange={(v) => onChange(v ? parseFieldValue(field, v) : undefined)}
          disabled={disabled}
        />
      );
    case "select":
      return (
        <NativeSelect
          size="sm"
          aria-label={label}
          disabled={disabled}
          value={typeof value === "string" ? value : ""}
          onChange={(e) => onChange(parseFieldValue(field, e.target.value))}
        >
          <NativeSelectOption value="">—</NativeSelectOption>
          {field.options.map((o) => (
            <NativeSelectOption key={o} value={o}>
              {o}
            </NativeSelectOption>
          ))}
          {typeof value === "string" && value && !field.options.includes(value) && (
            <NativeSelectOption value={value}>{value} (no longer a choice)</NativeSelectOption>
          )}
        </NativeSelect>
      );
    default:
      return <TextValue field={field} value={value} disabled={disabled} onChange={onChange} />;
  }
}

/** Text, number and link fields: saved when the box loses focus or Enter is pressed. */
function TextValue({
  field,
  value,
  disabled,
  onChange,
}: {
  field: FieldDef;
  value: FieldValue | undefined;
  disabled: boolean;
  onChange: (value: FieldValue | undefined) => void;
}) {
  const shown = value === undefined ? "" : String(value);
  const [draft, setDraft] = useState(shown);
  useEffect(() => setDraft(shown), [shown]);
  const save = () => {
    if (draft.trim() === shown) return;
    onChange(parseFieldValue(field, draft));
  };
  return (
    <span className="flex min-w-0 items-center gap-1">
      <input
        className="kanban-field-input"
        aria-label={field.name}
        inputMode={field.type === "number" ? "decimal" : undefined}
        placeholder="—"
        value={draft}
        disabled={disabled}
        onChange={(e) => setDraft(e.target.value)}
        onBlur={save}
        onKeyDown={(e) => {
          if (e.key === "Enter") (e.target as HTMLInputElement).blur();
          if (e.key === "Escape") setDraft(shown);
        }}
      />
      {field.type === "url" && typeof value === "string" && value && (
        <a href={value} target="_blank" rel="noopener noreferrer" title="Open the link" className="shrink-0">
          <ExternalLink className="size-3.5 text-muted-foreground hover:text-foreground" />
        </a>
      )}
    </span>
  );
}

/**
 * A list of field definitions to add to, rename and remove: the kanban's own (saved live) or the organisation's
 * (saved by the caller). Types can't change once made, as values written for one type wouldn't fit another.
 */
export function FieldDefsEditor({
  fields,
  disabled,
  onAdd,
  onRename,
  onOptions,
  onRemove,
  removeWarning,
}: {
  fields: Pick<FieldDef, "id" | "name" | "type" | "options">[];
  disabled: boolean;
  onAdd: (field: { name: string; type: FieldType; options: string[] }) => void;
  onRename: (id: string, name: string) => void;
  onOptions: (id: string, options: string[]) => void;
  onRemove: (id: string) => void;
  removeWarning: string;
}) {
  const [name, setName] = useState("");
  const [type, setType] = useState<FieldType>("text");
  const [options, setOptions] = useState("");
  const add = (e: FormEvent) => {
    e.preventDefault();
    const list = cleanOptions(options.split(","));
    if (!name.trim() || (type === "select" && list.length === 0)) return;
    onAdd({ name: name.trim(), type, options: type === "select" ? list : [] });
    setName("");
    setOptions("");
  };
  return (
    <div className="space-y-2">
      {fields.length === 0 && <p className="text-sm text-muted-foreground">No fields yet.</p>}
      <ul className="space-y-1.5">
        {fields.map((f) => (
          <li key={f.id} className="flex flex-wrap items-center gap-2">
            <Input
              className="h-8 w-44"
              aria-label="Field name"
              defaultValue={f.name}
              disabled={disabled}
              maxLength={60}
              onBlur={(e) =>
                e.target.value.trim() && e.target.value.trim() !== f.name && onRename(f.id, e.target.value)
              }
            />
            <span className="w-20 text-xs text-muted-foreground">{FIELD_TYPE_LABELS[f.type]}</span>
            {f.type === "select" && (
              <Input
                className="h-8 min-w-40 flex-1"
                aria-label={`${f.name}: choices, separated by commas`}
                defaultValue={f.options.join(", ")}
                disabled={disabled}
                onBlur={(e) => {
                  const next = cleanOptions(e.target.value.split(","));
                  if (next.length > 0 && next.join("\n") !== f.options.join("\n")) onOptions(f.id, next);
                }}
              />
            )}
            {!disabled && (
              <Button
                variant="ghost"
                size="icon-sm"
                title={`Remove ${f.name}`}
                onClick={() => window.confirm(`Remove the field "${f.name}"? ${removeWarning}`) && onRemove(f.id)}
              >
                <Trash2 />
              </Button>
            )}
          </li>
        ))}
      </ul>
      {!disabled && (
        <form onSubmit={add} className="flex flex-wrap items-end gap-2 border-t pt-2">
          <Input
            className="h-8 w-44"
            placeholder="New field's name"
            aria-label="New field's name"
            maxLength={60}
            value={name}
            onChange={(e) => setName(e.target.value)}
          />
          <NativeSelect size="sm" aria-label="Type" value={type} onChange={(e) => setType(e.target.value as FieldType)}>
            {FIELD_TYPES.map((t) => (
              <NativeSelectOption key={t} value={t}>
                {FIELD_TYPE_LABELS[t]}
              </NativeSelectOption>
            ))}
          </NativeSelect>
          {type === "select" && (
            <Input
              className="h-8 min-w-40 flex-1"
              placeholder="Choices, separated by commas"
              aria-label="Choices, separated by commas"
              value={options}
              onChange={(e) => setOptions(e.target.value)}
            />
          )}
          <Button type="submit" size="sm" variant="outline" disabled={!name.trim()}>
            <Plus data-icon="inline-start" /> Add field
          </Button>
        </form>
      )}
    </div>
  );
}

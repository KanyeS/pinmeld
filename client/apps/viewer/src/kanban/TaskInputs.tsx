import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Link2, Plus } from "lucide-react";
import { type FormEvent, useEffect, useRef, useState } from "react";
import { useKanbanContext } from "./kanbanContext";
import { addRelation, RELATION_LABELS, RELATION_TYPES, type RelationType, type Task } from "./kanbanModel";
import { TaskPicker } from "./pickers";

/** The task panel's boxes for its title and estimate, and for adding sub-tasks and links. */

export function TitleInput({
  task,
  canEdit,
  onSave,
}: {
  task: Task;
  canEdit: boolean;
  onSave: (title: string) => void;
}) {
  const [value, setValue] = useState(task.title);
  const editing = useRef(false);
  useEffect(() => {
    if (!editing.current) setValue(task.title);
  }, [task.title]);
  const save = () => {
    editing.current = false;
    if (value.trim() && value.trim() !== task.title) onSave(value);
    else setValue(task.title);
  };
  return (
    <textarea
      className="kanban-panel-title"
      rows={1}
      value={value}
      maxLength={500}
      readOnly={!canEdit}
      aria-label="Title"
      onFocus={() => (editing.current = true)}
      onChange={(e) => setValue(e.target.value.replace(/\n/g, " "))}
      onBlur={save}
      onKeyDown={(e) => {
        if (e.key === "Enter") {
          e.preventDefault();
          (e.target as HTMLTextAreaElement).blur();
        }
        if (e.key === "Escape") {
          setValue(task.title);
          editing.current = false;
        }
      }}
    />
  );
}

export function EstimateInput({
  value,
  disabled,
  onSave,
}: {
  value?: number | undefined;
  disabled: boolean;
  onSave: (v: number | undefined) => void;
}) {
  const [text, setText] = useState(value === undefined ? "" : String(value));
  useEffect(() => setText(value === undefined ? "" : String(value)), [value]);
  return (
    <input
      className="h-8 w-24 rounded-xl bg-transparent px-2 text-sm hover:bg-muted focus:bg-muted focus:outline-none"
      inputMode="decimal"
      placeholder="Points"
      aria-label="Estimate"
      disabled={disabled}
      value={text}
      onChange={(e) => setText(e.target.value)}
      onBlur={() => {
        const n = Number.parseFloat(text);
        const next = Number.isFinite(n) && n > 0 ? Math.min(n, 10_000) : undefined;
        if (next !== value) onSave(next);
      }}
    />
  );
}

export function AddInline({ placeholder, onAdd }: { placeholder: string; onAdd: (title: string) => Promise<void> }) {
  const [value, setValue] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (!value.trim() || busy) return;
    setBusy(true);
    try {
      await onAdd(value);
      setValue("");
      setError("");
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  };
  return (
    <form onSubmit={submit} className="mt-1 flex items-center gap-1">
      <Plus className="size-3.5 shrink-0 text-muted-foreground" />
      <input
        className="h-8 min-w-0 flex-1 rounded-lg bg-transparent px-1 text-sm outline-none placeholder:text-muted-foreground focus:bg-muted"
        placeholder={placeholder}
        value={value}
        disabled={busy}
        maxLength={500}
        onChange={(e) => setValue(e.target.value)}
      />
      {error && <span className="text-xs text-destructive">{error}</span>}
    </form>
  );
}

export function AddLink({ task, others }: { task: Task; others: Task[] }) {
  const { doc } = useKanbanContext();
  const [type, setType] = useState<RelationType | "blocked-by">("blocks");
  return (
    <div className="mt-1 flex items-center gap-1">
      <NativeSelect
        size="sm"
        aria-label="How they're linked"
        value={type}
        onChange={(e) => setType(e.target.value as RelationType)}
      >
        {RELATION_TYPES.map((t) => (
          <NativeSelectOption key={t} value={t}>
            {RELATION_LABELS[t].out}
          </NativeSelectOption>
        ))}
        <NativeSelectOption value="blocked-by">is blocked by</NativeSelectOption>
      </NativeSelect>
      <TaskPicker
        tasks={others}
        onPick={(other) =>
          type === "blocked-by"
            ? addRelation(doc, other.id, task.id, "blocks")
            : addRelation(doc, task.id, other.id, type)
        }
      >
        <Link2 className="size-3.5" /> Pick a task
      </TaskPicker>
    </div>
  );
}

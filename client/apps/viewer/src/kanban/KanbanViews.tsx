import { Button } from "@pinmeld/ui/components/button";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { cn } from "@pinmeld/ui/lib/utils";
import { Plus, X } from "lucide-react";
import { type ReactNode, useState } from "react";
import type { KanbanState } from "./kanbanContext";
import { type FieldDef, type FieldValue, type KanbanLayout, type SavedView, showFieldValue } from "./kanbanFields";
import { type Filters, filtersOf, NO_FILTERS } from "./kanbanFilters";
import { columnOf, dueState, type Task, tasksIn } from "./kanbanModel";
import { PRIORITY_LABELS } from "./TaskCard";

/** The value a custom field filter wants: a choice, yes, one of the values in use, or none. */
export function FieldFilterValue({
  field,
  value,
  used,
  onChange,
}: {
  field: FieldDef;
  value: string;
  used: (FieldValue | undefined)[];
  onChange: (value: string) => void;
}) {
  const options =
    field.type === "select"
      ? field.options
      : field.type === "checkbox"
        ? ["true"]
        : [...new Set(used.filter((v) => v !== undefined && v !== "").map(String))].sort().slice(0, 100);
  return (
    <NativeSelect size="sm" aria-label={`${field.name} is`} value={value} onChange={(e) => onChange(e.target.value)}>
      <NativeSelectOption value="">Any {field.name}</NativeSelectOption>
      <NativeSelectOption value="-">No {field.name}</NativeSelectOption>
      {options.map((o) => (
        <NativeSelectOption key={o} value={o}>
          {field.type === "checkbox" ? `${field.name}: yes` : o}
        </NativeSelectOption>
      ))}
    </NativeSelect>
  );
}

/**
 * Saved views: named filters, grouping and layout that everyone on the kanban sees, above its toolbar. Picking one
 * applies it; changing the filters after shows "Save" to update it, or to save them as a new view.
 */
export function ViewsBar({
  views,
  active,
  current,
  canEdit,
  onPick,
  onSave,
  onRemove,
  summary,
}: {
  views: SavedView[];
  active: string | null;
  current: { filters: Filters; groupBy: string; layout: KanbanLayout };
  canEdit: boolean;
  onPick: (view: SavedView | null) => void;
  onSave: (name: string, id?: string) => void;
  onRemove: (id: string) => void;
  summary: ReactNode;
}) {
  const [naming, setNaming] = useState(false);
  const [name, setName] = useState("");
  const view = views.find((v) => v.id === active) ?? null;
  const same = (a: { filters: unknown; groupBy: string; layout: string }) =>
    JSON.stringify(a.filters) === JSON.stringify(current.filters) &&
    a.groupBy === current.groupBy &&
    a.layout === current.layout;
  const changed = view
    ? !same({ ...view, filters: filtersOf(view.filters) })
    : !same({ filters: NO_FILTERS, groupBy: "none", layout: "board" });
  return (
    <nav className="kanban-views" aria-label="Saved views">
      <button type="button" className="kanban-view-tab" aria-pressed={active === null} onClick={() => onPick(null)}>
        All tasks
      </button>
      {views.map((v) => (
        <span key={v.id} className="inline-flex items-center">
          <button type="button" className="kanban-view-tab" aria-pressed={v.id === active} onClick={() => onPick(v)}>
            {v.name}
          </button>
          {canEdit && v.id === active && (
            <button
              type="button"
              className="text-muted-foreground hover:text-foreground"
              title={`Delete the view "${v.name}"`}
              onClick={() => window.confirm(`Delete the view "${v.name}" for everyone?`) && onRemove(v.id)}
            >
              <X className="size-3.5" />
            </button>
          )}
        </span>
      ))}
      {canEdit && changed && !naming && (
        <>
          {view && (
            <Button variant="ghost" size="xs" onClick={() => onSave(view.name, view.id)}>
              Save to "{view.name}"
            </Button>
          )}
          <Button
            variant="ghost"
            size="xs"
            onClick={() => {
              setName("");
              setNaming(true);
            }}
          >
            <Plus data-icon="inline-start" /> Save as a view
          </Button>
        </>
      )}
      {naming && (
        <form
          className="inline-flex items-center gap-1"
          onSubmit={(e) => {
            e.preventDefault();
            if (!name.trim()) return;
            onSave(name);
            setNaming(false);
          }}
        >
          <input
            // biome-ignore lint/a11y/noAutofocus: opened by the button just pressed, to type its name
            autoFocus
            className="h-7 w-40 rounded-md border bg-background px-2 text-sm"
            placeholder="The view's name"
            aria-label="The view's name"
            maxLength={60}
            value={name}
            onChange={(e) => setName(e.target.value)}
            onKeyDown={(e) => e.key === "Escape" && setNaming(false)}
          />
          <Button type="submit" size="xs" disabled={!name.trim()}>
            Save
          </Button>
        </form>
      )}
      <span className="flex-1" />
      {summary}
    </nav>
  );
}

/** Counts of the tasks shown: how many, per kind of column, and how many are overdue. */
export function Summary({ state, visible }: { state: KanbanState; visible: (task: Task) => boolean }) {
  const shown = [...state.tasks.values()].filter(visible);
  const count = { todo: 0, doing: 0, done: 0 };
  let overdue = 0;
  for (const t of shown) {
    const category = columnOf(t, state.columns)?.category ?? "todo";
    count[category]++;
    if (dueState(t.due, category === "done") === "overdue") overdue++;
  }
  return (
    <span className="text-xs text-muted-foreground tabular-nums" aria-live="polite">
      {shown.length} {shown.length === 1 ? "task" : "tasks"} · {count.todo} to do · {count.doing} in progress ·{" "}
      {count.done} done
      {overdue > 0 && <span className="text-destructive"> · {overdue} overdue</span>}
    </span>
  );
}

/** The tasks shown, as a table: one row each, in board order, with every custom field as a column. */
export function TaskList({
  state,
  visible,
  fields,
  people,
  onOpen,
}: {
  state: KanbanState;
  visible: (task: Task) => boolean;
  fields: FieldDef[];
  people: Map<string, { displayName: string }>;
  onOpen: (taskId: string) => void;
}) {
  const rows = state.columns.flatMap((c) => tasksIn(c.id, state.columns, state.tasks.values()).filter(visible));
  return (
    <div className="kanban-list">
      {rows.length === 0 ? (
        <p className="py-6 text-sm text-muted-foreground">No task matches.</p>
      ) : (
        <table>
          <thead>
            <tr>
              <th>Key</th>
              <th>Title</th>
              <th>Status</th>
              <th>Assignees</th>
              <th>Priority</th>
              <th>Due</th>
              {fields.map((f) => (
                <th key={f.id}>{f.name}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {rows.map((t) => {
              const column = columnOf(t, state.columns);
              const late = dueState(t.due, column?.category === "done") === "overdue";
              return (
                <tr key={t.id}>
                  <td className="font-mono text-xs text-muted-foreground">{t.key}</td>
                  <td>
                    <button type="button" className="text-left hover:underline" onClick={() => onOpen(t.id)}>
                      {t.title}
                    </button>
                  </td>
                  <td className="whitespace-nowrap">{column?.name}</td>
                  <td>{t.assignees.map((a) => people.get(a)?.displayName ?? "Someone").join(", ") || "—"}</td>
                  <td>{PRIORITY_LABELS[t.priority]}</td>
                  <td className={cn("whitespace-nowrap", late && "text-destructive")}>{t.due ?? "—"}</td>
                  {fields.map((f) => (
                    <td key={f.id}>{showFieldValue(f, t.fields[f.id]) || "—"}</td>
                  ))}
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
    </div>
  );
}

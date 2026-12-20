import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@pinmeld/ui/components/dropdown-menu";
import { cn } from "@pinmeld/ui/lib/utils";
import { ArrowLeft, ArrowRight, Check, MoreHorizontal, Pencil, Plus, Trash2 } from "lucide-react";
import { type FormEvent, useState } from "react";
import { useKanbanContext } from "./kanbanContext";
import {
  addColumn,
  CATEGORIES,
  type Category,
  type Column,
  moveColumn,
  removeColumn,
  type Task,
  updateColumn,
} from "./kanbanModel";

/** A column's name, count and menu, and the box for adding a task to it. */

export const CATEGORY_LABELS: Record<Category, string> = { todo: "To do", doing: "In progress", done: "Done" };

export interface Lane {
  id: string;
  title: string;
  /** What a card dropped in this lane gets. */
  patch: { assignees?: string[]; parent?: string };
  /** Who a task is assigned to / under, to put it in this lane. */
  has: (task: Task) => boolean;
}

/* ------------------------------------------------------------------ a column's heading */

export function ColumnHeader({
  column,
  columns,
  index,
  count,
  canEdit,
}: {
  column: Column;
  columns: Column[];
  index: number;
  count: number;
  canEdit: boolean;
}) {
  const { doc } = useKanbanContext();
  const [renaming, setRenaming] = useState(false);
  const [name, setName] = useState(column.name);
  const over = column.wip !== undefined && count > column.wip;
  const submit = (e?: FormEvent) => {
    e?.preventDefault();
    setRenaming(false);
    if (name.trim() && name.trim() !== column.name) updateColumn(doc, column.id, { name });
  };
  const left = columns[index - 1];
  const right = columns[index + 1];
  const neighbour = left ?? right;
  return (
    <div className={cn("kanban-column-header", `kanban-column-${column.category}`)}>
      {renaming ? (
        <form onSubmit={submit} className="min-w-0 flex-1">
          <input
            // biome-ignore lint/a11y/noAutofocus: opened by double-clicking the name, to type it
            autoFocus
            className="kanban-column-rename"
            value={name}
            maxLength={100}
            onChange={(e) => setName(e.target.value)}
            onBlur={() => submit()}
            onKeyDown={(e) => e.key === "Escape" && setRenaming(false)}
          />
        </form>
      ) : (
        <h2
          className="kanban-column-name"
          onDoubleClick={() => {
            if (!canEdit) return;
            setName(column.name);
            setRenaming(true);
          }}
        >
          {column.name}
        </h2>
      )}
      <span
        className={cn("kanban-count", over && "kanban-count-over")}
        title={column.wip ? `Limit: ${column.wip}` : undefined}
      >
        {count}
        {column.wip !== undefined && ` / ${column.wip}`}
      </span>
      {column.category === "done" && <Check className="size-3.5 text-emerald-600" aria-label="Done column" />}
      {canEdit && (
        <DropdownMenu>
          <DropdownMenuTrigger className="kanban-column-menu" aria-label={`${column.name}: column actions`}>
            <MoreHorizontal className="size-4" />
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end">
            <DropdownMenuItem
              onClick={() => {
                setName(column.name);
                setRenaming(true);
              }}
            >
              <Pencil /> Rename
            </DropdownMenuItem>
            <DropdownMenuItem
              onClick={() => {
                const value = window.prompt(
                  "At most how many tasks in this column? Leave empty for no limit.",
                  column.wip ? String(column.wip) : "",
                );
                if (value === null) return;
                updateColumn(doc, column.id, { wip: Number.parseInt(value, 10) || undefined });
              }}
            >
              Limit cards (WIP)…
            </DropdownMenuItem>
            <DropdownMenuSeparator />
            <DropdownMenuLabel>Counts as</DropdownMenuLabel>
            {CATEGORIES.map((c) => (
              <DropdownMenuItem key={c} onClick={() => updateColumn(doc, column.id, { category: c })}>
                {column.category === c ? <Check /> : <span className="size-4" />} {CATEGORY_LABELS[c]}
              </DropdownMenuItem>
            ))}
            <DropdownMenuSeparator />
            <DropdownMenuItem
              disabled={!left}
              onClick={() => left && moveColumn(doc, column.id, columns[index - 2]?.id ?? null, left.id)}
            >
              <ArrowLeft /> Move left
            </DropdownMenuItem>
            <DropdownMenuItem
              disabled={!right}
              onClick={() => right && moveColumn(doc, column.id, right.id, columns[index + 2]?.id ?? null)}
            >
              <ArrowRight /> Move right
            </DropdownMenuItem>
            <DropdownMenuItem
              onClick={() =>
                addColumn(doc, "New column", column.category === "done" ? "doing" : column.category, column.id)
              }
            >
              <Plus /> Add a column after
            </DropdownMenuItem>
            <DropdownMenuSeparator />
            <DropdownMenuItem
              variant="destructive"
              disabled={!neighbour}
              onClick={() => {
                if (!neighbour) return;
                if (
                  count > 0 &&
                  !window.confirm(
                    `Delete "${column.name}"? Its ${count} task${count === 1 ? "" : "s"} move to "${neighbour.name}".`,
                  )
                )
                  return;
                removeColumn(doc, column.id, neighbour.id);
              }}
            >
              <Trash2 /> Delete column
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      )}
    </div>
  );
}

/* ------------------------------------------------------------------ adding a task */

export function QuickAdd({ column, lane }: { column: string; lane: Lane }) {
  const { createTask } = useKanbanContext();
  const [open, setOpen] = useState(false);
  const [title, setTitle] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const submit = async (e: { preventDefault(): void }) => {
    e.preventDefault();
    if (!title.trim() || busy) return;
    setBusy(true);
    try {
      await createTask({
        title,
        column,
        assignees: lane.patch.assignees,
        parent: lane.patch.parent || undefined,
      });
      setTitle("");
      setError("");
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  };
  if (!open)
    return (
      <button type="button" className="kanban-quick-add" data-quick-add={column} onClick={() => setOpen(true)}>
        <Plus className="size-3.5" /> Create
      </button>
    );
  return (
    <form onSubmit={submit} className="kanban-quick-form">
      <textarea
        // biome-ignore lint/a11y/noAutofocus: opened by pressing Create (or C), to type the task
        autoFocus
        rows={2}
        className="kanban-quick-input"
        placeholder="What needs doing?"
        value={title}
        maxLength={500}
        disabled={busy}
        onChange={(e) => setTitle(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Enter" && !e.shiftKey) void submit(e);
          if (e.key === "Escape") setOpen(false);
        }}
        onBlur={() => !title.trim() && setOpen(false)}
      />
      {error && <p className="text-xs text-destructive">{error}</p>}
      <p className="text-xs text-muted-foreground">Enter to add, Esc to close</p>
    </form>
  );
}

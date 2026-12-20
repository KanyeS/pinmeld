import { publicOrigin } from "@pinmeld/docs/host";
import { Button } from "@pinmeld/ui/components/button";
import { DatePicker } from "@pinmeld/ui/components/date-picker";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { Copy, ExternalLink, FileText, ListTree, Pin, Tag, Trash2, X } from "lucide-react";
import { Fragment, useMemo, useState } from "react";
import { pathOf } from "@/docs/links";
import { docPath } from "@/lib/docsApi";
import { kanbanQueries } from "@/lib/kanbanApi";
import { navigate } from "@/lib/router";
import { CATEGORY_LABELS } from "./ColumnHeader";
import { FieldValueInput } from "./FieldInputs";
import { type KanbanState, useKanbanContext } from "./kanbanContext";
import { setFieldValue, useAllFields } from "./kanbanFields";
import {
  columnOf,
  dueState,
  isAncestor,
  linksOf,
  moveTask,
  PRIORITIES,
  removeRelation,
  removeTasks,
  subtasksOf,
  TASK_TYPES,
  type Task,
  tasksIn,
  updateTask,
} from "./kanbanModel";
import { PeoplePicker, TagPicker, TaskPicker } from "./pickers";
import { PRIORITY_LABELS, PriorityIcon, TYPE_LABELS, TypeIcon } from "./TaskCard";
import { AddInline, AddLink, EstimateInput, TitleInput } from "./TaskInputs";
import { LinkedDoc, TaskDescription } from "./TaskText";

/** The task's details beside the board: everything about it, editable live. */
export function TaskPanel({ task, state, onClose }: { task: Task; state: KanbanState; onClose: () => void }) {
  const { doc, canEdit, people, meId, orgId, kanbanId, tree, openTask, createTask, pinTask } = useKanbanContext();
  const { columns, tasks, relations } = state;
  const fields = useAllFields(kanbanId, state.fields);
  const column = columnOf(task, columns);
  const done = column?.category === "done";
  const knownTags = useMemo(() => (tree.tags ?? []).map((t) => t.tag), [tree.tags]);
  const [error, setError] = useState("");

  const set = (patch: Parameters<typeof updateTask>[2]) => updateTask(doc, task.id, patch);
  const subtasks = subtasksOf(task.id, tasks, columns);
  const links = linksOf(task.id, relations, tasks);
  const parent = task.parent ? tasks.get(task.parent) : undefined;
  const others = [...tasks.values()].filter((t) => t.id !== task.id);

  const moveTo = (columnId: string) => {
    const last = tasksIn(columnId, columns, tasks.values())
      .filter((t) => t.id !== task.id)
      .at(-1);
    moveTask(doc, task.id, columnId, last?.id ?? null, null);
  };

  const copyLink = () => {
    const url = `${publicOrigin()}${docPath(orgId, kanbanId)}?task=${encodeURIComponent(task.key)}`;
    void navigator.clipboard?.writeText(url);
  };

  const remove = () => {
    const extra = subtasks.length
      ? ` Its ${subtasks.length} sub-task${subtasks.length === 1 ? "" : "s"} stay, on their own.`
      : "";
    if (!window.confirm(`Delete ${task.key} "${task.title}"?${extra} You can bring it back from the kanban's history.`))
      return;
    removeTasks(doc, [task.id]);
    onClose();
  };

  return (
    <aside className="kanban-panel" aria-label={`${task.key} ${task.title}`}>
      <header className="kanban-panel-head">
        <NativeSelect
          size="sm"
          aria-label="Type"
          disabled={!canEdit}
          value={task.type}
          onChange={(e) => set({ type: e.target.value as Task["type"] })}
          className="w-28"
        >
          {TASK_TYPES.map((t) => (
            <NativeSelectOption key={t} value={t}>
              {TYPE_LABELS[t]}
            </NativeSelectOption>
          ))}
        </NativeSelect>
        <TypeIcon type={task.type} />
        <span className="font-mono text-sm text-muted-foreground">{task.key}</span>
        {task.extKey && (
          <a href={task.extUrl} target="_blank" rel="noreferrer" className="kanban-ext" title="Open in Jira">
            <ExternalLink className="size-3" /> {task.extKey}
          </a>
        )}
        <span className="flex-1" />
        {pinTask && (
          <Button
            variant="ghost"
            size="icon-sm"
            title="Put it on the board as a card of its own"
            onClick={() => pinTask(task)}
          >
            <Pin />
          </Button>
        )}
        <Button variant="ghost" size="icon-sm" title="Copy a link to this task" onClick={copyLink}>
          <Copy />
        </Button>
        {canEdit && (
          <Button variant="ghost" size="icon-sm" title="Delete task" onClick={remove}>
            <Trash2 />
          </Button>
        )}
        <Button variant="ghost" size="icon-sm" title="Close (Esc)" onClick={onClose}>
          <X />
        </Button>
      </header>

      <div className="kanban-panel-body">
        {parent && (
          <button type="button" className="kanban-panel-parent" onClick={() => openTask(parent.id)}>
            <ListTree className="size-3.5" /> {parent.key} {parent.title}
          </button>
        )}
        <TitleInput key={task.id} task={task} canEdit={canEdit} onSave={(title) => set({ title })} />

        <dl className="kanban-fields">
          <dt>Status</dt>
          <dd>
            <NativeSelect
              size="sm"
              aria-label="Status"
              disabled={!canEdit}
              value={column?.id ?? ""}
              onChange={(e) => moveTo(e.target.value)}
            >
              {columns.map((c) => (
                <NativeSelectOption key={c.id} value={c.id}>
                  {c.name}
                </NativeSelectOption>
              ))}
            </NativeSelect>
            {column && <span className="ml-2 text-xs text-muted-foreground">{CATEGORY_LABELS[column.category]}</span>}
          </dd>

          <dt>Assignees</dt>
          <dd>
            <PeoplePicker
              value={task.assignees}
              onChange={(assignees) => set({ assignees })}
              people={people}
              meId={meId}
              disabled={!canEdit}
            />
          </dd>

          <dt>Priority</dt>
          <dd className="flex items-center gap-2">
            <PriorityIcon priority={task.priority} />
            <NativeSelect
              size="sm"
              aria-label="Priority"
              disabled={!canEdit}
              value={task.priority}
              onChange={(e) => set({ priority: e.target.value as Task["priority"] })}
            >
              {PRIORITIES.map((p) => (
                <NativeSelectOption key={p} value={p}>
                  {PRIORITY_LABELS[p]}
                </NativeSelectOption>
              ))}
            </NativeSelect>
          </dd>

          <dt>Due</dt>
          <dd>
            <DatePicker
              value={task.due}
              onChange={(due) => set({ due })}
              disabled={!canEdit}
              tone={cn(dueState(task.due, done) === "overdue" && "text-destructive font-medium")}
            />
          </dd>

          <dt>Start</dt>
          <dd>
            <DatePicker value={task.start} onChange={(start) => set({ start })} disabled={!canEdit} />
          </dd>

          <dt>Estimate</dt>
          <dd>
            <EstimateInput
              key={task.id}
              value={task.estimate}
              disabled={!canEdit}
              onSave={(estimate) => set({ estimate })}
            />
          </dd>

          <dt>Tags</dt>
          <dd>
            <TagPicker value={task.tags} onChange={(t) => set({ tags: t })} known={knownTags} disabled={!canEdit}>
              {task.tags.length === 0 ? (
                <span className="flex items-center gap-1.5 text-muted-foreground">
                  <Tag className="size-3.5" /> None
                </span>
              ) : (
                task.tags.map((t) => (
                  <span key={t} className="kanban-tag">
                    {t}
                  </span>
                ))
              )}
            </TagPicker>
          </dd>

          <dt>Parent</dt>
          <dd className="flex items-center gap-1">
            {parent ? (
              <>
                <button type="button" className="truncate text-sm hover:underline" onClick={() => openTask(parent.id)}>
                  {parent.key} {parent.title}
                </button>
                {canEdit && (
                  <Button
                    variant="ghost"
                    size="icon-xs"
                    title="Make it stand on its own"
                    onClick={() => set({ parent: undefined })}
                  >
                    <X />
                  </Button>
                )}
              </>
            ) : (
              <TaskPicker
                tasks={others.filter((t) => !isAncestor(task.id, t.id, tasks))}
                onPick={(t) => set({ parent: t.id })}
                disabled={!canEdit}
              >
                <span className="text-muted-foreground">None</span>
              </TaskPicker>
            )}
          </dd>

          {fields.map((f) => (
            <Fragment key={f.id}>
              <dt title={f.scope === "org" ? "A field of the whole organisation" : undefined}>{f.name}</dt>
              <dd>
                <FieldValueInput
                  field={f}
                  value={task.fields[f.id]}
                  disabled={!canEdit}
                  onChange={(v) => setFieldValue(doc, task.id, f.id, v)}
                />
              </dd>
            </Fragment>
          ))}

          <dt>Reporter</dt>
          <dd className="text-sm">{task.reporter ? (people.get(task.reporter)?.displayName ?? "Someone") : "—"}</dd>
        </dl>

        {(state.settings.docLinks || task.docId) && (
          <LinkedDoc task={task} tree={tree.docs} canEdit={canEdit} onError={setError} />
        )}
        {error && <p className="text-sm text-destructive">{error}</p>}

        <section className="kanban-panel-section">
          <h3>
            Sub-tasks
            {subtasks.length > 0 && (
              <span className="kanban-count">
                {subtasks.filter((s) => columnOf(s, columns)?.category === "done").length}/{subtasks.length}
              </span>
            )}
          </h3>
          <ul className="kanban-subtask-list">
            {subtasks.map((s) => {
              const sDone = columnOf(s, columns)?.category === "done";
              return (
                <li key={s.id}>
                  <input
                    type="checkbox"
                    aria-label={`${s.key} done`}
                    checked={sDone}
                    disabled={!canEdit}
                    onChange={() => {
                      const to = columns.find((c) => c.category === (sDone ? "todo" : "done")) ?? columns[0];
                      if (to) {
                        const last = tasksIn(to.id, columns, tasks.values()).at(-1);
                        moveTask(doc, s.id, to.id, last?.id ?? null, null);
                      }
                    }}
                  />
                  <button
                    type="button"
                    className={cn(
                      "min-w-0 flex-1 truncate text-left text-sm hover:underline",
                      sDone && "line-through text-muted-foreground",
                    )}
                    onClick={() => openTask(s.id)}
                  >
                    <span className="mr-1.5 font-mono text-xs text-muted-foreground">{s.key}</span>
                    {s.title}
                  </button>
                  <span className="text-xs text-muted-foreground">{columnOf(s, columns)?.name}</span>
                </li>
              );
            })}
          </ul>
          {canEdit && (
            <AddInline
              placeholder="Add a sub-task"
              onAdd={async (title) => {
                const column = columns.find((c) => c.category === "todo") ?? columns[0];
                if (column) await createTask({ title, column: column.id, parent: task.id });
              }}
            />
          )}
        </section>

        <section className="kanban-panel-section">
          <h3>Linked tasks</h3>
          <ul className="kanban-link-list">
            {links.map((l) => (
              <li key={l.relation.id}>
                <span className={cn("kanban-link-label", l.blockedBy && "text-destructive")}>{l.label}</span>
                <button
                  type="button"
                  className="min-w-0 flex-1 truncate text-left text-sm hover:underline"
                  onClick={() => openTask(l.other.id)}
                >
                  <span className="mr-1.5 font-mono text-xs text-muted-foreground">{l.other.key}</span>
                  <span className={cn(columnOf(l.other, columns)?.category === "done" && "line-through")}>
                    {l.other.title}
                  </span>
                </button>
                {canEdit && (
                  <Button
                    variant="ghost"
                    size="icon-xs"
                    title="Remove link"
                    onClick={() => removeRelation(doc, l.relation.id)}
                  >
                    <X />
                  </Button>
                )}
              </li>
            ))}
          </ul>
          {canEdit && <AddLink task={task} others={others} />}
        </section>

        <Mentions taskKey={task.key} />

        <section className="kanban-panel-section">
          <h3>Description</h3>
          {task.docId ? (
            <p className="text-sm text-muted-foreground">This task's description is its doc, above.</p>
          ) : (
            <TaskDescription key={task.id} taskId={task.id} />
          )}
        </section>

        <p className="kanban-panel-meta">
          {task.createdAt && <>Created {new Date(task.createdAt).toLocaleString()}</>}
          {task.createdBy && people.get(task.createdBy) && <> by {people.get(task.createdBy)?.displayName}</>}
          {task.updatedAt && <> · Updated {new Date(task.updatedAt).toLocaleString()}</>}
        </p>
      </div>
    </aside>
  );
}

/** Docs that link this task with [[task:KEY]]. */
function Mentions({ taskKey }: { taskKey: string }) {
  const { kanbanId } = useKanbanContext();
  const mentions = useQuery({ ...kanbanQueries.mentions(kanbanId, taskKey), enabled: !!taskKey });
  if (!mentions.data?.length) return null;
  return (
    <section className="kanban-panel-section">
      <h3>Mentioned in</h3>
      <ul>
        {mentions.data.map((d) => (
          <li key={d.docId}>
            <button
              type="button"
              className="flex items-center gap-1.5 text-sm hover:underline"
              onClick={() => navigate(docPath(d.organizationId, d.docId))}
            >
              <FileText className="size-3.5 text-muted-foreground" />
              {pathOf(d)}
            </button>
          </li>
        ))}
      </ul>
      <p className="mt-1 text-xs text-muted-foreground">
        Link it from a doc with <code>[[task:{taskKey}]]</code>.
      </p>
    </section>
  );
}

import { addDays, type Column, columnOf, localDate, type Task } from "./kanbanModel";

/** The kanban toolbar's filters; saved views keep them as they are. */
export interface Filters {
  text: string;
  assignees: string[];
  mine: boolean;
  tag: string;
  type: string;
  priority: string;
  hideSubtasks: boolean;
  /** overdue, week (due in the next 7 days), none (no due date). */
  due: string;
  /** open (not in a done column) or done. */
  status: string;
  /** A custom field's id, and the value it must have ("" for any value, "-" for none). */
  field: string;
  fieldValue: string;
}

export const NO_FILTERS: Filters = {
  text: "",
  assignees: [],
  mine: false,
  tag: "",
  type: "",
  priority: "",
  hideSubtasks: false,
  due: "",
  status: "",
  field: "",
  fieldValue: "",
};

/** A saved view's filters, with anything it doesn't say (it was saved before a filter existed) left open. */
export function filtersOf(saved: Record<string, unknown>): Filters {
  const f: Record<string, unknown> = { ...NO_FILTERS };
  for (const key of Object.keys(NO_FILTERS) as (keyof Filters)[]) {
    const v = saved[key];
    if (key === "assignees" ? Array.isArray(v) : typeof v === typeof NO_FILTERS[key]) f[key] = v;
  }
  return f as unknown as Filters;
}

function matchesPeople(task: Task, f: Filters, meId: string): boolean {
  if (f.mine && !task.assignees.includes(meId)) return false;
  return (
    f.assignees.length === 0 ||
    f.assignees.some((a) => (a === "" ? task.assignees.length === 0 : task.assignees.includes(a)))
  );
}

function matchesDue(task: Task, due: string, today: string): boolean {
  if (!due) return true;
  if (due === "none") return !task.due;
  if (!task.due) return false;
  if (due === "overdue") return task.due < today;
  if (due === "week") return task.due >= today && task.due <= addDays(today, 7);
  return true;
}

function matchesField(task: Task, field: string, wanted: string): boolean {
  if (!field) return true;
  const value = task.fields[field];
  const empty = value === undefined || value === "";
  if (wanted === "-") return empty;
  return !empty && (!wanted || String(value) === wanted);
}

function matchesText(task: Task, text: string): boolean {
  if (!text) return true;
  const values = Object.values(task.fields).join(" ");
  return `${task.key} ${task.title} ${task.description?.toString() ?? ""} ${values}`
    .toLowerCase()
    .includes(text.toLowerCase());
}

/** Whether a task passes the filters. */
export function taskMatches(task: Task, f: Filters, meId: string, columns: Column[], today = localDate()): boolean {
  if (f.hideSubtasks && task.parent) return false;
  if (!matchesPeople(task, f, meId)) return false;
  if (f.tag && !task.tags.includes(f.tag)) return false;
  if (f.type && task.type !== f.type) return false;
  if (f.priority && task.priority !== f.priority) return false;
  if (f.status && (f.status === "done") !== (columnOf(task, columns)?.category === "done")) return false;
  return matchesDue(task, f.due, today) && matchesField(task, f.field, f.fieldValue) && matchesText(task, f.text);
}

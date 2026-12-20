import { asList, asObject, isObject } from "@pinmeld/json";
import { DocSession } from "@/docs/collab";
import { summaryDocs } from "@/docs/links";
import { type DocTree, docsApi } from "@/lib/docsApi";
import { kanbanApi } from "@/lib/kanbanApi";
import {
  addColumn,
  addRelation,
  addTask,
  CATEGORIES,
  type Category,
  columnsOf,
  LOCAL,
  PRIORITIES,
  type Priority,
  type RelationType,
  summaryMarkdown,
  TASK_TYPES,
  type TaskType,
  updateColumn,
  updateTask,
} from "./kanbanModel";

/**
 * A kanban from a file: our own JSON export (everything comes back), or a CSV, ours or another tool's (Jira, Linear,
 * Trello and most spreadsheets name their columns close enough). Tasks get new keys from this kanban; links between
 * them, sub-tasks and [[task:…]] mentions in descriptions follow. People are matched by name.
 */

export interface ImportedTask {
  /** The key it had, to keep sub-tasks and links together. */
  key?: string | undefined;
  title: string;
  status: string;
  type: TaskType;
  priority: Priority;
  /** People's names (or emails), matched to people in the organisation. */
  assignees: string[];
  reporter?: string | undefined;
  tags: string[];
  start?: string | undefined;
  due?: string | undefined;
  estimate?: number | undefined;
  /** The parent task's old key. */
  parent?: string | undefined;
  description: string;
  links: { type: RelationType; to: string }[];
  /** A doc it links (our exports' address of it). */
  docUrl?: string | undefined;
}

export interface ImportedKanban {
  columns: { name: string; category: Category; wip?: number | undefined }[];
  tasks: ImportedTask[];
}

/* ------------------------------------------------------------------ CSV */

/** A semicolon-separated file (spreadsheets in many countries write them) when its first line has more ; than ,. */
function separatorOf(src: string): string {
  const firstLine = src.split(/\r?\n/, 1)[0] ?? "";
  return (firstLine.match(/;/g)?.length ?? 0) > (firstLine.match(/,/g)?.length ?? 0) ? ";" : ",";
}

/** CSV rows (RFC 4180: quoted cells, "" inside quotes, line breaks inside quotes, CRLF or LF, a leading BOM). */
export function parseCsv(text: string): string[][] {
  const rows: string[][] = [];
  let row: string[] = [];
  let cell = "";
  let quoted = false;
  const src = text.replace(/^\uFEFF/, "");
  const sep = separatorOf(src);
  for (let i = 0; i < src.length; i++) {
    const c = src[i]!;
    if (quoted) {
      if (c === '"' && src[i + 1] === '"') {
        cell += '"';
        i++;
      } else if (c === '"') quoted = false;
      else cell += c;
    } else if (c === '"' && cell === "") quoted = true;
    else if (c === sep) {
      row.push(cell);
      cell = "";
    } else if (c === "\n" || c === "\r") {
      if (c === "\r" && src[i + 1] === "\n") i++;
      row.push(cell);
      rows.push(row);
      row = [];
      cell = "";
    } else cell += c;
  }
  if (cell || row.length) {
    row.push(cell);
    rows.push(row);
  }
  return rows.map((r) => r.map(unguarded)).filter((r) => r.some((c) => c.trim()));
}

/** The cell without the apostrophe an export puts before text a spreadsheet would run as a formula (see csvCell). */
const unguarded = (cell: string) => (/^'+[=+\-@\t\r]/.test(cell) ? cell.slice(1) : cell);

/** What each field is called in the CSVs we know: ours, Jira's, Linear's, Trello's and common spreadsheet names. */
const HEADERS: Record<string, string[]> = {
  key: ["key", "issue key", "id", "identifier", "card id", "task id"],
  title: ["title", "summary", "name", "card name", "task", "task name", "subject"],
  status: ["status", "column", "list", "list name", "state", "stage"],
  category: ["status category", "status category name"],
  type: ["type", "issue type", "task type"],
  priority: ["priority"],
  assignees: ["assignees", "assignee", "members", "owner", "owners", "assigned to"],
  reporter: ["reporter", "creator", "created by", "author"],
  tags: ["tags", "labels", "label", "tag"],
  start: ["start", "start date"],
  due: ["due", "due date", "duedate", "deadline", "due on"],
  estimate: ["estimate", "story points", "story point estimate", "points", "estimation"],
  parent: ["parent", "parent key", "parent issue", "parent id", "parent summary"],
  links: ["links", "issue links"],
  doc: ["doc"],
  description: ["description", "desc", "body", "notes", "details", "card description"],
};

const DONE_WORDS =
  /\b(done|closed|resolved|complete|completed|shipped|released|finished|archived|cancel(l)?ed|won't do)\b/i;
const DOING_WORDS = /\b(in progress|doing|review|in review|testing|qa|started|active|blocked|wip|development)\b/i;

/** A column's category from its name or the file's own status category. */
function categoryOf(status: string, given?: string): Category {
  const g = (given ?? "").toLowerCase();
  if (g === "done" || g === "complete") return "done";
  if (g === "in progress" || g === "doing" || g === "indeterminate") return "doing";
  if (g === "to do" || g === "todo" || g === "new") return "todo";
  if (DONE_WORDS.test(status)) return "done";
  if (DOING_WORDS.test(status)) return "doing";
  return "todo";
}

function priorityOf(value: string): Priority {
  const v = value.trim().toLowerCase();
  if (PRIORITIES.includes(v as Priority)) return v as Priority;
  if (v === "urgent" || v === "critical" || v === "blocker" || v === "p0" || v === "1") return "highest";
  if (v === "p1" || v === "2") return "high";
  if (v === "p3" || v === "4" || v === "minor") return "low";
  if (v === "p4" || v === "trivial" || v === "5") return "lowest";
  return "medium";
}

function typeOf(value: string): TaskType {
  const v = value.trim().toLowerCase();
  if (TASK_TYPES.includes(v as TaskType)) return v as TaskType;
  if (v === "defect" || v === "incident" || v === "issue") return "bug";
  if (v === "feature" || v === "user story" || v === "improvement") return "story";
  return "task";
}

const MONTHS = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

/** A date as yyyy-mm-dd: ISO dates, Jira's "12/Dec/26 10:00 AM", "3 Dec 2026", or anything the browser reads. */
export function dateOf(value: string): string | undefined {
  const v = value.trim();
  if (!v) return undefined;
  const iso = /^(\d{4})-(\d{2})-(\d{2})/.exec(v);
  if (iso) return `${iso[1]}-${iso[2]}-${iso[3]}`;
  const jira = /^(\d{1,2})[/ -]([A-Za-z]{3})[a-z]*[/ -](\d{2,4})/.exec(v);
  if (jira) {
    const month = MONTHS.indexOf(jira[2]!.toLowerCase());
    if (month >= 0) {
      const year = jira[3]!.length === 2 ? `20${jira[3]}` : jira[3]!;
      return `${year}-${String(month + 1).padStart(2, "0")}-${jira[1]!.padStart(2, "0")}`;
    }
  }
  const parsed = new Date(v);
  if (Number.isNaN(parsed.getTime())) return undefined;
  return `${parsed.getFullYear()}-${String(parsed.getMonth() + 1).padStart(2, "0")}-${String(parsed.getDate()).padStart(2, "0")}`;
}

/** "a, b; c" as ["a", "b", "c"]. */
const list = (value: string) =>
  value
    .split(/[;,\n]/)
    .map((s) => s.trim())
    .filter(Boolean);

/** Our CSV's links ("blocks WEB-3; is blocked by WEB-1"), in this direction only (the other side has its own row). */
function linksOf(value: string): { type: RelationType; to: string }[] {
  const out: { type: RelationType; to: string }[] = [];
  for (const part of value.split(";")) {
    const m = /^\s*(blocks|relates to|duplicates|clones)\s+([A-Z][A-Z0-9]{1,9}-\d+)\s*$/.exec(part);
    if (m) out.push({ type: m[1] === "relates to" ? "relates" : (m[1] as RelationType), to: m[2]! });
  }
  return out;
}

/** Our CSV's cells start with ' when they'd otherwise look like a formula: take it off again. */
const unguard = (value: string) => (/^'[=+\-@\t\r]/.test(value) ? value.slice(1) : value);

/** A kanban from CSV: the first row names the fields; columns are the statuses, in the order they first appear. */
export function kanbanFromCsv(text: string): ImportedKanban {
  const [header, ...rows] = parseCsv(text);
  if (!header) throw new Error("the file is empty");
  const names = header.map((h) => h.trim().toLowerCase());
  // Jira repeats a column (Labels, Labels, …) for each value: every one counts.
  const columnsFor = (field: string) => names.flatMap((n, i) => ((HEADERS[field] ?? []).includes(n) ? [i] : []));
  const indexes = Object.fromEntries(Object.keys(HEADERS).map((f) => [f, columnsFor(f)])) as Record<string, number[]>;
  if (indexes.title!.length === 0) throw new Error("the CSV has no Title (or Summary, or Name) column");
  const get = (row: string[], field: string) =>
    indexes[field]!.map((i) => unguard(row[i] ?? "").trim())
      .filter(Boolean)
      .join(", ");

  const columns: ImportedKanban["columns"] = [];
  const tasks: ImportedTask[] = [];
  for (const row of rows) {
    const title = get(row, "title");
    if (!title) continue;
    const status = get(row, "status") || "To do";
    if (!columns.some((c) => c.name.toLowerCase() === status.toLowerCase())) {
      columns.push({ name: status, category: categoryOf(status, get(row, "category")) });
    }
    const estimate = Number.parseFloat(get(row, "estimate"));
    tasks.push({
      key: get(row, "key") || undefined,
      title,
      status,
      type: typeOf(get(row, "type")),
      priority: priorityOf(get(row, "priority")),
      assignees: list(get(row, "assignees")),
      reporter: get(row, "reporter") || undefined,
      tags: list(get(row, "tags")).map((t) => t.replace(/^#/, "").replace(/\s+/g, "-").toLowerCase()),
      start: dateOf(get(row, "start")),
      due: dateOf(get(row, "due")),
      estimate: Number.isFinite(estimate) ? estimate : undefined,
      parent: get(row, "parent") || undefined,
      description: indexes
        .description!.map((i) => unguard(row[i] ?? ""))
        .join("\n\n")
        .trim(),
      links: linksOf(get(row, "links").replace(/, /g, "; ")),
      docUrl: get(row, "doc") || undefined,
    });
  }
  return { columns: orderColumns(columns), tasks };
}

/** To do columns first, then in progress, then done, each in the order they appeared. */
function orderColumns(columns: ImportedKanban["columns"]): ImportedKanban["columns"] {
  if (columns.length === 0) return [{ name: "To do", category: "todo" }];
  return [...columns].sort((a, b) => CATEGORIES.indexOf(a.category) - CATEGORIES.indexOf(b.category));
}

/* ------------------------------------------------------------------ JSON (our own export) */

/** Whether parsed JSON looks like our kanban export. */
export function isKanbanJson(value: unknown): boolean {
  const v = value as { columns?: unknown; tasks?: unknown } | null;
  return !!v && Array.isArray(v.columns) && Array.isArray(v.tasks);
}

const str = (v: unknown) => (typeof v === "string" ? v : undefined);

/** A kanban from our JSON export: columns in their order, every task, and the links between them. */
export function kanbanFromJson(value: unknown): ImportedKanban {
  if (!isKanbanJson(value)) throw new Error("this JSON isn't a kanban export");
  const v = value as { columns: unknown[]; tasks: unknown[]; links?: unknown };
  const columns: ImportedKanban["columns"] = v.columns.flatMap((c) => {
    const col = asObject(c);
    const name = str(col.name);
    if (!name) return [];
    const category = CATEGORIES.includes(col.category as Category) ? (col.category as Category) : categoryOf(name);
    const wip = typeof col.wipLimit === "number" && col.wipLimit > 0 ? col.wipLimit : undefined;
    return [{ name, category, wip }];
  });
  const links = new Map<string, { type: RelationType; to: string }[]>();
  for (const link of asList(v.links, isObject)) {
    const from = str(link.from);
    const to = str(link.to);
    const type = link.type as RelationType;
    if (!from || !to || !["blocks", "relates", "duplicates", "clones"].includes(type)) continue;
    links.set(from, [...(links.get(from) ?? []), { type, to }]);
  }
  const tasks = v.tasks.flatMap((t): ImportedTask[] => {
    const task = asObject(t);
    const title = str(task.title);
    if (!title) return [];
    const key = str(task.key);
    const names = (x: unknown) => (Array.isArray(x) ? x.filter((n): n is string => typeof n === "string") : []);
    return [
      {
        key,
        title,
        status: str(task.status) ?? columns[0]?.name ?? "To do",
        type: typeOf(str(task.type) ?? ""),
        priority: priorityOf(str(task.priority) ?? ""),
        assignees: names(task.assignees),
        reporter: str(task.reporter),
        tags: names(task.tags),
        start: dateOf(str(task.start) ?? ""),
        due: dateOf(str(task.due) ?? ""),
        estimate: typeof task.estimate === "number" ? task.estimate : undefined,
        parent: str(task.parent),
        description: str(task.description) ?? "",
        links: key ? (links.get(key) ?? []) : [],
        docUrl: str(asObject(task.doc).url),
      },
    ];
  });
  // Statuses no column has (an edited file, say) get one.
  for (const task of tasks) {
    if (!columns.some((c) => c.name === task.status))
      columns.push({ name: task.status, category: categoryOf(task.status) });
  }
  return { columns: columns.length ? columns : orderColumns([]), tasks };
}

/* ------------------------------------------------------------------ making it */

/** Swaps old task keys for new ones in Markdown ([[task:OLD-1]] and bare OLD-1 at word boundaries). */
export function rekey(text: string, keys: Map<string, string>): string {
  if (keys.size === 0) return text;
  return text.replace(/\b([A-Z][A-Z0-9]{1,9}-\d{1,9})\b/g, (key) => keys.get(key) ?? key);
}

/** A person's id by their name, full name or email (ignoring case), if exactly one person matches. */
function personMatcher(people: { id: string; displayName: string; fullName: string }[]) {
  return (name: string): string | undefined => {
    const n = name.trim().replace(/^@/, "").toLowerCase();
    const found = people.filter(
      (p) =>
        p.displayName.toLowerCase() === n ||
        p.fullName.toLowerCase() === n ||
        p.fullName.toLowerCase().split(" ")[0] === n,
    );
    return found.length === 1 ? found[0]!.id : undefined;
  };
}

/** What happened, for the import dialog. */
export interface KanbanImportResult {
  id: string;
  tasks: number;
  /** Names that matched nobody (their tasks were left unassigned). */
  unknownPeople: string[];
}

/** Makes a new kanban from imported data, in `folder`, titled `title`. */
export async function createKanbanFromImport(
  orgId: string,
  folder: string,
  title: string,
  data: ImportedKanban,
  tree: DocTree,
  space: string | null = null,
): Promise<KanbanImportResult> {
  const created = await docsApi.create(orgId, title, folder, "kanban", space);
  const kanbanId = created.id;
  const session = new DocSession(kanbanId);
  session.markdown = () => summaryMarkdown(session.doc, summaryDocs(tree, space));
  const unknown = new Set<string>();
  try {
    await session.open();
    if (!session.loaded || !session.canEdit) throw new Error("the new kanban couldn't be opened");
    const [people, ...keyBatches] = await Promise.all([
      kanbanApi.people(kanbanId).catch(() => []),
      ...Array.from({ length: Math.ceil(data.tasks.length / 100) }, (_, i) =>
        kanbanApi.reserveKeys(kanbanId, Math.min(100, data.tasks.length - i * 100)),
      ),
    ]);
    const newKeys = keyBatches.flat();
    const person = personMatcher(people);
    const ids = (names: string[]) =>
      names.flatMap((name) => {
        const id = person(name);
        if (!id) unknown.add(name);
        return id ? [id] : [];
      });
    const keyMap = new Map<string, string>();
    data.tasks.forEach((t, i) => {
      if (t.key && newKeys[i]) keyMap.set(t.key, newKeys[i]!);
    });
    const docOf = (url?: string) => {
      const id = url ? /\/docs\/([0-9a-f-]{36})/i.exec(url)?.[1] : undefined;
      return id && tree.docs.some((d) => d.id === id) ? id : undefined;
    };

    const doc = session.doc;
    doc.transact(() => {
      // The server gave the kanban its usual columns: the file's replace them.
      for (const id of [...columnsOf(doc).keys()]) columnsOf(doc).delete(id);
      const columnIds = new Map<string, string>();
      let after: string | undefined;
      for (const column of data.columns) {
        after = addColumn(doc, column.name, column.category, after);
        if (column.wip) updateColumn(doc, after, { wip: column.wip });
        columnIds.set(column.name.toLowerCase(), after);
      }
      const taskIds = new Map<string, string>();
      data.tasks.forEach((task, i) => {
        const key = newKeys[i]!;
        const id = addTask(doc, {
          key,
          title: task.title,
          column: columnIds.get(task.status.toLowerCase()) ?? columnIds.values().next().value!,
          type: task.type,
          priority: task.priority,
          assignees: ids(task.assignees),
          tags: task.tags,
          due: task.due,
          description: rekey(task.description, keyMap),
          docId: docOf(task.docUrl),
        });
        updateTask(doc, id, {
          start: task.start,
          estimate: task.estimate,
          reporter: task.reporter ? person(task.reporter) : undefined,
        });
        if (task.key) taskIds.set(task.key, id);
      });
      // Sub-tasks and links, once every task has its id.
      data.tasks.forEach((task) => {
        const id = task.key ? taskIds.get(task.key) : undefined;
        if (!id) return;
        const parent = task.parent ? taskIds.get(task.parent) : undefined;
        if (parent) updateTask(doc, id, { parent });
        for (const link of task.links) {
          const to = taskIds.get(link.to);
          if (to) addRelation(doc, id, to, link.type);
        }
      });
    }, LOCAL);
    await session.snapshot();
  } finally {
    await session.close();
  }
  return { id: kanbanId, tasks: data.tasks.length, unknownPeople: [...unknown] };
}

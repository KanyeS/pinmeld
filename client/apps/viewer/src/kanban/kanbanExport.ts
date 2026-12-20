import type { ExportContext } from "@pinmeld/docs/docExport";
import { publicOrigin } from "@pinmeld/docs/host";
import type * as Y from "yjs";
import { exportContext, save } from "@/docs/doc-view/docExports";
import { type DocTree, docPath } from "@/docs/docsApi";
import { api } from "@/lib/api";
import boardCss from "./kanbanExport.css?raw";
import { FIELD_TYPES, type FieldDef, type FieldType, readFields, showFieldValue } from "./kanbanFields";
import {
  type Column,
  RELATION_LABELS,
  type Relation,
  readColumns,
  readRelations,
  readTasks,
  type Task,
  tasksIn,
} from "./kanbanModel";

/**
 * A kanban as files: CSV (a row per task, for spreadsheets and for importing into Jira or Linear), Markdown (a section
 * per column), a web page or PDF (the board as columns of cards, then each task's details), and JSON (everything, for
 * scripts or moving elsewhere). People are named, linked docs and Jira issues are addresses, and descriptions are made
 * portable like docs' ([[links]] into the app, @names).
 */

export type KanbanExportFormat = "csv" | "markdown" | "pdf" | "html" | "json";

const CATEGORY_NAMES = { todo: "To do", doing: "In progress", done: "Done" } as const;

/** Everything an export needs, read from the live kanban once. */
export interface KanbanExportData {
  title: string;
  columns: Column[];
  /** In board order: column by column, top to bottom. */
  tasks: Task[];
  relations: Relation[];
  /** A person's name, by id. */
  person(id: string): string;
  /** A linked doc's title and address. */
  doc(docId: string): { title: string; url: string } | null;
  /** The kanban's own address with a task open. */
  taskUrl(key: string): string;
  /** A task's description, as portable Markdown. */
  description(task: Task): string;
  /** Custom fields (the organisation's, then the kanban's own): a column each in CSV, by name in JSON. */
  fields?: FieldDef[];
}

/* ------------------------------------------------------------------ shared */

interface TaskFacts {
  status: string;
  category: string;
  assignees: string[];
  reporter: string;
  parent: string;
  links: string[];
  doc: { title: string; url: string } | null;
}

function facts(task: Task, data: KanbanExportData): TaskFacts {
  const column = data.columns.find((c) => c.id === task.column);
  const byId = new Map(data.tasks.map((t) => [t.id, t]));
  const links: string[] = [];
  for (const r of data.relations) {
    const outgoing = r.from === task.id;
    if (!outgoing && r.to !== task.id) continue;
    const other = byId.get(outgoing ? r.to : r.from);
    if (other) links.push(`${outgoing ? RELATION_LABELS[r.type].out : RELATION_LABELS[r.type].in} ${other.key}`);
  }
  return {
    status: column?.name ?? "",
    category: column ? CATEGORY_NAMES[column.category] : "",
    assignees: task.assignees.map((id) => data.person(id)),
    reporter: task.reporter ? data.person(task.reporter) : "",
    parent: task.parent ? (byId.get(task.parent)?.key ?? "") : "",
    links,
    doc: task.docId ? data.doc(task.docId) : null,
  };
}

const isDone = (task: Task, data: KanbanExportData) =>
  data.columns.find((c) => c.id === task.column)?.category === "done";

/* ------------------------------------------------------------------ CSV */

/**
 * A CSV cell: quoted when it needs to be. Cells that a spreadsheet would run as a formula (starting =, +, -, @, tab or
 * return) get a leading apostrophe, so opening the file can't run anything someone typed into a task. So does text that
 * already looks like that, so that importing the file, which takes one off, gives back what was typed.
 */
export function csvCell(value: string | number | undefined): string {
  let text = value === undefined ? "" : String(value);
  if (/^'*[=+\-@\t\r]/.test(text)) text = `'${text}`;
  return /[",\r\n]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text;
}

/** One row per task, in board order. Starts with a byte-order mark so Excel reads it as UTF-8. */
export function kanbanCsv(data: KanbanExportData): string {
  const header = [
    "Key",
    "Title",
    "Status",
    "Status category",
    "Type",
    "Priority",
    "Assignees",
    "Reporter",
    "Tags",
    "Start",
    "Due",
    "Estimate",
    "Parent",
    "Links",
    "Doc",
    "Jira",
    "Created",
    "Updated",
    "Description",
    ...(data.fields ?? []).map((f) => f.name),
  ];
  const rows = data.tasks.map((task) => {
    const f = facts(task, data);
    return [
      task.key,
      task.title,
      f.status,
      f.category,
      task.type,
      task.priority,
      f.assignees.join(", "),
      f.reporter,
      task.tags.join(", "),
      task.start,
      task.due,
      task.estimate,
      f.parent,
      f.links.join("; "),
      f.doc?.url,
      task.extUrl ?? task.extKey,
      task.createdAt,
      task.updatedAt,
      data.description(task).trim(),
      ...(data.fields ?? []).map((f) =>
        f.type === "number" ? (task.fields[f.id] as number | undefined) : showFieldValue(f, task.fields[f.id]),
      ),
    ];
  });
  return `﻿${[header, ...rows].map((row) => row.map(csvCell).join(",")).join("\r\n")}\r\n`;
}

/* ------------------------------------------------------------------ Markdown */

/** A line of a task's details: type, priority, people, dates, tags, parent, links, doc and Jira issue. */
function detailParts(task: Task, f: TaskFacts, markdown: boolean): string[] {
  const parts = [task.type, `${task.priority} priority`];
  if (f.assignees.length) parts.push(f.assignees.map((n) => `@${n}`).join(", "));
  if (task.start) parts.push(`starts ${task.start}`);
  if (task.due) parts.push(`due ${task.due}`);
  if (task.estimate !== undefined) parts.push(`estimate ${task.estimate}`);
  if (task.tags.length) parts.push(task.tags.map((t) => `#${t}`).join(" "));
  if (f.parent) parts.push(`sub-task of ${f.parent}`);
  parts.push(...f.links);
  if (f.doc) parts.push(markdown ? `doc: [${f.doc.title}](${f.doc.url})` : `doc: ${f.doc.title}`);
  if (task.extKey || task.extUrl) {
    const key = task.extKey ?? "Jira";
    parts.push(markdown && task.extUrl ? `Jira: [${key}](${task.extUrl})` : `Jira: ${key}`);
  }
  return parts;
}

/** A section per column; each task a checkbox (ticked in done columns) with its details and description under it. */
export function kanbanMarkdown(data: KanbanExportData): string {
  const out = [`# ${data.title}`, ""];
  for (const column of data.columns) {
    const tasks = data.tasks.filter((t) => t.column === column.id);
    out.push(`## ${column.name} (${tasks.length})`, "");
    if (tasks.length === 0) out.push("_No tasks._", "");
    for (const task of tasks) {
      const f = facts(task, data);
      out.push(`- [${isDone(task, data) ? "x" : " "}] **${task.key}** ${task.title}`);
      out.push(`  ${detailParts(task, f, true).join(" · ")}`);
      const description = data.description(task).trim();
      if (description) out.push("", ...description.split("\n").map((l) => (l ? `  ${l}` : "")));
      out.push("");
    }
  }
  return `${out.join("\n").trimEnd()}\n`;
}

/* ------------------------------------------------------------------ JSON */

/** Everything, with people as names and tasks referred to by key. */
export function kanbanJson(data: KanbanExportData): string {
  const byId = new Map(data.tasks.map((t) => [t.id, t]));
  return `${JSON.stringify(
    {
      title: data.title,
      exportedAt: new Date().toISOString(),
      columns: data.columns.map((c) => ({ name: c.name, category: c.category, wipLimit: c.wip ?? null })),
      tasks: data.tasks.map((task) => {
        const f = facts(task, data);
        return {
          key: task.key,
          title: task.title,
          status: f.status,
          type: task.type,
          priority: task.priority,
          assignees: f.assignees,
          reporter: f.reporter || null,
          tags: task.tags,
          start: task.start ?? null,
          due: task.due ?? null,
          estimate: task.estimate ?? null,
          parent: f.parent || null,
          doc: f.doc,
          jira: task.extKey || task.extUrl ? { key: task.extKey ?? null, url: task.extUrl ?? null } : null,
          createdAt: task.createdAt ?? null,
          updatedAt: task.updatedAt ?? null,
          ...(data.fields?.length
            ? {
                fields: Object.fromEntries(
                  data.fields.filter((f) => task.fields[f.id] !== undefined).map((f) => [f.name, task.fields[f.id]]),
                ),
              }
            : {}),
          description: data.description(task),
          url: data.taskUrl(task.key),
        };
      }),
      links: data.relations.flatMap((r) => {
        const from = byId.get(r.from);
        const to = byId.get(r.to);
        return from && to ? [{ from: from.key, type: r.type, to: to.key }] : [];
      }),
    },
    null,
    2,
  )}\n`;
}

/* ------------------------------------------------------------------ HTML and PDF */

/** The board as columns of cards, then every task's details with its description rendered (diagrams and all). */
export async function kanbanHtml(data: KanbanExportData): Promise<string> {
  const { escapeHtml: esc, exportPage, renderForExport } = await import("@pinmeld/docs/docExport");
  const columns = data.columns.map((column) => {
    const tasks = data.tasks.filter((t) => t.column === column.id);
    const cards = tasks.map((task) => {
      const f = facts(task, data);
      const meta = [
        task.type !== "task" ? task.type : "",
        task.priority !== "medium" ? task.priority : "",
        f.assignees.join(", "),
        task.due ? `due ${task.due}` : "",
        task.tags.map((t) => `#${t}`).join(" "),
      ].filter(Boolean);
      return `<div class="kanban-export-card${isDone(task, data) ? " done" : ""}">
<div class="kanban-export-key"><a href="#task-${esc(task.key)}">${esc(task.key)}</a></div>
<div class="kanban-export-title">${esc(task.title)}</div>
${meta.length ? `<div class="kanban-export-meta">${esc(meta.join(" · "))}</div>` : ""}
</div>`;
    });
    const limit = column.wip ? ` / ${column.wip}` : "";
    return `<section class="kanban-export-column"><h2>${esc(column.name)} <span>${tasks.length}${limit}</span></h2>
${cards.join("\n") || '<div class="kanban-export-empty">No tasks</div>'}</section>`;
  });

  const details: string[] = [];
  for (const task of data.tasks) {
    const f = facts(task, data);
    // The doc is a link after these, not text in them.
    const parts = [f.status, ...detailParts(task, { ...f, doc: null }, false)];
    const description = data.description(task).trim();
    const body = description ? (await renderForExport(description)).outerHTML : "";
    const doc = f.doc ? ` · <a href="${esc(f.doc.url)}">${esc(f.doc.title)}</a>` : "";
    details.push(`<article class="kanban-export-task" id="task-${esc(task.key)}">
<h3><span class="kanban-export-key">${esc(task.key)}</span> ${esc(task.title)}</h3>
<p class="kanban-export-meta">${esc(parts.join(" · "))}${doc} · <a href="${esc(data.taskUrl(task.key))}">open in Pinmeld</a></p>
${body}
</article>`);
  }

  const body = `<div class="kanban-export-board">${columns.join("\n")}</div>
<section class="kanban-export-details"><h2>Task details</h2>${details.join("\n") || "<p>No tasks.</p>"}</section>`;
  return exportPage(data.title, body, { css: boardCss, wide: true });
}

/* ------------------------------------------------------------------ from the live kanban */

/** Reads the kanban once, for an export: tasks in board order, people's names, links made portable. */
async function exportData(
  orgId: string,
  kanbanId: string,
  title: string,
  doc: Y.Doc,
  tree: DocTree,
  people: Map<string, string>,
): Promise<KanbanExportData> {
  const columns = readColumns(doc);
  const taskMap = readTasks(doc);
  const tasks = columns.flatMap((c) => tasksIn(c.id, columns, taskMap.values()));
  // Tasks in no column (from an older version, say) go last rather than missing.
  const placed = new Set(tasks.map((t) => t.id));
  tasks.push(...[...taskMap.values()].filter((t) => !placed.has(t.id)));
  const descriptions = new Map(tasks.map((t) => [t.id, t.description?.toString() ?? ""]));
  const context: ExportContext = await exportContext(orgId, tree, [...descriptions.values()].join("\n\n"), people);
  const { portableMarkdown } = await import("@pinmeld/docs/docExport");
  const origin = publicOrigin();
  return {
    title,
    columns,
    tasks,
    relations: readRelations(doc, taskMap),
    person: (id) => people.get(id.toLowerCase()) ?? "someone",
    doc: (docId) => {
      const d = tree.docs.find((x) => x.id === docId);
      return d ? { title: d.title, url: origin + docPath(orgId, d.id) } : null;
    },
    taskUrl: (key) => `${origin}${docPath(orgId, kanbanId)}?task=${encodeURIComponent(key)}`,
    description: (task) => portableMarkdown(descriptions.get(task.id) ?? "", context),
    fields: [...(await orgFields(kanbanId)), ...readFields(doc)],
  };
}

/** The organisation's task fields for the export; none if they can't be read. */
async function orgFields(kanbanId: string): Promise<FieldDef[]> {
  try {
    const answer = await api.get("/api/kanbans/{kanbanId}/org-fields", { params: { path: { kanbanId } } });
    return answer.fields.map((f) => ({
      id: f.id,
      name: f.name,
      type: (FIELD_TYPES.includes(f.type as FieldType) ? f.type : "text") as FieldType,
      options: [...f.options],
      rank: "",
      scope: "org" as const,
    }));
  } catch {
    return [];
  }
}

/** Exports the kanban as it is now (including changes being made live): a download, or the print dialog for PDF. */
export async function exportKanban(
  format: KanbanExportFormat,
  options: { orgId: string; kanbanId: string; title: string; doc: Y.Doc; tree: DocTree; people: Map<string, string> },
): Promise<void> {
  const { exportFileName, printHtml } = await import("@pinmeld/docs/docExport");
  const data = await exportData(
    options.orgId,
    options.kanbanId,
    options.title,
    options.doc,
    options.tree,
    options.people,
  );
  const file = (ext: string) => exportFileName(options.title, ext);
  switch (format) {
    case "csv":
      return save(new Blob([kanbanCsv(data)], { type: "text/csv;charset=utf-8" }), file("csv"));
    case "markdown":
      return save(new Blob([kanbanMarkdown(data)], { type: "text/markdown;charset=utf-8" }), file("md"));
    case "json":
      return save(new Blob([kanbanJson(data)], { type: "application/json" }), file("json"));
    case "html":
      return save(new Blob([await kanbanHtml(data)], { type: "text/html;charset=utf-8" }), file("html"));
    case "pdf":
      return printHtml(options.title, await kanbanHtml(data));
    default:
      format satisfies never;
  }
}

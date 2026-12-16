import { describe, expect, it } from "vitest";
import { csvCell, type KanbanExportData, kanbanCsv, kanbanJson, kanbanMarkdown } from "../src/kanban/kanbanExport";
import type { Column, Task } from "../src/kanban/kanbanModel";

const columns: Column[] = [
  { id: "c1", name: "To do", category: "todo", rank: "a" },
  { id: "c2", name: "Shipped", category: "done", rank: "b", wip: 5 },
];
const task = (fields: Partial<Task> & Pick<Task, "id" | "key" | "title" | "column">): Task => ({
  description: null,
  rank: "a",
  type: "task",
  priority: "medium",
  assignees: [],
  tags: [],
  fields: {},
  ...fields,
});
const tasks = [
  task({
    id: "t1",
    key: "WEB-1",
    title: 'Fix the "pay" button, again',
    column: "c1",
    type: "bug",
    priority: "high",
    assignees: ["u1"],
    tags: ["mobile"],
    due: "2026-12-03",
    docId: "d1",
  }),
  task({ id: "t2", key: "WEB-2", title: "=HYPERLINK(evil)", column: "c1", parent: "t1" }),
  task({
    id: "t3",
    key: "WEB-3",
    title: "Launch",
    column: "c2",
    extKey: "JIRA-9",
    extUrl: "https://jira.example/JIRA-9",
  }),
];

const data: KanbanExportData = {
  title: "Web",
  columns,
  tasks,
  relations: [{ id: "r1", from: "t1", to: "t3", type: "blocks" }],
  person: (id) => (id === "u1" ? "Rosie" : "someone"),
  doc: (id) => (id === "d1" ? { title: "Spec", url: "https://ink.example/docs/d1" } : null),
  taskUrl: (key) => `https://ink.example/k?task=${key}`,
  description: (t) => (t.id === "t1" ? "Steps:\n\n1. Open checkout\n2. Tap pay" : ""),
};

describe("exporting kanbans", () => {
  it("quotes CSV cells and stops spreadsheets running formulas", () => {
    expect(csvCell("plain")).toBe("plain");
    expect(csvCell('say "hi", twice')).toBe('"say ""hi"", twice"');
    expect(csvCell("line\nbreak")).toBe('"line\nbreak"');
    expect(csvCell("=1+1")).toBe("'=1+1");
    expect(csvCell("-2")).toBe("'-2");
    expect(csvCell(undefined)).toBe("");
    expect(csvCell(3)).toBe("3");
  });

  it("writes a row per task in board order, for spreadsheets and Jira", () => {
    const csv = kanbanCsv(data);
    expect(csv.startsWith("﻿Key,Title,Status,Status category,Type,Priority,Assignees")).toBe(true);
    const rows = csv.slice(1).trimEnd().split("\r\n");
    expect(rows[1]).toBe(
      'WEB-1,"Fix the ""pay"" button, again",To do,To do,bug,high,Rosie,,mobile,,2026-12-03,,,blocks WEB-3,https://ink.example/docs/d1,,,,"Steps:\n\n1. Open checkout\n2. Tap pay"',
    );
    expect(rows[2]).toContain("'=HYPERLINK(evil)");
    expect(rows[2]).toContain(",WEB-1,"); // its parent
    expect(rows.at(-1)).toContain("Shipped,Done,task,medium,,,,,,,,is blocked by WEB-1,,https://jira.example/JIRA-9");
  });

  it("writes Markdown with a section per column and ticked done tasks", () => {
    const md = kanbanMarkdown(data);
    expect(md).toContain('# Web\n\n## To do (2)\n\n- [ ] **WEB-1** Fix the "pay" button, again\n');
    expect(md).toContain(
      "  bug · high priority · @Rosie · due 2026-12-03 · #mobile · blocks WEB-3 · doc: [Spec](https://ink.example/docs/d1)\n\n  Steps:\n\n  1. Open checkout",
    );
    expect(md).toContain("sub-task of WEB-1");
    expect(md).toContain(
      "## Shipped (1)\n\n- [x] **WEB-3** Launch\n  task · medium priority · is blocked by WEB-1 · Jira: [JIRA-9](https://jira.example/JIRA-9)",
    );
  });

  it("writes everything as JSON, with names and keys instead of ids", () => {
    const json = JSON.parse(kanbanJson(data));
    expect(json.columns).toEqual([
      { name: "To do", category: "todo", wipLimit: null },
      { name: "Shipped", category: "done", wipLimit: 5 },
    ]);
    expect(json.tasks[0]).toMatchObject({
      key: "WEB-1",
      status: "To do",
      assignees: ["Rosie"],
      doc: { title: "Spec" },
    });
    expect(json.tasks[1].parent).toBe("WEB-1");
    expect(json.links).toEqual([{ from: "WEB-1", type: "blocks", to: "WEB-3" }]);
  });
});

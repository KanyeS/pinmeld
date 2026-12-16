import { describe, expect, it } from "vitest";
import * as Y from "yjs";
import {
  addField,
  parseFieldValue,
  readFields,
  readSettings,
  readViews,
  removeField,
  removeView,
  saveView,
  setDocLinks,
  setFieldValue,
  showFieldValue,
} from "../src/kanban/kanbanFields";
import { filtersOf, NO_FILTERS, taskMatches } from "../src/kanban/kanbanFilters";
import { addColumn, addTask, readColumns, readTasks, replaceKanban } from "../src/kanban/kanbanModel";

function board() {
  const doc = new Y.Doc();
  const todo = addColumn(doc, "To do", "todo");
  const done = addColumn(doc, "Done", "done");
  return { doc, todo, done };
}

describe("custom task fields", () => {
  it("adds fields in order, keeps values per task, and removes a field with its values", () => {
    const { doc, todo } = board();
    const customer = addField(doc, { name: "Customer", type: "select", options: ["Acme", " Acme", "Globex", ""] });
    const points = addField(doc, { name: "Points", type: "number" });
    expect(readFields(doc).map((f) => f.name)).toEqual(["Customer", "Points"]);
    expect(readFields(doc)[0]!.options).toEqual(["Acme", "Globex"]);

    const task = addTask(doc, { key: "T-1", title: "One", column: todo });
    setFieldValue(doc, task, customer, "Acme");
    setFieldValue(doc, task, points, 3);
    expect(readTasks(doc).get(task)!.fields).toEqual({ [customer]: "Acme", [points]: 3 });

    removeField(doc, customer);
    expect(readFields(doc).map((f) => f.name)).toEqual(["Points"]);
    expect(readTasks(doc).get(task)!.fields).toEqual({ [points]: 3 });
    setFieldValue(doc, task, points, undefined);
    expect(readTasks(doc).get(task)!.fields).toEqual({});
  });

  it("reads typed-in values as the field keeps them", () => {
    const base = { options: ["A", "B"] };
    expect(parseFieldValue({ ...base, type: "number" }, "1,200.5")).toBe(1200.5);
    expect(parseFieldValue({ ...base, type: "number" }, "lots")).toBeUndefined();
    expect(parseFieldValue({ ...base, type: "select" }, "C")).toBeUndefined();
    expect(parseFieldValue({ ...base, type: "select" }, "B")).toBe("B");
    expect(parseFieldValue({ ...base, type: "date" }, "2026-12-31")).toBe("2026-12-31");
    expect(parseFieldValue({ ...base, type: "date" }, "31/12/2026")).toBeUndefined();
    expect(parseFieldValue({ ...base, type: "url" }, "example.com")).toBe("https://example.com");
    expect(parseFieldValue({ ...base, type: "checkbox" }, true)).toBe(true);
    expect(parseFieldValue({ ...base, type: "text" }, "  ")).toBeUndefined();
    const check = { id: "c", name: "Paid", type: "checkbox" as const, options: [], rank: "", scope: "kanban" as const };
    expect(showFieldValue(check, true)).toBe("Yes");
    expect(showFieldValue(check, undefined)).toBe("");
  });
});

describe("saved views and settings", () => {
  it("saves, updates and removes views everyone sees", () => {
    const { doc } = board();
    const id = saveView(doc, { name: "Mine", filters: { mine: true }, groupBy: "assignee", layout: "list" });
    expect(readViews(doc)).toMatchObject([
      { id, name: "Mine", groupBy: "assignee", layout: "list", filters: { mine: true } },
    ]);
    saveView(doc, {
      id,
      name: "Mine, open",
      filters: { mine: true, status: "open" },
      groupBy: "none",
      layout: "board",
    });
    expect(readViews(doc)).toHaveLength(1);
    expect(readViews(doc)[0]!.name).toBe("Mine, open");
    removeView(doc, id);
    expect(readViews(doc)).toEqual([]);
  });

  it("turns docs on tasks off and on, on by default", () => {
    const { doc } = board();
    expect(readSettings(doc).docLinks).toBe(true);
    setDocLinks(doc, false);
    expect(readSettings(doc).docLinks).toBe(false);
    setDocLinks(doc, true);
    expect(readSettings(doc).docLinks).toBe(true);
  });

  it("brings fields, views and settings back with an older version", () => {
    const { doc } = board();
    addField(doc, { name: "Team", type: "text" });
    setDocLinks(doc, false);
    const saved = new Y.Doc();
    Y.applyUpdate(saved, Y.encodeStateAsUpdate(doc));
    removeField(doc, readFields(doc)[0]!.id);
    setDocLinks(doc, true);
    replaceKanban(doc, saved);
    expect(readFields(doc).map((f) => f.name)).toEqual(["Team"]);
    expect(readSettings(doc).docLinks).toBe(false);
    expect(readColumns(doc)).toHaveLength(2);
  });
});

describe("filters", () => {
  const { doc, todo, done } = board();
  const team = addField(doc, { name: "Team", type: "select", options: ["Web", "Ops"] });
  const late = addTask(doc, { key: "T-1", title: "Late", column: todo, due: "2026-12-01", assignees: ["me"] });
  const soon = addTask(doc, { key: "T-2", title: "Soon", column: todo, due: "2026-12-20" });
  const finished = addTask(doc, { key: "T-3", title: "Finished", column: done });
  setFieldValue(doc, soon, team, "Web");
  const tasks = readTasks(doc);
  const columns = readColumns(doc);
  const shown = (f: Partial<typeof NO_FILTERS>) =>
    [...tasks.values()]
      .filter((t) => taskMatches(t, { ...NO_FILTERS, ...f }, "me", columns, "2026-12-16"))
      .map((t) => t.key)
      .sort();

  it("filters by due date, status, a field's value and mine", () => {
    expect(shown({})).toEqual(["T-1", "T-2", "T-3"]);
    expect(shown({ due: "overdue" })).toEqual(["T-1"]);
    expect(shown({ due: "week" })).toEqual(["T-2"]);
    expect(shown({ due: "none" })).toEqual(["T-3"]);
    expect(shown({ status: "done" })).toEqual(["T-3"]);
    expect(shown({ status: "open" })).toEqual(["T-1", "T-2"]);
    expect(shown({ field: team })).toEqual(["T-2"]);
    expect(shown({ field: team, fieldValue: "Ops" })).toEqual([]);
    expect(shown({ field: team, fieldValue: "-" })).toEqual(["T-1", "T-3"]);
    expect(shown({ mine: true })).toEqual(["T-1"]);
    expect(shown({ text: "web" })).toEqual(["T-2"]);
    expect([late, finished]).toHaveLength(2);
  });

  it("reads a saved view's filters, leaving out what it doesn't say", () => {
    expect(filtersOf({ mine: true, due: 3, assignees: "x" })).toEqual({ ...NO_FILTERS, mine: true });
  });
});

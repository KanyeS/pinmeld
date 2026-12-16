import { describe, expect, it } from "vitest";
import type { BoardExportData } from "../src/boards/boardExport";
import { boardFromJson, isBoardJson } from "../src/boards/boardImport";
import { boardJson } from "../src/boards/boardOutline";
import { type KanbanExportData, kanbanCsv, kanbanJson } from "../src/kanban/kanbanExport";
import { dateOf, kanbanFromCsv, kanbanFromJson, parseCsv, rekey } from "../src/kanban/kanbanImport";
import type { Column, Task } from "../src/kanban/kanbanModel";

const columns: Column[] = [
  { id: "c1", name: "Backlog", category: "todo", rank: "a" },
  { id: "c2", name: "Shipped", category: "done", rank: "b", wip: 4 },
];
const task = (f: Partial<Task> & Pick<Task, "id" | "key" | "title" | "column">): Task => ({
  description: null,
  rank: "a",
  type: "task",
  priority: "medium",
  assignees: [],
  tags: [],
  fields: {},
  ...f,
});
const exported: KanbanExportData = {
  title: "Web",
  columns,
  tasks: [
    task({
      id: "t1",
      key: "WEB-1",
      title: "Pay, again",
      column: "c1",
      type: "bug",
      priority: "high",
      assignees: ["u1"],
      tags: ["mobile"],
      due: "2026-12-03",
      estimate: 3,
    }),
    task({ id: "t2", key: "WEB-2", title: "=SUM(A1)", column: "c1", parent: "t1" }),
    task({ id: "t3", key: "WEB-3", title: "Launch", column: "c2" }),
  ],
  relations: [{ id: "r", from: "t1", to: "t3", type: "blocks" }],
  person: (id) => (id === "u1" ? "Rosie" : "someone"),
  doc: () => null,
  taskUrl: (k) => `https://ink.example/k?task=${k}`,
  description: (t) => (t.id === "t1" ? 'See WEB-3 and [[task:WEB-2]].\n\nSays "hi", twice' : ""),
};

describe("importing kanbans", () => {
  it("reads CSV: quotes, line breaks in cells, semicolons, a BOM", () => {
    expect(parseCsv('﻿a,b\r\n"x, y","line\nbreak"\r\n')).toEqual([
      ["a", "b"],
      ["x, y", "line\nbreak"],
    ]);
    expect(parseCsv('a;b\n1;"2;3"')).toEqual([
      ["a", "b"],
      ["1", "2;3"],
    ]);
  });

  it("round-trips our own CSV export", () => {
    const back = kanbanFromCsv(kanbanCsv(exported));
    expect(back.columns).toEqual([
      { name: "Backlog", category: "todo" },
      { name: "Shipped", category: "done" },
    ]);
    expect(back.tasks[0]).toMatchObject({
      key: "WEB-1",
      title: "Pay, again",
      status: "Backlog",
      type: "bug",
      priority: "high",
      assignees: ["Rosie"],
      tags: ["mobile"],
      due: "2026-12-03",
      estimate: 3,
      links: [{ type: "blocks", to: "WEB-3" }],
      description: 'See WEB-3 and [[task:WEB-2]].\n\nSays "hi", twice',
    });
    expect(back.tasks[1]).toMatchObject({ title: "=SUM(A1)", parent: "WEB-1" }); // the ' guard comes off again
  });

  it("round-trips our own JSON export, with WIP limits", () => {
    const back = kanbanFromJson(JSON.parse(kanbanJson(exported)));
    expect(back.columns).toEqual([
      { name: "Backlog", category: "todo", wip: undefined },
      { name: "Shipped", category: "done", wip: 4 },
    ]);
    expect(back.tasks.map((t) => [t.key, t.status, t.parent])).toEqual([
      ["WEB-1", "Backlog", undefined],
      ["WEB-2", "Backlog", "WEB-1"],
      ["WEB-3", "Shipped", undefined],
    ]);
    expect(back.tasks[0]!.links).toEqual([{ type: "blocks", to: "WEB-3" }]);
  });

  it("reads Jira's CSV: its names, repeated Labels columns, its dates and priorities", () => {
    const csv = [
      "Summary,Issue key,Issue Type,Status,Priority,Assignee,Labels,Labels,Due date,Description,Story Points",
      'Checkout broken,PAY-7,Bug,In Review,Highest,Rosie,mobile,"checkout flow",12/Dec/26 10:00 AM,"Steps:\n1. Pay",5',
      "Write docs,PAY-8,Story,Closed,Low,,,,,,",
      "Plan,PAY-9,Task,Open,Medium,,,,,,",
    ].join("\n");
    const k = kanbanFromCsv(csv);
    expect(k.columns).toEqual([
      { name: "Open", category: "todo" },
      { name: "In Review", category: "doing" },
      { name: "Closed", category: "done" },
    ]);
    expect(k.tasks[0]).toMatchObject({
      key: "PAY-7",
      type: "bug",
      priority: "highest",
      assignees: ["Rosie"],
      tags: ["mobile", "checkout-flow"],
      due: "2026-12-12",
      estimate: 5,
      description: "Steps:\n1. Pay",
    });
    expect(k.tasks[1]).toMatchObject({ type: "story", priority: "low", status: "Closed" });
  });

  it("reads Linear's and Trello's names too, and refuses a CSV without titles", () => {
    expect(kanbanFromCsv("ID,Title,Status,Priority\nENG-1,Fix it,Todo,Urgent").tasks[0]).toMatchObject({
      key: "ENG-1",
      priority: "highest",
    });
    expect(kanbanFromCsv("Card Name,List Name,Members\nIdea,Doing,Ann; Bob").tasks[0]).toMatchObject({
      status: "Doing",
      assignees: ["Ann", "Bob"],
    });
    expect(() => kanbanFromCsv("Foo,Bar\n1,2")).toThrow(/Title/);
  });

  it("reads dates and swaps old keys for new ones", () => {
    expect(dateOf("2026-12-03T10:00:00Z")).toBe("2026-12-03");
    expect(dateOf("3 Dec 2026")).toBe("2026-12-03");
    expect(dateOf("nonsense")).toBeUndefined();
    expect(
      rekey(
        "See WEB-3 and [[task:WEB-2]], not WEB-99.",
        new Map([
          ["WEB-3", "NEW-1"],
          ["WEB-2", "NEW-2"],
        ]),
      ),
    ).toBe("See NEW-1 and [[task:NEW-2]], not WEB-99.");
  });
});

describe("importing boards", () => {
  it("round-trips our own JSON export: cards, columns and drawn arrows", () => {
    const board: BoardExportData = {
      title: "Launch",
      items: [
        { id: "col", type: "column", x: 0, y: 0, w: 300, h: 400, title: "Ideas", body: "", color: "#f1f5f9" },
        {
          id: "n1",
          type: "note",
          x: 12,
          y: 56,
          w: 276,
          h: 100,
          column: "col",
          color: "#dcfce7",
          title: "",
          body: "Ship it",
        },
        {
          id: "d1",
          type: "doc",
          x: 400,
          y: 40,
          w: 280,
          h: 180,
          title: "Spec",
          body: "",
          url: "https://ink.example/orgs/o/docs/d",
        },
        {
          id: "i1",
          type: "image",
          x: 700,
          y: 40,
          w: 200,
          h: 150,
          title: "Mock",
          body: "",
          image: "data:image/png;base64,AA",
        },
      ],
      connections: [
        { from: "n1", to: "d1", label: "becomes", kind: "drawn" },
        { from: "d1", to: "n1", kind: "link" },
      ],
    };
    const json = JSON.parse(boardJson(board));
    expect(isBoardJson(json)).toBe(true);
    const back = boardFromJson(json);
    expect(back.cards.map((c) => [c.id, c.type, c.column])).toEqual([
      ["col", "column", undefined],
      ["n1", "note", "col"],
      ["d1", "doc", undefined],
      ["i1", "image", undefined],
    ]);
    expect(back.cards[1]).toMatchObject({ x: 12, y: 56, w: 276, h: 100, color: "#dcfce7", body: "Ship it" });
    // Link arrows are the board's own to draw.
    expect(back.arrows).toEqual([{ from: "n1", to: "d1", label: "becomes", color: undefined }]);
    expect(() => boardFromJson({ title: "x" })).toThrow(/isn't a board/);
  });
});

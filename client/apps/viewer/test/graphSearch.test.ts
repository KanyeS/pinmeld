import { describe, expect, it } from "vitest";
import type { Node } from "../src/components/graph/graphModel";
import { searchGraph, textHitsById } from "../src/components/graph/graphSearch";
import type { DocSearchResult } from "../src/lib/docsApi";

const node = (id: string, kind: Node["kind"], label: string, degree = 0) => ({ id, kind, label, degree });

const nodes = [
  node("d:1", "doc", "Release plan", 1),
  node("d:2", "doc", "Planning notes", 5),
  node("d:3", "doc", "Airplane log"),
  node("d:4", "doc", "Ops"),
  node("t:plan", "tag", "#plan"),
  node("c:9", "comment", "Plan the button"),
];

const ids = (query: string, text = new Map<string, string>()) => searchGraph(nodes, query, text).map((h) => h.node.id);

describe("graph search", () => {
  it("finds nothing for an empty query", () => {
    expect(searchGraph(nodes, "  ")).toEqual([]);
  });

  it("ranks titles starting with the query, then a word starting with it, then containing it", () => {
    // Starts with "plan": the doc first, then the comment (docs before comments).
    // A word starts with it: "Release plan", then the tag "#plan". Contains it: "Airplane log".
    expect(ids("Plan")).toEqual(["d:2", "c:9", "d:1", "t:plan", "d:3"]);
  });

  it("searches only tags after #", () => {
    expect(ids("#pla")).toEqual(["t:plan"]);
  });

  it("adds docs found only by their words, after the title matches, with their snippet", () => {
    const text = textHitsById([
      { id: "4", title: "Ops", folder: "", snippet: "the \u0002plan\u0003 for ops" },
      { id: "1", title: "Release plan", folder: "", snippet: "already found by title" },
      { id: "99", title: "Not on the graph", folder: "", snippet: "x" },
    ] as DocSearchResult[]);
    const hits = searchGraph(nodes, "plan", text);
    expect(hits.map((h) => h.node.id)).toEqual(["d:2", "c:9", "d:1", "t:plan", "d:3", "d:4"]);
    expect(hits.at(-1)?.snippet).toBe("the \u0002plan\u0003 for ops");
    expect(hits.find((h) => h.node.id === "d:1")?.snippet).toBeNull();
  });
});

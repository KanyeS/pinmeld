import { describe, expect, it } from "vitest";
import { buildGraph } from "../src/components/graph/graphModel";
import { BUILT_IN_LOOK, resolveDocLook, textOn } from "../src/lib/appearance";
import type { DocGraph } from "../src/lib/docsApi";

describe("docs look", () => {
  it("is the built-in look when nothing is set", () => {
    expect(resolveDocLook(null, undefined)).toEqual(BUILT_IN_LOOK);
  });

  it("takes each thing from the organisation, then the server, then the built-in look", () => {
    const org = { icons: { doc: "book-open" }, colors: { tag: "#00ff00" } };
    const site = { palette: ["#111111"], icons: { doc: "file", board: "map" }, colors: { doc: "#222222" } };
    const look = resolveDocLook(org, site);
    expect(look.palette).toEqual(["#111111"]);
    expect(look.icons.doc).toBe("book-open");
    expect(look.icons.board).toBe("map");
    expect(look.icons.kanban).toBe(BUILT_IN_LOOK.icons.kanban);
    expect(look.colors).toMatchObject({ doc: "#222222", tag: "#00ff00", comment: null });
  });

  it("treats an empty palette as none", () => {
    expect(resolveDocLook({ palette: [] }).palette).toEqual(BUILT_IN_LOOK.palette);
  });

  it("picks white or near-black text for the accent", () => {
    expect(textOn("#6d28d9")).toBe("#ffffff");
    expect(textOn("#facc15")).toBe("#111111");
  });

  it("gives graph nodes their kind's default icon and colour unless they chose their own", () => {
    const graph = {
      nodes: [
        { id: "d:1", kind: "doc", label: "Plan", docId: "1" },
        { id: "d:2", kind: "doc", label: "Map", docId: "2", board: true },
        { id: "d:3", kind: "doc", label: "Roadmap", docId: "3", kanban: true, icon: "rocket", color: "#123456" },
      ],
      edges: [],
    } as unknown as DocGraph;
    const look = resolveDocLook({ icons: { doc: "book-open", board: "map" }, colors: { board: "#0891b2" } });
    const { nodes } = buildGraph(
      "o",
      graph,
      { docs: [], tags: [] },
      { showComments: true, showTags: false, onlyTags: new Set() },
      look,
    );
    expect(nodes.map((n) => [n.icon, n.color])).toEqual([
      ["book-open", null],
      ["map", "#0891b2"],
      ["rocket", "#123456"],
    ]);
  });
});

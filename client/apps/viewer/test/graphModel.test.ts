import { describe, expect, it } from "vitest";
import {
  activityOf,
  badgeText,
  buildGraph,
  centreOn,
  FOCUS_ZOOM,
  footprint,
  forceRoom,
  heatOf,
  hottest,
  inRange,
  LABEL_PX,
  labelVisible,
  layoutForces,
  MAX_ZOOM,
  MIN_ZOOM,
  matches,
  NODE_SIZE,
  type Node,
  neighboursOf,
  nodeAt,
  placeLabels,
  radius,
  SPACING,
  separation,
  shortLabel,
  toWorld,
  zoomView,
} from "../src/components/graph/graphModel";
import type { DocGraph, DocTree } from "../src/lib/docsApi";

const graph = {
  nodes: [
    { id: "d:1", kind: "doc", label: "Plan", docId: "1" },
    { id: "d:2", kind: "doc", label: "Notes", docId: "2" },
    { id: "d:3", kind: "doc", label: "Ops", docId: "3" },
    { id: "c:9", kind: "comment", label: "Fix the button", annotationId: "9" },
  ],
  edges: [
    { source: "d:1", target: "d:2" },
    { source: "c:9", target: "d:1" },
  ],
} as unknown as DocGraph;

const tree = {
  docs: [
    { id: "1", tags: ["web"] },
    { id: "2", tags: [] },
    { id: "3", tags: ["ops"] },
  ],
  tags: [{ tag: "web", count: 1, icon: "globe", color: "#00f" }],
} as unknown as DocTree;

const all = { showComments: true, showTags: false, onlyTags: new Set<string>() };

describe("building the graph", () => {
  it("has every doc and comment, with links and how linked each is", () => {
    const { nodes, edges } = buildGraph("o1", graph, tree, all);
    expect(nodes.map((n) => n.id)).toEqual(["d:1", "d:2", "d:3", "c:9"]);
    expect(edges).toHaveLength(2);
    expect(nodes.find((n) => n.id === "d:1")).toMatchObject({ degree: 2, href: "/orgs/o1/docs/1" });
    expect(nodes.find((n) => n.id === "c:9")).toMatchObject({ degree: 1, href: "/comments/9" });
  });

  it("can leave out comments", () => {
    const { nodes, edges } = buildGraph("o1", graph, tree, { ...all, showComments: false });
    expect(nodes.map((n) => n.id)).toEqual(["d:1", "d:2", "d:3"]);
    expect(edges).toEqual([{ source: "d:1", target: "d:2" }]);
  });

  it("narrows to docs with chosen tags, and the comments linked to them", () => {
    const { nodes } = buildGraph("o1", graph, tree, { ...all, onlyTags: new Set(["web"]) });
    expect(nodes.map((n) => n.id)).toEqual(["d:1", "c:9"]);
  });

  it("adds tags as nodes, in their own style, linked to their docs", () => {
    const { nodes, edges } = buildGraph("o1", graph, tree, { ...all, showTags: true });
    expect(nodes.find((n) => n.id === "t:web")).toMatchObject({
      kind: "tag",
      label: "#web",
      icon: "globe",
      color: "#00f",
    });
    expect(edges).toContainEqual({ source: "d:1", target: "t:web" });
    expect(edges).toContainEqual({ source: "d:3", target: "t:ops" });
  });

  it("lists each node's neighbours, itself included", () => {
    const { nodes, edges } = buildGraph("o1", graph, tree, all);
    const neighbours = neighboursOf(nodes, edges);
    expect([...(neighbours.get("d:1") ?? [])].sort()).toEqual(["c:9", "d:1", "d:2"]);
    expect([...(neighbours.get("d:3") ?? [])]).toEqual(["d:3"]);
  });
});

describe("drawing decisions", () => {
  const node = (overrides: Partial<Node> = {}): Node => ({
    id: "d:1",
    kind: "doc",
    label: "Plan",
    href: null,
    degree: 0,
    icon: "file",
    color: null,
    ...overrides,
  });

  it("sizes docs by how linked they are", () => {
    expect(radius(node({ degree: 0 }))).toBe(10);
    expect(radius(node({ degree: 4 }))).toBeCloseTo(14.8);
    expect(radius(node({ kind: "tag" }))).toBe(9);
    expect(radius(node({ kind: "comment" }))).toBe(8);
  });

  it("scales every node with the Node size slider, and the room it takes and where it's hit with it", () => {
    expect(radius(node({ degree: 4, size: 2 }))).toBeCloseTo(29.6);
    expect(radius(node({ kind: "tag", size: 0.5 }))).toBe(4.5);
    const big = node({ kind: "comment", size: 2, x: 0, y: 0 });
    expect(footprint(big)).toEqual({ left: -16, top: -16, right: 16, bottom: 16 });
    expect(nodeAt([big], { x: 15, y: 0 }, 1)).toBe(big);
    expect(nodeAt([{ ...big, size: 1 }], { x: 15, y: 0 }, 1)).toBeNull();
  });

  it("keeps a stored slider value in the slider's range", () => {
    expect(inRange(NODE_SIZE, "1.6")).toBe(1.6);
    expect(inRange(NODE_SIZE, "9")).toBe(NODE_SIZE.max);
    expect(inRange(SPACING, "0")).toBe(SPACING.min);
    expect(inRange(NODE_SIZE, null)).toBe(NODE_SIZE.default);
    expect(inRange(SPACING, "")).toBe(SPACING.default);
    expect(inRange(SPACING, "far")).toBe(SPACING.default);
  });

  it("lengthens links and strengthens the push between nodes with Spacing", () => {
    expect(layoutForces(1)).toEqual({ linkDistance: 70, charge: -140 });
    expect(layoutForces(2)).toEqual({ linkDistance: 140, charge: -280 });
  });

  it("shortens long labels", () => {
    expect(shortLabel("short")).toBe("short");
    expect(shortLabel("x".repeat(41))).toBe(`${"x".repeat(40)}…`);
  });

  it("lights the nodes the search found, and every node with no search", () => {
    expect(matches(node(), new Set(["d:1"]))).toBe(true);
    expect(matches(node(), new Set(["d:2"]))).toBe(false);
    expect(matches(node(), new Set())).toBe(false);
    expect(matches(node(), null)).toBe(true);
  });

  it("shows labels for the hovered node, its neighbours, zoomed in, or matching", () => {
    const base = { hovered: false, focus: null, zoom: 0.5, highlight: null };
    expect(labelVisible(node(), base)).toBe(false);
    expect(labelVisible(node(), { ...base, hovered: true })).toBe(true);
    expect(labelVisible(node(), { ...base, focus: new Set(["d:1"]) })).toBe(true);
    expect(labelVisible(node(), { ...base, focus: new Set(["d:2"]), zoom: 2 })).toBe(false);
    expect(labelVisible(node(), { ...base, zoom: 1 })).toBe(true);
    expect(labelVisible(node(), { ...base, highlight: new Set(["d:1"]) })).toBe(true);
    expect(labelVisible(node({ kind: "comment" }), { ...base, zoom: 2 })).toBe(false);
  });

  it("shows titles at every zoom with Always show titles, still never comments' and still only the hovered node's neighbours", () => {
    const base = { hovered: false, focus: null, zoom: 0.5, highlight: null };
    expect(labelVisible(node(), { ...base, zoom: 0.2, allTitles: true })).toBe(true);
    expect(labelVisible(node({ kind: "comment" }), { ...base, zoom: 0.2, allTitles: true })).toBe(false);
    expect(labelVisible(node(), { ...base, focus: new Set(["d:2"]), allTitles: true })).toBe(false);
  });
});

describe("pointer and zoom", () => {
  it("converts screen points to the world", () => {
    expect(toWorld({ x: 100, y: 50, k: 2 }, { x: 300, y: 250 })).toEqual({ x: 100, y: 100 });
  });

  it("finds the nearest node under the pointer", () => {
    const nodes = [
      { id: "a", kind: "doc", degree: 0, x: 0, y: 0 },
      { id: "b", kind: "doc", degree: 0, x: 15, y: 0 },
    ] as Node[];
    expect(nodeAt(nodes, { x: 9, y: 0 }, 1)?.id).toBe("b");
    expect(nodeAt(nodes, { x: 2, y: 0 }, 1)?.id).toBe("a");
    expect(nodeAt(nodes, { x: 100, y: 100 }, 1)).toBeNull();
  });

  it("zooms about the pointer, within limits", () => {
    const view = { x: 0, y: 0, k: 1 };
    const zoomed = zoomView(view, { x: 100, y: 100 }, -100);
    expect(zoomed.k).toBeGreaterThan(1);
    // The world point under the pointer stays under it.
    expect(toWorld(zoomed, { x: 100, y: 100 }).x).toBeCloseTo(100);
    expect(zoomView(view, { x: 0, y: 0 }, -1e6).k).toBe(MAX_ZOOM);
    expect(zoomView(view, { x: 0, y: 0 }, 1e6).k).toBe(MIN_ZOOM);
  });

  it("centres a chosen node, zooming in but never out", () => {
    const size = { width: 800, height: 600 };
    const near = centreOn({ x: 0, y: 0, k: 0.5 }, { x: 10, y: 20 }, size);
    expect(near.k).toBe(FOCUS_ZOOM);
    expect(near.x + 10 * near.k).toBeCloseTo(400);
    expect(near.y + 20 * near.k).toBeCloseTo(300);
    expect(centreOn({ x: 0, y: 0, k: 3 }, { x: 0, y: 0 }, size).k).toBe(3);
  });
});

describe("placeLabels", () => {
  const label = (id: string, x: number, y: number, extra: object = {}) => ({
    id,
    x,
    y,
    r: 10,
    width: 60,
    height: 14,
    gap: 3,
    roomScale: 0.5,
    ...extra,
  });
  const node = (id: string, x: number, y: number) => ({ id, x, y, r: 10 });

  it("places labels that have room full size, below their nodes", () => {
    const placed = placeLabels([label("a", 0, 0), label("b", 200, 0)], [node("a", 0, 0), node("b", 200, 0)]);
    expect(placed.map((p) => p.id)).toEqual(["a", "b"]);
    expect(placed[0]).toMatchObject({ left: -30, top: 13, width: 60, height: 14, scale: 1 });
  });

  it("never hides a crowded label: it shrinks into the room the layout keeps", () => {
    const placed = placeLabels([label("a", 0, 0), label("b", 40, 0)], [node("a", 0, 0), node("b", 40, 0)]);
    expect(placed.map((p) => [p.id, p.scale])).toEqual([
      ["a", 1],
      ["b", 0.5],
    ]);
    expect(placed[1]).toMatchObject({ left: 25, top: 11.5, width: 30, height: 7 });
  });

  it("draws full size from the zoom the layout keeps room for", () => {
    const placed = placeLabels([label("a", 0, 0, { roomScale: 1 })], [node("a", 0, 0), node("c", 20, 22)]);
    expect(placed[0]?.scale).toBe(1);
  });

  it("always draws the hovered node's label full size, and others keep clear of it", () => {
    const placed = placeLabels(
      [label("a", 0, 0, { always: true }), label("b", 40, 0)],
      [node("a", 0, 0), node("b", 40, 0), node("c", 20, 22)],
    );
    expect(placed.map((p) => [p.id, p.scale])).toEqual([
      ["a", 1],
      ["b", 0.5],
    ]);
  });
});

describe("layout room for titles", () => {
  const doc = (id: string, x: number, y: number, labelWidth = 90): Node =>
    ({ id, kind: "doc", label: id, href: null, degree: 0, icon: "", color: null, labelWidth, x, y }) as Node;

  it("a doc's footprint holds its title below it; a comment's is just its circle", () => {
    const r = radius({ kind: "doc", degree: 0 });
    const box = footprint(doc("a", 0, 0, 90));
    expect(box.left).toBeCloseTo(-50);
    expect(box.right).toBeCloseTo(50);
    expect(box.top).toBe(-r);
    expect(box.bottom).toBeGreaterThan(r + LABEL_PX);
    expect(footprint({ kind: "comment", degree: 0, labelWidth: 0, x: 0, y: 0 })).toEqual({
      left: -8,
      top: -8,
      right: 8,
      bottom: 8,
    });
  });

  it("separates overlapping boxes the shorter way, away from each other", () => {
    const a = { left: 0, top: 0, right: 100, bottom: 30 };
    expect(separation(a, { left: 90, top: 0, right: 190, bottom: 30 }, 0)).toEqual({ x: 10, y: 0 });
    expect(separation(a, { left: 0, top: 25, right: 100, bottom: 55 }, 0)).toEqual({ x: 0, y: 5 });
    expect(separation(a, { left: 200, top: 0, right: 300, bottom: 30 }, 0)).toBeNull();
  });

  it("pushes docs apart until their titles have room", () => {
    const nodes = [doc("a", 0, 0), doc("b", 30, 5), doc("c", -20, 10)];
    const room = forceRoom();
    room.initialize(nodes);
    for (let i = 0; i < 100; i++) {
      for (const n of nodes) n.vx = n.vy = 0;
      room();
      for (const n of nodes) {
        n.x = (n.x ?? 0) + (n.vx ?? 0);
        n.y = (n.y ?? 0) + (n.vy ?? 0);
      }
    }
    nodes.forEach((a, i) => {
      for (const b of nodes.slice(i + 1)) expect(separation(footprint(a), footprint(b), 0)).toBeNull();
    });
  });
});

describe("activity", () => {
  const busy = {
    nodes: [
      { id: "d:1", kind: "doc", label: "Plan", docId: "1", views: 4, edits: 2 },
      { id: "d:2", kind: "doc", label: "Notes", docId: "2", views: 3 },
      { id: "d:3", kind: "doc", label: "Ops", docId: "3", views: 0, edits: 0 },
      { id: "d:4", kind: "doc", label: "Alpha", docId: "4", views: 3 },
      { id: "c:9", kind: "comment", label: "Fix the button", annotationId: "9" },
    ],
    edges: [],
  } as unknown as DocGraph;
  const options = { showComments: true, showTags: false, onlyTags: new Set<string>() };
  const nodes = buildGraph("org", busy, { docs: [] }, options).nodes;

  it("carries each doc's views and edits this week, and counts them together", () => {
    const plan = nodes.find((n) => n.id === "d:1")!;
    expect([plan.views, plan.edits, activityOf(plan)]).toEqual([4, 2, 6]);
    expect(activityOf(nodes.find((n) => n.id === "c:9")!)).toBe(0);
  });

  it("lists the busiest docs first, ties by title, leaving out docs with none", () => {
    expect(hottest(nodes, 5).map((n) => n.label)).toEqual(["Plan", "Alpha", "Notes"]);
    expect(hottest(nodes, 1).map((n) => n.label)).toEqual(["Plan"]);
  });

  it("rates heat against the busiest, and keeps badges short", () => {
    expect(heatOf({ views: 3 }, 6)).toBe(0.5);
    expect(heatOf({ views: 3 }, 0)).toBe(0);
    expect([badgeText(7), badgeText(99), badgeText(100)]).toEqual(["7", "99", "99+"]);
  });
});

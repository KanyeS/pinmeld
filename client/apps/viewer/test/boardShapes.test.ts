import { describe, expect, it } from "vitest";
import * as Y from "yjs";
import { boardFromExcalidraw, boardFromJson } from "../src/boards/boardImport";
import { addArrow, addCard, addShape, cardsOf, readArrows, readCards, replaceBoard } from "../src/boards/boardModel";
import { boardMarkdown } from "../src/boards/boardOutline";
import { summaryMarkdown } from "../src/boards/boardSummary";
import { type BoardItem, boardSvg, type Measure } from "../src/boards/boardSvg";
import type { ShapeCard } from "../src/boards/boardTypes";
import {
  align,
  copyCards,
  distribute,
  duplicate,
  group,
  layer,
  pasteClip,
  restack,
  setLocked,
  ungroup,
  withGroups,
} from "../src/boards/shapes/arrange";
import { toClipboardText, toExcalidraw } from "../src/boards/shapes/excalidraw";
import { fromClipboardText, fromExcalidraw } from "../src/boards/shapes/fromExcalidraw";
import { drawShape, pathsSvg } from "../src/boards/shapes/shapeDraw";
import {
  constrain,
  DEFAULT_STYLE,
  fitPoints,
  hitShape,
  readStyle,
  scalePoints,
  segmentHitsShape,
  shapeMap,
  styleFor,
  thinPoints,
} from "../src/boards/shapes/shapeModel";

const measure: Measure = (text) => text.length * 7;
const shapes = (doc: Y.Doc) => readCards(doc).filter((c): c is ShapeCard => c.type === "shape");

describe("drawings on a board", () => {
  it("stores a shape with only the style that differs from the defaults, and reads it back", () => {
    const doc = new Y.Doc();
    const id = addShape(doc, {
      kind: "rectangle",
      box: { x: 10.4, y: 20, w: 100, h: 50 },
      text: "Login",
      style: { ...DEFAULT_STYLE, fill: "#a5d8ff", strokeStyle: "dashed" },
      seed: 42,
    });
    const map = cardsOf(doc).get(id)!;
    expect([...map.keys()].sort()).toEqual([
      "fill",
      "h",
      "kind",
      "seed",
      "strokeStyle",
      "text",
      "type",
      "w",
      "x",
      "y",
      "z",
    ]);
    const [shape] = shapes(doc);
    expect(shape).toMatchObject({
      kind: "rectangle",
      x: 10,
      y: 20,
      w: 100,
      h: 50,
      fill: "#a5d8ff",
      strokeStyle: "dashed",
      seed: 42,
    });
    expect(shape!.text?.toString()).toBe("Login");
    expect(shape!.roughness).toBe(1);
  });

  it("leaves out shapes it can't draw: unknown kinds, and lines without points", () => {
    const doc = new Y.Doc();
    const odd = new Y.Map<unknown>();
    odd.set("type", "shape");
    odd.set("kind", "star");
    cardsOf(doc).set("a", odd);
    const pointless = shapeMap({ kind: "line", box: { x: 0, y: 0, w: 10, h: 10 } });
    cardsOf(doc).set("b", pointless);
    expect(readCards(doc)).toEqual([]);
  });

  it("puts a drawing's words in the board's summary, so search finds them", () => {
    const doc = new Y.Doc();
    addShape(doc, { kind: "text", box: { x: 0, y: 0, w: 100, h: 20 }, text: "Checkout flow" });
    addShape(doc, { kind: "draw", box: { x: 0, y: 50, w: 10, h: 10 }, points: [0, 0, 5, 5] });
    expect(summaryMarkdown(doc, new Map())).toBe("Checkout flow");
  });

  it("keeps drawings when a board is put back to a saved version", () => {
    const saved = new Y.Doc();
    addShape(saved, {
      kind: "arrow",
      box: { x: 0, y: 0, w: 50, h: 10 },
      points: [0, 0, 50, 10],
      style: { endHead: "triangle" },
    });
    const doc = new Y.Doc();
    replaceBoard(doc, saved);
    expect(shapes(doc)[0]).toMatchObject({ kind: "arrow", points: [0, 0, 50, 10], endHead: "triangle" });
  });

  it("reads anything out of range as the default style", () => {
    const style = readStyle((key) => ({ roughness: 9, opacity: -5, fillStyle: "zigzag", font: "Comic" })[key]);
    expect(style).toMatchObject({ roughness: 2, opacity: 0, fillStyle: "hachure", font: "sans" });
  });

  it("gives new shapes the style picked last, without the parts that don't apply", () => {
    const picked = { ...DEFAULT_STYLE, fill: "#ffc9c9", endHead: "dot" as const };
    expect(styleFor("rectangle", picked)).toHaveProperty("fill", "#ffc9c9");
    expect(styleFor("rectangle", picked)).not.toHaveProperty("endHead");
    expect(styleFor("arrow", picked)).not.toHaveProperty("fill");
    expect(styleFor("arrow", picked)).toHaveProperty("endHead", "dot");
    expect(styleFor("draw", picked)).not.toHaveProperty("fill");
  });
});

describe("shape geometry", () => {
  it("fits points into a box and stores them relative to its corner", () => {
    const { box, points } = fitPoints([
      { x: 100, y: 50 },
      { x: 140.26, y: 80 },
    ]);
    expect(box).toEqual({ x: 100, y: 50, w: 41, h: 30 });
    expect(points).toEqual([0, 0, 40.3, 30]);
  });

  it("scales points with the box they're drawn in", () => {
    expect(scalePoints([0, 0, 10, 20], { w: 10, h: 20 }, { w: 20, h: 10 })).toEqual([0, 0, 20, 10]);
  });

  it("drops pen points too close together, keeping the last", () => {
    const pts = thinPoints([
      { x: 0, y: 0 },
      { x: 0.5, y: 0 },
      { x: 3, y: 0 },
      { x: 3.2, y: 0 },
    ]);
    expect(pts).toEqual([
      { x: 0, y: 0 },
      { x: 3, y: 0 },
      { x: 3.2, y: 0 },
    ]);
  });

  it("with Shift, makes boxes square and turns lines in 15° steps", () => {
    expect(constrain({ x: 0, y: 0 }, { x: 30, y: -10 }, "rectangle")).toEqual({ x: 30, y: -30 });
    const end = constrain({ x: 0, y: 0 }, { x: 100, y: 4 }, "line");
    expect(end.y).toBeCloseTo(0);
    expect(end.x).toBeCloseTo(Math.hypot(100, 4));
  });

  it("hits an empty rectangle only on its edge, a filled one inside too", () => {
    const empty = { kind: "rectangle" as const, x: 0, y: 0, w: 100, h: 100, fill: "transparent" };
    expect(hitShape(empty, { x: 50, y: 50 }, 4)).toBe(false);
    expect(hitShape(empty, { x: 2, y: 50 }, 4)).toBe(true);
    expect(hitShape({ ...empty, fill: "#fff" }, { x: 50, y: 50 }, 4)).toBe(true);
    expect(hitShape({ ...empty, kind: "ellipse", fill: "#fff" }, { x: 2, y: 2 }, 1)).toBe(false);
  });

  it("finds the eraser's path crossing a line", () => {
    const line = { kind: "line" as const, x: 0, y: 0, w: 100, h: 1, points: [0, 0, 100, 0], fill: "transparent" };
    expect(segmentHitsShape(line, { x: 50, y: -40 }, { x: 50, y: 40 }, 3)).toBe(true);
    expect(segmentHitsShape(line, { x: 150, y: -40 }, { x: 150, y: 40 }, 3)).toBe(false);
  });
});

describe("drawing shapes", () => {
  const base = { ...DEFAULT_STYLE, seed: 5 };

  it("draws the same wobble for the same seed", () => {
    const a = drawShape({ ...base, kind: "rectangle" }, 100, 60, "#000");
    const b = drawShape({ ...base, kind: "rectangle" }, 100, 60, "#000");
    expect(a.paths.map((p) => p.d)).toEqual(b.paths.map((p) => p.d));
    expect(a.paths.length).toBeGreaterThan(0);
  });

  it("draws fills under the line, in the fill colour", () => {
    const drawn = drawShape({ ...base, kind: "ellipse", fill: "#a5d8ff", fillStyle: "solid" }, 100, 60, "#000");
    expect(drawn.paths[0]).toMatchObject({ paint: "fill", color: "#a5d8ff" });
    expect(drawn.paths.at(-1)).toMatchObject({ paint: "stroke", color: "#000" });
    expect(drawn.hitInside).toBe(true);
  });

  it("dashes a dashed line, and gives an arrow its heads", () => {
    const arrow = drawShape(
      { ...base, kind: "arrow", strokeStyle: "dashed", points: [0, 0, 100, 0], startHead: "dot", endHead: "triangle" },
      100,
      1,
      "#000",
    );
    expect(arrow.paths[0]!.dash).toBeTruthy();
    expect(arrow.paths.filter((p) => p.paint === "fill").length).toBeGreaterThan(0);
  });

  it("draws a pen stroke as one filled outline", () => {
    const pen = drawShape({ ...base, kind: "draw", points: [0, 0, 10, 10, 20, 5] }, 20, 10, "#e03131");
    expect(pen.paths).toHaveLength(1);
    expect(pen.paths[0]).toMatchObject({ paint: "fill", color: "#e03131" });
    expect(pen.paths[0]!.d).toMatch(/^M .* Z$/);
  });

  it("writes SVG with opacity", () => {
    const svg = pathsSvg([{ d: "M 0 0 L 1 1", paint: "stroke", color: "#000", width: 2 }], 50);
    expect(svg).toBe(
      '<g opacity="0.5"><path d="M 0 0 L 1 1" fill="none" stroke="#000" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/></g>',
    );
  });
});

describe("arranging", () => {
  const board = () => {
    const doc = new Y.Doc();
    const a = addShape(doc, { kind: "rectangle", box: { x: 0, y: 0, w: 50, h: 50 } });
    const b = addShape(doc, { kind: "ellipse", box: { x: 100, y: 30, w: 50, h: 50 } });
    const c = addCard(doc, { x: 300, y: 90 }, { type: "note", text: "hi" });
    return { doc, a, b, c };
  };

  it("groups and ungroups, and picks a whole group from one of it", () => {
    const { doc, a, b, c } = board();
    group(doc, [a, b]);
    expect([...withGroups(readCards(doc), [a])].sort()).toEqual([a, b].sort());
    const outer = group(doc, [a, b, c])!;
    expect(readCards(doc).find((x) => x.id === a)!.groups).toHaveLength(2);
    expect(
      readCards(doc)
        .find((x) => x.id === a)!
        .groups!.at(-1),
    ).toBe(outer);
    ungroup(doc, [c]);
    // The outer group is gone; the inner one stays.
    expect([...withGroups(readCards(doc), [a])].sort()).toEqual([a, b].sort());
    expect(readCards(doc).find((x) => x.id === c)!.groups).toBeUndefined();
  });

  it("aligns left edges and spaces out evenly, moving groups as one", () => {
    const { doc, a, b, c } = board();
    align(
      doc,
      [
        { id: a, x: 0, y: 0, w: 50, h: 50 },
        { id: b, x: 100, y: 30, w: 50, h: 50 },
      ],
      "left",
    );
    expect(readCards(doc).find((x) => x.id === b)!.x).toBe(0);
    const d = addShape(doc, { kind: "rectangle", box: { x: 60, y: 0, w: 10, h: 10 } });
    distribute(
      doc,
      [
        { id: a, x: 0, y: 0, w: 50, h: 10 },
        { id: d, x: 60, y: 0, w: 10, h: 10 },
        { id: c, x: 300, y: 0, w: 50, h: 10 },
      ],
      "x",
    );
    // 350 wide, 110 used: gaps of 120. The middle one goes to 50 + 120.
    expect(readCards(doc).find((x) => x.id === d)!.x).toBe(170);
  });

  it("doesn't move locked cards", () => {
    const { doc, a, b } = board();
    setLocked(doc, [b], true);
    align(
      doc,
      [
        { id: a, x: 0, y: 0, w: 50, h: 50 },
        { id: b, x: 100, y: 30, w: 50, h: 50 },
      ],
      "left",
    );
    expect(readCards(doc).find((x) => x.id === b)).toMatchObject({ x: 100, locked: true });
  });

  it("moves cards forward and back in the stacking order", () => {
    expect(restack(["a", "b", "c", "d"], new Set(["b"]), "forward")).toEqual(["a", "c", "b", "d"]);
    expect(restack(["a", "b", "c", "d"], new Set(["c"]), "backward")).toEqual(["a", "c", "b", "d"]);
    expect(restack(["a", "b", "c", "d"], new Set(["a", "c"]), "front")).toEqual(["b", "d", "a", "c"]);
    expect(restack(["a", "b", "c", "d"], new Set(["d"]), "back")).toEqual(["d", "a", "b", "c"]);
    const { doc, a } = board();
    layer(doc, [a], "front");
    const top = readCards(doc).at(-1);
    expect(top?.id).toBe(a);
  });

  it("duplicates cards and the arrows between them, as new cards in new groups", () => {
    const { doc, a, b } = board();
    const g = group(doc, [a, b]);
    addArrow(doc, a, b);
    const copies = duplicate(doc, [a, b]);
    expect(copies).toHaveLength(2);
    const made = readCards(doc).filter((c) => copies.includes(c.id));
    expect(made.map((c) => c.x).sort((x, y) => x - y)).toEqual([16, 116]);
    expect(made.every((c) => c.groups?.[0] && c.groups[0] !== g)).toBe(true);
    expect(readArrows(doc)).toHaveLength(2);
  });

  it("pastes a copy with its text, at a place", () => {
    const { doc, c } = board();
    const other = new Y.Doc();
    const [id] = pasteClip(other, copyCards(doc, [c]), { at: { x: 5, y: 6 } });
    const note = readCards(other).find((x) => x.id === id);
    expect(note).toMatchObject({ type: "note", x: 5, y: 6 });
    expect(note?.type === "note" && note.text.toString()).toBe("hi");
  });
});

describe("Excalidraw", () => {
  const items: BoardItem[] = [
    {
      id: "r",
      type: "shape",
      x: 0,
      y: 0,
      w: 120,
      h: 60,
      title: "",
      body: "Start",
      groups: ["g1"],
      shape: { ...DEFAULT_STYLE, kind: "rectangle", seed: 3, fill: "#a5d8ff", fillStyle: "cross-hatch" },
    },
    {
      id: "p",
      type: "shape",
      x: 200,
      y: 10,
      w: 30,
      h: 20,
      title: "",
      body: "",
      shape: { ...DEFAULT_STYLE, kind: "draw", seed: 4, points: [0, 0, 30, 20], stroke: "#e03131", strokeWidth: 4 },
    },
    { id: "n", type: "note", x: 300, y: 0, w: 200, h: 100, color: "#dcfce7", title: "", body: "A note" },
    { id: "col", type: "column", x: 600, y: 0, w: 300, h: 400, title: "Ideas", body: "" },
    {
      id: "d",
      type: "doc",
      x: 612,
      y: 56,
      w: 276,
      h: 100,
      column: "col",
      title: "Spec",
      body: "",
      url: "https://x/docs/1",
    },
  ];

  it("writes drawings as the same elements with the same style", () => {
    const { elements } = toExcalidraw(items, [{ from: "r", to: "n", kind: "drawn", label: "next" }]);
    const rect = elements.find((e) => e.id === "r")!;
    expect(rect).toMatchObject({
      type: "rectangle",
      backgroundColor: "#a5d8ff",
      fillStyle: "cross-hatch",
      strokeWidth: 2,
      roughness: 1,
      groupIds: ["g1"],
      roundness: { type: 3 },
      seed: 3,
    });
    const label = elements.find((e) => e.containerId === "r")!;
    expect(label).toMatchObject({ type: "text", text: "Start", fontFamily: 2 });
    expect(rect.boundElements).toContainEqual({ type: "text", id: label.id });
    expect(elements.find((e) => e.id === "p")).toMatchObject({
      type: "freedraw",
      strokeColor: "#e03131",
      points: [
        [0, 0],
        [30, 20],
      ],
    });
    expect(elements.find((e) => e.id === "col")).toMatchObject({ type: "frame", name: "Ideas" });
    expect(elements.find((e) => e.id === "d")).toMatchObject({
      type: "rectangle",
      frameId: "col",
      link: "https://x/docs/1",
    });
    const arrow = elements.find((e) => e.type === "arrow")!;
    expect(arrow.startBinding?.elementId).toBe("r");
    expect(arrow.endBinding?.elementId).toBe("n");
    expect(elements.find((e) => e.containerId === arrow.id)?.text).toBe("next");
  });

  it("reads Excalidraw's elements back as drawings, and its bound arrows as the board's arrows", () => {
    const { elements, files } = toExcalidraw(items.slice(0, 3), [{ from: "r", to: "p", kind: "drawn" }]);
    const clip = fromExcalidraw(elements, files);
    const rect = clip.cards.find((c) => c.id === "r")!;
    expect(rect.fields).toMatchObject({
      kind: "rectangle",
      fill: "#a5d8ff",
      fillStyle: "cross-hatch",
      text: { $text: "Start" },
      groups: ["g1"],
    });
    expect(clip.cards.find((c) => c.id === "p")!.fields).toMatchObject({
      kind: "draw",
      stroke: "#e03131",
      strokeWidth: 4,
    });
    // The pen stroke is a line, so the arrow to it stays a drawing of its own.
    expect(clip.arrows).toHaveLength(0);
    const tied = fromExcalidraw(toExcalidraw(items.slice(0, 3), [{ from: "r", to: "n", kind: "drawn" }]).elements);
    expect(tied.arrows).toHaveLength(1);
    expect(tied.arrows[0]).toMatchObject({ from: "r", to: "n", fields: { sketch: true } });
  });

  it("takes Excalidraw's near-black as ink, and frames as dashed boxes", () => {
    const clip = fromExcalidraw([
      { id: "t", type: "text", x: 0, y: 0, width: 50, height: 25, text: "Hi", fontFamily: 3, strokeColor: "#1e1e1e" },
      { id: "f", type: "frame", x: 0, y: 0, width: 100, height: 100, name: "Flow" },
      { id: "gone", type: "rectangle", x: 0, y: 0, width: 1, height: 1, isDeleted: true },
    ]);
    expect(clip.cards.map((c) => c.id)).toEqual(["t", "f"]);
    expect(clip.cards[0]!.fields).toMatchObject({ kind: "text", font: "mono", text: { $text: "Hi" } });
    expect(clip.cards[0]!.fields).not.toHaveProperty("stroke");
    expect(clip.cards[1]!.fields).toMatchObject({ strokeStyle: "dashed", text: { $text: "Flow" } });
  });

  it("copies cards as Excalidraw's clipboard, and pastes our own copy back exactly", () => {
    const doc = new Y.Doc();
    const id = addShape(doc, { kind: "diamond", box: { x: 0, y: 0, w: 80, h: 80 }, text: "?" });
    const text = toClipboardText(doc, copyCards(doc, [id]));
    const parsed = JSON.parse(text) as { type: string; elements: { type: string }[] };
    expect(parsed.type).toBe("excalidraw/clipboard");
    expect(parsed.elements.map((e) => e.type)).toEqual(["diamond", "text"]);
    const back = fromClipboardText(text)!;
    expect(back.cards[0]!.fields).toMatchObject({ kind: "diamond", text: { $text: "?" } });
    expect(fromClipboardText("just words")).toBeNull();
  });

  it("makes a board from an Excalidraw file", () => {
    const { elements } = toExcalidraw(items.slice(0, 2), []);
    const board = boardFromExcalidraw({ elements });
    expect(board.excalidraw?.cards).toHaveLength(2);
    expect(() => boardFromExcalidraw({ elements: [] })).toThrow();
  });
});

describe("exports with drawings", () => {
  const data = {
    title: "Flow",
    items: [
      {
        id: "r",
        type: "shape" as const,
        x: 0,
        y: 0,
        w: 120,
        h: 60,
        title: "",
        body: "Start here",
        shape: { ...DEFAULT_STYLE, kind: "rectangle" as const, seed: 3 },
      },
      {
        id: "l",
        type: "shape" as const,
        x: 0,
        y: 100,
        w: 50,
        h: 1,
        title: "",
        body: "",
        shape: { ...DEFAULT_STYLE, kind: "line" as const, seed: 3, points: [0, 0, 50, 0] },
      },
    ],
    connections: [],
  };

  it("draws them in the picture, with their words", () => {
    const { svg } = boardSvg(data, measure);
    expect(svg).toContain('transform="translate(0 0)"');
    expect(svg).toContain("Start here");
    expect(svg).toContain("<path");
  });

  it("lists drawings with words in the outline, and leaves bare lines out", () => {
    const md = boardMarkdown(data);
    expect(md).toContain("- Rectangle: Start here");
    expect(md).not.toContain("Line");
  });

  it("round-trips drawings through the JSON export", () => {
    const json = JSON.parse(JSON.stringify({ title: "Flow", cards: data.items, connections: [] })) as unknown;
    const board = boardFromJson(json);
    expect(board.cards.find((c) => c.id === "l")).toMatchObject({
      type: "shape",
      w: 50,
      h: 1,
      shape: { kind: "line", points: [0, 0, 50, 0] },
    });
  });
});

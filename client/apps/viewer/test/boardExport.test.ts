import { describe, expect, it } from "vitest";
import { type BoardExportData, boardSteps, boardSvg, type Measure, wrap } from "../src/boards/boardExport";
import { boardJson, boardMarkdown, itemName } from "../src/boards/boardOutline";

/** Every character 7 px wide. */
const measure: Measure = (text) => text.length * 7;
const body = { size: 13, weight: 400 };

const data: BoardExportData = {
  title: "Launch",
  items: [
    { id: "col", type: "column", x: 0, y: 0, w: 300, h: 400, title: "Ideas", body: "" },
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
      body: "Ship the *new* pricing page\nwith a FAQ",
    },
    {
      id: "d1",
      type: "doc",
      x: 400,
      y: 40,
      w: 280,
      h: 180,
      title: "Pricing spec",
      body: "What we charge and why.",
      url: "https://ink.example/docs/d1",
    },
    {
      id: "t1",
      type: "task",
      x: 400,
      y: 300,
      w: 260,
      h: 110,
      title: "WEB-12 Fix the banner",
      body: "",
      meta: "Review · In progress",
      url: "https://ink.example/k?task=WEB-12",
    },
    {
      id: "l1",
      type: "link",
      x: 760,
      y: 40,
      w: 280,
      h: 120,
      title: "Stripe docs",
      body: "Payments API",
      meta: "stripe.com",
      url: "https://stripe.com/docs",
    },
    {
      id: "i1",
      type: "image",
      x: 760,
      y: 300,
      w: 200,
      h: 150,
      title: "Mock-up",
      body: "",
      image: "data:image/png;base64,AAAA",
    },
  ],
  connections: [
    { from: "n1", to: "d1", label: "becomes", kind: "drawn" },
    { from: "d1", to: "t1", kind: "link" },
    { from: "t1", to: "missing", kind: "drawn" },
  ],
};

describe("exporting canvas boards", () => {
  it("wraps text to fit a card, ending with … when it doesn't", () => {
    expect(wrap("one two three four", 70, body, 5, measure)).toEqual(["one two", "three four"]);
    expect(wrap("one two three four five six", 70, body, 2, measure)).toEqual(["one two", "three fou…"]);
    expect(wrap("first\n\n\n\nsecond", 200, body, 5, measure)).toEqual(["first", "", "second"]);
    expect(wrap("abcdefghijklmnop", 35, body, 5, measure)).toEqual(["abcde", "fghij", "klmno", "p"]);
  });

  it("draws the whole board, fitted to what's on it, with its arrows", () => {
    const { svg, width, height } = boardSvg(data, measure);
    expect(width).toBe(1040 + 96);
    expect(height).toBe(450 + 96);
    expect(svg).toContain('viewBox="-48 -48 1136 546"');
    expect(svg).toContain(">Ideas</text>");
    expect(svg).toContain('fill="#dcfce7"');
    expect(svg).toContain(">Pricing spec</text>");
    expect(svg).toContain(">becomes</text>");
    expect(svg).toContain('stroke-dasharray="6 4"'); // the linked docs' arrow
    expect(svg).toContain('href="data:image/png;base64,AAAA"');
    // An arrow to a card that isn't there is left out.
    expect(svg.match(/<line /g)).toHaveLength(2);
    // Columns go under arrows, which go under cards.
    expect(svg.indexOf(">Ideas<")).toBeLessThan(svg.indexOf("<line"));
    expect(svg.indexOf("<line")).toBeLessThan(svg.indexOf(">Pricing spec<"));
    expect(boardSvg({ ...data, items: [] }, measure).svg).toContain("This board is empty.");
  });

  it("plays a column (with its cards) or a loose card at a time, in reading order, after what points to it", () => {
    const steps = boardSteps(data);
    expect(Object.fromEntries(steps)).toEqual({ col: 0, n1: 0, d1: 1, l1: 2, t1: 3, i1: 4 });
    // An arrow from the link to the doc: the doc waits for the link.
    const reordered = boardSteps({
      ...data,
      connections: [...data.connections, { from: "l1", to: "d1", kind: "drawn" }],
    });
    expect([reordered.get("l1"), reordered.get("d1")]).toEqual([1, 2]);
    // Arrows both ways: the one closing the loop is ignored, so reading order wins.
    const looped = boardSteps({
      ...data,
      connections: [
        { from: "l1", to: "d1", kind: "drawn" },
        { from: "d1", to: "l1", kind: "drawn" },
      ],
    });
    expect([looped.get("d1"), looped.get("l1"), looped.get("t1")]).toEqual([1, 2, 3]);
    // Arrows for [[links]] don't change the order.
    const linked = boardSteps({ ...data, connections: [{ from: "l1", to: "d1", kind: "link" }] });
    expect([linked.get("d1"), linked.get("l1")]).toEqual([1, 2]);
    expect(boardSteps({ ...data, items: data.items.slice(0, 2) }).size).toBe(0);
  });

  it("marks each part's step, and animates arrows as a doc diagram's", () => {
    const { svg } = boardSvg(
      { ...data, connections: [{ from: "n1", to: "d1", kind: "drawn", animation: "slow" }] },
      measure,
    );
    expect(svg).toContain('class="board-picture"');
    expect(svg).toContain('<g data-step="1"><rect x="400"');
    // The arrow shows with the later of its cards.
    expect(svg).toMatch(/<g data-step="1"><line [^>]*class="edge-animation-slow"/);
    expect(svg).toContain('<animate attributeName="stroke-dashoffset" from="0" to="-140" dur="8s"');
    expect(boardSvg(data, measure).svg).not.toContain("<animate");
  });

  it("writes an outline: columns and their cards, the rest, then the connections", () => {
    expect(boardMarkdown(data)).toBe(`# Launch

## Ideas

- Note: Ship the \\*new\\* pricing page
  with a FAQ

## Elsewhere on the board

- Doc: [Pricing spec](https://ink.example/docs/d1) — What we charge and why.
- Link: [Stripe docs](https://stripe.com/docs) — Payments API
- Task: [WEB-12 Fix the banner](https://ink.example/k?task=WEB-12) · Review · In progress
- Picture: Mock-up

## Connections

- Ship the \\*new\\* pricing page → Pricing spec (becomes)
- Pricing spec → WEB-12 Fix the banner (linked)
`);
    expect(itemName({ ...data.items[1]!, body: "x".repeat(80) })).toHaveLength(58);
  });

  it("writes everything as JSON, without embedding pictures", () => {
    const json = JSON.parse(boardJson(data));
    expect(json.cards).toHaveLength(6);
    expect(json.cards.find((c: { id: string }) => c.id === "i1")).toMatchObject({ hasPicture: true });
    expect(JSON.stringify(json)).not.toContain("base64");
    expect(json.connections[0]).toEqual({ from: "n1", to: "d1", label: "becomes", kind: "drawn" });
  });
});

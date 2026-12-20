import fc from "fast-check";
import { describe, expect, it } from "vitest";
import * as Y from "yjs";
import type { BoardExportData } from "../src/boards/boardExport";
import { boardFromJson } from "../src/boards/boardImport";
import {
  absolutePosition,
  addArrow,
  addCard,
  moveCards,
  readArrows,
  readCards,
  removeCards,
  setColumn,
  updateCard,
} from "../src/boards/boardModel";
import { boardJson } from "../src/boards/boardOutline";

/**
 * Boards, whatever people do to them: edits made at the same time end up the same on every screen, and a board exported
 * and imported again is the same board. fast-check makes up the edits and the boards.
 */

type Edit =
  | { do: "note"; x: number; y: number; text: string }
  | { do: "column"; x: number; y: number; text: string }
  | { do: "move" | "colour" | "raise"; card: number; x: number; y: number }
  | { do: "remove"; card: number }
  | { do: "type"; card: number; at: number; text: string }
  | { do: "arrow" | "into"; card: number; other: number };

const spot = { x: fc.integer({ min: -2000, max: 2000 }), y: fc.integer({ min: -2000, max: 2000 }) };
const pick = fc.nat(20);
const edit: fc.Arbitrary<Edit> = fc.oneof(
  fc.record({ do: fc.constant("note" as const), ...spot, text: fc.string({ maxLength: 12 }) }),
  fc.record({ do: fc.constant("column" as const), ...spot, text: fc.string({ maxLength: 12 }) }),
  fc.record({ do: fc.constantFrom("move" as const, "colour" as const, "raise" as const), card: pick, ...spot }),
  fc.record({ do: fc.constant("remove" as const), card: pick }),
  fc.record({ do: fc.constant("type" as const), card: pick, at: pick, text: fc.string({ maxLength: 5 }) }),
  fc.record({ do: fc.constantFrom("arrow" as const, "into" as const), card: pick, other: pick }),
);

function apply(doc: Y.Doc, e: Edit): void {
  if (e.do === "note") {
    addCard(doc, e, { type: "note", text: e.text });
    return;
  }
  if (e.do === "column") {
    addCard(doc, e, { type: "column", title: e.text });
    return;
  }
  const cards = readCards(doc);
  const card = cards[e.card % Math.max(1, cards.length)];
  if (!card) return;
  switch (e.do) {
    case "move":
      moveCards(doc, [{ id: card.id, x: e.x, y: e.y }]);
      return;
    case "colour":
      updateCard(doc, card.id, { color: e.x > 0 ? "#fef3c7" : undefined });
      return;
    case "raise":
      updateCard(doc, card.id, { z: Math.abs(e.x) % 5 });
      return;
    case "remove":
      removeCards(doc, [card.id]);
      return;
    case "type":
      if (card.type === "note") card.text.insert(Math.min(e.at, card.text.length), e.text);
      return;
    case "arrow":
      addArrow(doc, card.id, cards[e.other % cards.length]!.id);
      return;
    case "into": {
      const column = cards[e.other % cards.length]!;
      if (column.type === "column") setColumn(doc, card.id, column.id, card, new Map());
      return;
    }
    default:
      e satisfies never;
  }
}

/** What someone sees: the cards in the order they're drawn, and the arrows. */
const seen = (doc: Y.Doc) => ({
  cards: readCards(doc).map((c) => ({ ...c, text: "text" in c ? c.text?.toString() : undefined })),
  arrows: readArrows(doc).sort((a, b) => (a.id < b.id ? -1 : 1)),
});

describe("boards people edit at the same time", () => {
  it("end up the same on every screen, whatever order the edits arrive in", () => {
    const rounds = fc.array(fc.tuple(fc.array(edit, { maxLength: 6 }), fc.array(edit, { maxLength: 6 })), {
      minLength: 1,
      maxLength: 4,
    });
    fc.assert(
      fc.property(fc.array(edit, { maxLength: 8 }), rounds, fc.infiniteStream(fc.nat()), (start, both, dice) => {
        const [one, two, late] = [new Y.Doc(), new Y.Doc(), new Y.Doc()];
        const updates: Uint8Array[] = [];
        for (const doc of [one, two]) doc.on("update", (u: Uint8Array, origin) => origin !== "sync" && updates.push(u));
        for (const e of start) apply(one, e);
        Y.applyUpdate(two, Y.encodeStateAsUpdate(one), "sync");
        for (const [mine, theirs] of both) {
          // Both edit without seeing the other's, then both catch up.
          for (const e of mine) apply(one, e);
          for (const e of theirs) apply(two, e);
          const [a, b] = [Y.encodeStateAsUpdate(one), Y.encodeStateAsUpdate(two)];
          Y.applyUpdate(one, b, "sync");
          Y.applyUpdate(two, a, "sync");
        }
        // Someone who joins late gets the same edits one by one, jumbled up.
        const jumbled = updates.map((u) => ({ u, at: dice.next().value })).sort((a, b) => a.at - b.at);
        for (const { u } of jumbled) Y.applyUpdate(late, u, "sync");
        expect(seen(two)).toEqual(seen(one));
        expect(seen(late)).toEqual(seen(one));
        for (const doc of [one, two, late]) doc.destroy();
      }),
      { numRuns: 150 },
    );
  });

  it("removing a column leaves its cards where they were", () => {
    fc.assert(
      fc.property(fc.array(edit, { maxLength: 15 }), pick, (edits, which) => {
        const doc = new Y.Doc();
        for (const e of edits) apply(doc, e);
        const before = readCards(doc);
        const byId = new Map(before.map((c) => [c.id, c]));
        const columns = before.filter((c) => c.type === "column");
        const column = columns[which % Math.max(1, columns.length)];
        if (!column) return;
        removeCards(doc, [column.id]);
        const after = readCards(doc);
        expect(after.map((c) => c.id).sort()).toEqual([...byId.keys()].filter((id) => id !== column.id).sort());
        const now = new Map(after.map((c) => [c.id, c]));
        for (const c of after) expect(absolutePosition(c, now)).toEqual(absolutePosition(byId.get(c.id)!, byId));
        doc.destroy();
      }),
      { numRuns: 200 },
    );
  });
});

describe("a board exported and imported again", () => {
  const card = fc.record(
    {
      type: fc.constantFrom(
        "doc" as const,
        "note" as const,
        "link" as const,
        "column" as const,
        "task" as const,
        "chart" as const,
      ),
      x: fc.integer({ min: -5000, max: 5000 }),
      y: fc.integer({ min: -5000, max: 5000 }),
      w: fc.integer({ min: 80, max: 2000 }),
      h: fc.integer({ min: 40, max: 2000 }),
      z: fc.nat(50),
      title: fc.string(),
      body: fc.string({ unit: "grapheme" }),
      color: fc.option(fc.constantFrom("#fef3c7", "#dcfce7"), { nil: undefined }),
      meta: fc.option(fc.string(), { nil: undefined }),
      url: fc.option(fc.webUrl(), { nil: undefined }),
      groups: fc.option(fc.array(fc.string({ minLength: 1 }), { minLength: 1, maxLength: 3 }), { nil: undefined }),
      locked: fc.option(fc.constant(true), { nil: undefined }),
    },
    { noNullPrototype: true },
  );

  it("has every card and every arrow people drew", () => {
    fc.assert(
      fc.property(
        fc.array(card, { maxLength: 8 }),
        fc.array(
          fc.record(
            { from: fc.nat(7), to: fc.nat(7), label: fc.option(fc.string(), { nil: undefined }) },
            { noNullPrototype: true },
          ),
          { maxLength: 8 },
        ),
        (cards, arrows) => {
          const items = cards.map((c, i) => ({ ...c, id: `c${i}` }));
          const connections = arrows
            .filter((a) => a.from < items.length && a.to < items.length)
            .map((a) => ({ from: `c${a.from}`, to: `c${a.to}`, label: a.label, kind: "drawn" as const }));
          const board: BoardExportData = { title: "Board", items, connections };
          const back = boardFromJson(JSON.parse(boardJson(board)));
          expect(back.cards).toEqual(items);
          expect(back.arrows).toEqual(connections.map(({ kind: _, ...a }) => a));
        },
      ),
    );
  });

  it("takes any file without failing in a way it doesn't explain", () => {
    fc.assert(
      fc.property(fc.record({ cards: fc.array(fc.jsonValue()), connections: fc.array(fc.jsonValue()) }), (file) => {
        boardFromJson(file);
      }),
      { numRuns: 300 },
    );
  });
});

import { describe, expect, it } from "vitest";
import * as Y from "yjs";
import type { Card } from "@/boards/boardModel";
import { searchBoard } from "@/boards/boardSearch";

const base = { x: 0, y: 0, w: 100, h: 100, z: 0 };

function text(s: string): Y.Text {
  const doc = new Y.Doc();
  const t = doc.getText("t");
  t.insert(0, s);
  return t;
}

const cards: Card[] = [
  { ...base, id: "n", type: "note", text: text("Checkout flow\nneeds a coupon field") },
  { ...base, id: "d", type: "doc", docId: "doc1" },
  { ...base, id: "t", type: "task", kanbanId: "k", taskId: "1", key: "WEB-12" },
  { ...base, id: "tb", type: "table", dataSourceId: "s", table: "sales.orders" },
  { ...base, id: "c", type: "column", title: "Ideas" },
  { ...base, id: "l", type: "link", url: "https://example.com/pricing" },
];

const names = {
  doc: (id: string) => (id === "doc1" ? { title: "Pricing spec", excerpt: "Plans and coupons" } : undefined),
  task: () => ({ title: "Fix the checkout" }),
};

describe("searchBoard", () => {
  it("finds nothing for an empty query", () => {
    expect(searchBoard(cards, "  ", names)).toEqual([]);
  });

  it("matches every word, case ignored, across a card's words", () => {
    expect(searchBoard(cards, "COUPON field", names).map((h) => h.id)).toEqual(["n"]);
    expect(searchBoard(cards, "coupon", names).map((h) => h.id)).toEqual(["n", "d"]);
  });

  it("labels a hit with its first line or title and its kind", () => {
    expect(searchBoard(cards, "checkout", names)).toEqual([
      { id: "n", label: "Checkout flow", kind: "Note" },
      { id: "t", label: "WEB-12 Fix the checkout", kind: "Task" },
    ]);
  });

  it("finds tables, columns and links", () => {
    expect(searchBoard(cards, "orders", names)[0]).toMatchObject({ id: "tb", kind: "Table" });
    expect(searchBoard(cards, "ideas", names)[0]?.id).toBe("c");
    expect(searchBoard(cards, "pricing", names).map((h) => h.id)).toEqual(["d", "l"]);
  });
});

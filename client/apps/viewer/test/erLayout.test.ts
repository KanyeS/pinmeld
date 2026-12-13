import { describe, expect, it } from "vitest";
import { erSvg, LIGHT_ER } from "../src/metrics/schema/drawEr";
import { type ErRelation, type ErTable, layoutEr, MAX_ROWS, nearTables } from "../src/metrics/schema/erLayout";

const col = (name: string, primaryKey = false) => ({ name, type: primaryKey ? "integer" : "text", primaryKey });
const tables: ErTable[] = [
  { key: "shop.orders", columns: [col("id", true), col("customer_id"), col("status")] },
  { key: "shop.customers", columns: [col("id", true), col("name"), col("region_id")] },
  { key: "shop.regions", columns: [col("id", true), col("name")] },
  { key: "shop.lonely", columns: [col("id", true), ...Array.from({ length: 20 }, (_, i) => col(`c${i}`))] },
];
const relations: ErRelation[] = [
  {
    id: "a",
    from: "shop.orders",
    fromColumns: ["customer_id"],
    to: "shop.customers",
    toColumns: ["id"],
    kind: "declared",
  },
  {
    id: "b",
    from: "shop.customers",
    fromColumns: ["region_id"],
    to: "shop.regions",
    toColumns: ["id"],
    kind: "inferred",
  },
];

describe("schema diagrams", () => {
  it("gives every table a box clear of the others, the same way each time", () => {
    const layout = layoutEr(tables, relations);
    expect(layoutEr(tables, relations)).toEqual(layout);
    expect(layout.boxes).toHaveLength(4);
    for (const a of layout.boxes) {
      expect(a.x).toBeGreaterThanOrEqual(0);
      expect(a.y).toBeGreaterThanOrEqual(0);
      for (const b of layout.boxes) {
        if (a === b) continue;
        const apart = a.x + a.w <= b.x || b.x + b.w <= a.x || a.y + a.h <= b.y || b.y + b.h <= a.y;
        expect(apart, `${a.key} and ${b.key} overlap`).toBe(true);
      }
    }
    const lonely = layout.boxes.find((b) => b.key === "shop.lonely")!;
    expect(lonely.shown.length + 1).toBe(MAX_ROWS);
    expect(lonely.more).toBe(21 - (MAX_ROWS - 1));
  });

  it("draws a line from the referring column to the referred one, suggested ones dashed", () => {
    const layout = layoutEr(tables, relations);
    const orders = layout.boxes.find((b) => b.key === "shop.orders")!;
    const line = layout.lines.find((l) => l.id === "a")!;
    expect([orders.x, orders.x + orders.w]).toContain(line.x1);
    expect(line.y1).toBeGreaterThan(orders.y + 30); // at customer_id's row, not the header
    const svg = erSvg(layout, tables, LIGHT_ER, { selected: "shop.orders" });
    expect(svg).toContain('data-table="shop.orders"');
    expect(svg).toContain('data-relation="b"');
    expect(svg.match(/stroke-dasharray/g)).toHaveLength(1);
    expect(svg).toContain("and 10 more columns");
  });

  it("finds the tables near one, either way along relations", () => {
    expect([...nearTables(relations, "shop.orders", 1)].sort()).toEqual(["shop.customers", "shop.orders"]);
    expect(nearTables(relations, "shop.regions", 2).size).toBe(3);
  });

  it("escapes names", () => {
    const odd: ErTable[] = [{ key: 'x."<b>"', columns: [col("a&b", true)] }];
    const svg = erSvg(layoutEr(odd, []), odd, LIGHT_ER);
    expect(svg).toContain("x.&quot;&lt;b&gt;&quot;");
    expect(svg).toContain("a&amp;b");
    expect(svg).not.toContain("<b>");
  });
});

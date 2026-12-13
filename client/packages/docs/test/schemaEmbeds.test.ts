import { describe, expect, it } from "vitest";
import { extractLinks, parseLink } from "../src/docMarkdown";
import { renderMarkdown } from "../src/reading";

describe("data sources' tables in docs", () => {
  it("reads ![[table:Source/table]] and ![[schema:Source/table~2]], and nothing that isn't one", () => {
    expect(parseLink("table: Shop DB / public.orders", true, 0, 1)).toMatchObject({
      schemaRef: { kind: "table", source: "Shop DB", table: "public.orders", hops: 1 },
      target: null,
    });
    expect(parseLink("schema:Shop DB", true, 0, 1)).toMatchObject({
      schemaRef: { kind: "schema", source: "Shop DB", table: null },
    });
    expect(parseLink("schema:Shop DB/public.orders~2|Orders", true, 0, 1)).toMatchObject({
      schemaRef: { kind: "schema", source: "Shop DB", table: "public.orders", hops: 2 },
      alias: "Orders",
    });
    // A source whose name has a slash: the table is after the last one.
    expect(parseLink("table:Ops/EU/sales.orders", true, 0, 1)?.schemaRef).toMatchObject({
      source: "Ops/EU",
      table: "sales.orders",
    });
    expect(parseLink("table:Shop DB", true, 0, 1)).toBeNull(); // which table?
    expect(parseLink("schema:", true, 0, 1)).toBeNull();
    // Never links to docs.
    expect(extractLinks("![[table:Shop/orders]] [[Roadmap]]").map((l) => l.target)).toEqual([null, "Roadmap"]);
  });

  it("leaves a place for each, and guests see only what it is", () => {
    const text = "![[table:Shop/public.orders]]\n\n![[schema:Shop/public.orders~3]]";
    const member = renderMarkdown(text, { doc: () => null });
    expect(member).toContain('data-kind="table" data-source="Shop" data-table="public.orders" data-hops="1"');
    expect(member).toContain('data-kind="schema" data-source="Shop" data-table="public.orders" data-hops="3"');
    const guest = renderMarkdown(text, { doc: () => null, guest: true });
    expect(guest).not.toContain("doc-schema-embed");
    expect(guest).toContain("Shop public.orders (table)");
    expect(guest).toContain("(schema diagram)");
  });
});

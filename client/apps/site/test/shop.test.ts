import { describe, expect, it } from "vitest";
import { PRODUCTS } from "../src/shop/catalog";
import { fileOf, SHOP, shopPages } from "../src/shop/pages";

const pages = shopPages();
const paths = new Set(pages.map((p) => p.path));
const hrefs = (html: string) => [...html.matchAll(/href="([^"]+)"/g)].map((m) => m[1]!.replaceAll("&amp;", "&"));

describe("the practice shop", () => {
  it("has a page for the home, each category, product and help topic, search and the basket", () => {
    expect(paths.has(SHOP)).toBe(true);
    for (const p of PRODUCTS) expect(paths.has(`${SHOP}product/${p.slug}/`)).toBe(true);
    expect(pages).toHaveLength(1 + 3 + PRODUCTS.length + 3 + 2);
    expect(fileOf(`${SHOP}product/road-racer/`)).toBe("try/shop/product/road-racer/index.html");
  });

  it("links only to its own pages, apart from one broken link, kept on purpose", () => {
    const broken = new Set<string>();
    for (const page of pages) {
      for (const href of hrefs(page.html)) {
        if (!href.startsWith(SHOP) || href.endsWith(".css")) continue;
        const path = new URL(href, "https://pinmeld.online").pathname;
        if (!paths.has(path)) broken.add(path);
      }
    }
    expect([...broken]).toEqual([`${SHOP}warranty/`]);
  });

  it("links some pages with a query, for site maps to keep without it", () => {
    const all = pages.flatMap((p) => hrefs(p.html));
    expect(all).toContain(`${SHOP}product/trail-runner-2/?colour=blue`);
    expect(all).toContain(`${SHOP}search/?q=waterproof`);
    expect(all.some((h) => h.includes("utm_source=newsletter"))).toBe(true);
  });

  it("keeps its practice problems: a page without an h1, and a picture without alt text", () => {
    const stove = pages.find((p) => p.path === `${SHOP}product/camp-stove/`)!;
    expect(stove.html).not.toContain("<h1");
    expect(pages.find((p) => p.path === SHOP)!.html).toMatch(/<img src="[^"]+hero\.svg"(?![^>]*alt=)/);
  });
});

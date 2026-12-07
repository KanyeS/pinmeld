import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { describe, expect, it } from "vitest";
import { ORDERS, PRACTICE_ACCOUNT, PRODUCTS } from "../src/shop/catalog";
import { ACCOUNT, fileOf, SHOP, SIGN_IN, shopPages } from "../src/shop/pages";

const pages = shopPages();
const paths = new Set(pages.map((p) => p.path));
const hrefs = (html: string) => [...html.matchAll(/href="([^"]+)"/g)].map((m) => m[1]!.replaceAll("&amp;", "&"));

describe("the practice shop", () => {
  it("has a page for the home, each category, product and help topic, search and the basket", () => {
    expect(paths.has(SHOP)).toBe(true);
    for (const p of PRODUCTS) expect(paths.has(`${SHOP}product/${p.slug}/`)).toBe(true);
    expect(pages).toHaveLength(1 + 3 + PRODUCTS.length + 3 + 2 + 5 + ORDERS.length);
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

  it("keeps its account pages behind the sign-in, with fields a sign-in form filler finds", () => {
    const gated = pages.filter(
      (p) => p.path.startsWith(ACCOUNT) && !p.path.startsWith(SIGN_IN) && !p.path.endsWith("sign-out/"),
    );
    expect(gated.map((p) => p.path)).toContain(`${ACCOUNT}orders/${ORDERS[0]!.id}/`);
    for (const page of gated) expect(page.html).toContain('data-account="gated"');
    const signIn = pages.find((p) => p.path === SIGN_IN)!.html;
    expect(signIn).toContain('type="email" autocomplete="username"');
    expect(signIn).toContain('type="password"');
    expect(signIn).toContain('autocomplete="one-time-code"');
    expect(signIn).toContain(PRACTICE_ACCOUNT.totp);
  });

  it("checks the same account in its script as the sign-in page shows", () => {
    const script = readFileSync(resolve(import.meta.dirname, "../public/try/shop/account.js"), "utf8");
    expect(script).toContain(`EMAIL = "${PRACTICE_ACCOUNT.email}"`);
    expect(script).toContain(`PASSWORD = "${PRACTICE_ACCOUNT.password}"`);
    expect(script).toContain(`TOTP_SECRET = "${PRACTICE_ACCOUNT.totp}"`);
    expect(script).toContain(`COOKIE = "${PRACTICE_ACCOUNT.cookie}"`);
    // The secret is base32, as authenticator apps and the crawler take it.
    expect(PRACTICE_ACCOUNT.totp).toMatch(/^[A-Z2-7]+$/);
  });
});

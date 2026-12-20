import type { SiteMapFindingResponse, SiteMapPageResponse, SiteMapRunDetailResponse } from "@pinmeld/api";
import { describe, expect, it } from "vitest";
import { layoutRoutes, routeEdges } from "../src/sitemaps/siteMapLayout";
import {
  buildReport,
  buildRoutes,
  compareRuns,
  lastPart,
  pageAddresses,
  pageIssues,
  searchRoutes,
  tagOf,
  tally,
} from "../src/sitemaps/siteMapModel";

const SITE = "https://shop.example.com";

function page(
  path: string,
  route: string,
  depth: number,
  links: [string, string][] = [],
  extra: Partial<SiteMapPageResponse> = {},
) {
  return {
    url: SITE + path,
    route,
    finalUrl: null,
    status: 200,
    title: path,
    depth,
    error: null,
    links: links.map(([p, r]) => ({ url: SITE + p, route: r, text: p })),
    clickables: [],
    ...extra,
  } satisfies SiteMapPageResponse;
}

const detail = (pages: SiteMapPageResponse[]) =>
  ({ run: { startUrl: `${SITE}/` }, pages }) as unknown as Pick<SiteMapRunDetailResponse, "pages" | "run">;

describe("a site map as routes", () => {
  const routes = buildRoutes(
    detail([
      page("/", "/", 0, [
        ["/products/1", "/products/:id"],
        ["/products/2", "/products/:id"],
        ["/about", "/about"],
        ["/", "/"],
      ]),
      page("/products/1", "/products/:id", 1, [["/basket", "/basket"]]),
      page("/products/2", "/products/:id", 1, [], { status: 500 }),
      page("/login", "/login", 1, [], { finalUrl: "https://accounts.example.net/login" }),
      page("/help", "/help", 1, [], { clickables: [{ text: "Open", element: "div.x" }] }),
    ]),
  );

  it("groups pages by route, worst health winning, and keeps routes only linked to", () => {
    expect(routes.get("/products/:id")?.pages).toHaveLength(2);
    expect(routes.get("/products/:id")?.health).toBe("broken");
    expect(routes.get("/login")?.health).toBe("leaves");
    expect(routes.get("/help")?.health).toBe("issues");
    expect(routes.get("/about")?.health).toBe("unvisited");
    expect(routes.get("/")?.isStart).toBe(true);
    expect(tally(routes)).toEqual({ ok: 1, issues: 1, leaves: 1, broken: 1, unvisited: 2 });
  });

  it("links routes both ways, without links to themselves", () => {
    expect([...(routes.get("/")?.out ?? [])].sort()).toEqual(["/about", "/products/:id"]);
    expect([...(routes.get("/basket")?.in ?? [])]).toEqual(["/products/:id"]);
  });

  it("lays routes out by clicks from the start, with the shortest-path tree as arrows", () => {
    const placed = layoutRoutes(routes);
    const at = (r: string) => placed.find((p) => p.route === r)!;
    expect(at("/").x).toBe(0);
    expect(at("/products/:id").x).toBeGreaterThan(0);
    expect(at("/basket").x).toBeGreaterThan(at("/products/:id").x);
    expect(at("/basket").parent).toBe("/products/:id");
    expect(at("/").parent).toBeNull();
    // Nothing links to /login or /help in this run: they sit in their band without a parent.
    expect(at("/login").parent).toBeNull();
    const tree = routeEdges(routes, placed, false);
    expect(tree.map((e) => e.id).sort()).toEqual(["/products/:id→/basket", "/→/about", "/→/products/:id"]);
    const all = routeEdges(routes, placed, true);
    expect(all).toHaveLength(3);
    expect(all.some((e) => e.source === e.target)).toBe(false);
  });
});

describe("a page's problems", () => {
  const skeleton = {
    w: 1280,
    h: 900,
    issues: ["no-h1", "no-main"],
    blocks: [
      { k: "field", r: [10, 10, 200, 30], t: "Email (email)", i: ["placeholder-label"], s: "form > input#email" },
      { k: "image", r: [10, 60, 200, 100], i: ["no-alt"], s: "main > img:nth-of-type(2)" },
      { k: "clickable", r: [10, 200, 100, 20], i: ["keyboard"], s: "div.buy" },
    ],
  };
  const axe = [
    {
      id: "image-alt",
      impact: "critical" as const,
      help: "Images must have alternative text",
      url: "https://dequeuniversity.com/rules/axe/4.10/image-alt",
      count: 2,
      nodes: [{ s: "main > img:nth-of-type(2)", html: '<img src="a.png">', r: [10, 60, 200, 100] }],
    },
  ];

  it("lists axe's rules, then what the skeleton adds that axe doesn't cover", () => {
    const issues = pageIssues(page("/", "/", 0, [], { skeleton, axe }));
    expect(issues.map((i) => i.rule)).toEqual(["image-alt", "placeholder-label", "keyboard"]);
    expect(issues[0]).toMatchObject({ severity: "error", link: axe[0]!.url });
    expect(issues[0]!.elements[0]).toMatchObject({ tag: "img", box: [10, 60, 200, 100] });
    expect(issues[1]!.elements[0]).toMatchObject({ tag: "input", selector: "form > input#email" });
  });

  it("uses the skeleton's own checks when axe couldn't run", () => {
    const issues = pageIssues(page("/", "/", 0, [], { skeleton, axeError: "CSP" }));
    expect(issues.map((i) => i.rule).sort()).toEqual(["keyboard", "no-alt", "no-h1", "no-main", "placeholder-label"]);
  });

  it("finds an element's tag from its selector or its HTML", () => {
    expect(tagOf("main > form > input#q")).toBe("input");
    expect(tagOf(".card", "<DIV class=card>")).toBe("div");
    expect(tagOf("#x")).toBe("");
  });

  it("reports the slowest and worst pages", () => {
    const pages = [
      page("/", "/", 0, [], { skeleton, axe, timing: { ttfb: 1, dcl: 2, load: 900, bytes: 10, requests: 1 } }),
      page("/a", "/a", 1, [], { timing: { ttfb: 1, dcl: 2, load: 4000, bytes: 10, requests: 1 } }),
    ];
    const d = { run: { startUrl: `${SITE}/` }, pages, findings: [] } as unknown as SiteMapRunDetailResponse;
    const report = buildReport(d, buildRoutes(d));
    expect(report.slowest.map((p) => p.url)).toEqual([`${SITE}/a`, `${SITE}/`]);
    expect(report.worst.map((w) => w.page.url)).toEqual([`${SITE}/`]);
    expect(report.medianLoad).toBe(4000);
    expect(report.checked).toBe(1);
  });
});

describe("comparing runs", () => {
  const finding = (kind: SiteMapFindingResponse["kind"], rule: string, url: string): SiteMapFindingResponse => ({
    kind,
    severity: "error",
    title: rule,
    detail: null,
    url,
    pages: [url],
    rule,
  });

  it("finds new and gone routes, pages broken and fixed, and problems new and resolved", () => {
    const before = {
      pages: [
        page("/", "/", 0),
        page("/old", "/old", 1),
        page("/a", "/a", 1),
        page("/b", "/b", 1, [], { status: 404 }),
      ],
      findings: [finding("accessibility", "image-alt", `${SITE}/`), finding("broken", "b", `${SITE}/b`)],
    };
    const after = {
      pages: [
        page("/", "/", 0),
        page("/new", "/new", 1),
        page("/a", "/a", 1, [], { error: "Timed out" }),
        page("/b", "/b", 1),
      ],
      // The same rule, now first seen on another page, is the same problem.
      findings: [finding("accessibility", "image-alt", `${SITE}/new`), finding("broken", "a", `${SITE}/a`)],
    };
    const diff = compareRuns(before, after);
    expect(diff.routesAdded).toEqual(["/new"]);
    expect(diff.routesGone).toEqual(["/old"]);
    expect(diff.newlyBroken.map((p) => p.url)).toEqual([`${SITE}/a`]);
    expect(diff.fixed.map((p) => p.url)).toEqual([`${SITE}/b`]);
    expect(diff.newFindings.map((f) => f.rule)).toEqual(["a"]);
    expect(diff.resolvedFindings.map((f) => f.rule)).toEqual(["b"]);
  });
});

describe("a route's last part", () => {
  it("says what the grouping control is about", () => {
    expect(lastPart("/c/:slug")).toEqual({ parent: "/c", part: ":slug", placeholder: true });
    expect(lastPart("/c/ThinkSchool")).toEqual({ parent: "/c", part: "ThinkSchool", placeholder: false });
    expect(lastPart("/@:handle")).toEqual({ parent: "/", part: "@:handle", placeholder: true });
    expect(lastPart("/app#/settings")).toEqual({ parent: "/", part: "app", placeholder: false });
    expect(lastPart("/")).toBeNull();
  });
});

describe("the addresses a page was found at", () => {
  const withOpens = (from: SiteMapPageResponse, opens: string[]) =>
    ({
      ...from,
      links: [...from.links, { url: `${SITE}/watch`, route: "/watch", text: "Video", opens }],
    }) satisfies SiteMapPageResponse;
  const routes = buildRoutes(
    detail([
      withOpens(page("/", "/", 0), [`${SITE}/watch?v=1`, `${SITE}/watch?v=2`]),
      withOpens(page("/feed", "/feed", 1), [`${SITE}/watch?v=2`, `${SITE}/watch?v=3`]),
      page("/watch", "/watch", 1, [["/about", "/about"]]),
    ]),
  );

  it("gathers every link's addresses with a query, once each", () => {
    expect(pageAddresses(`${SITE}/watch`, routes.values(), `${SITE}/`)).toEqual([
      `${SITE}/watch?v=1`,
      `${SITE}/watch?v=2`,
      `${SITE}/watch?v=3`,
    ]);
  });

  it("has none for a page no link reached with a query", () => {
    expect(pageAddresses(`${SITE}/about`, routes.values(), `${SITE}/`)).toEqual([]);
  });

  it("includes the start address when the start page was given with a query", () => {
    expect(pageAddresses(`${SITE}/search`, routes.values(), `${SITE}/search?q=shoes`)).toEqual([
      `${SITE}/search?q=shoes`,
    ]);
  });
});

describe("the paths layout", () => {
  // A start page with 3 sections, one of them with 20 products: a tidy tree, not 4 rows and endless columns.
  const products = Array.from({ length: 20 }, (_, i) => [`/shop/p${i}`, `/shop/p${i}`] as [string, string]);
  const routes = buildRoutes(
    detail([
      page("/", "/", 0, [
        ["/shop", "/shop"],
        ["/about", "/about"],
        ["/help", "/help"],
      ]),
      page("/shop", "/shop", 1, products),
      page("/help", "/help", 1, [["/help/faq", "/help/faq"]]),
      page("/orphan", "/orphan", 3),
    ]),
  );
  const placed = layoutRoutes(routes);
  const at = (r: string) => placed.find((p) => p.route === r)!;

  it("places every route once, with none on top of another", () => {
    expect(placed).toHaveLength(routes.size);
    const spots = new Set(placed.map((p) => `${p.x},${p.y}`));
    expect(spots.size).toBe(placed.length);
  });

  it("puts each route right of the page it's reached from, on the same row or below", () => {
    for (const p of placed.filter((p) => p.parent)) {
      expect(p.x).toBeGreaterThan(at(p.parent!).x);
      expect(p.y).toBeGreaterThanOrEqual(at(p.parent!).y);
    }
    expect(at("/help/faq").parent).toBe("/help");
  });

  it("wraps a long run of leaves into a block a few cards wide", () => {
    const xs = new Set(products.map(([r]) => at(r).x));
    expect(xs.size).toBeGreaterThan(1);
    expect(xs.size).toBeLessThan(products.length);
  });

  it("keeps the older columns layout on request", () => {
    const columns = layoutRoutes(routes, "columns");
    expect(columns).toHaveLength(routes.size);
    expect(columns.find((p) => p.route === "/")!.x).toBe(0);
  });
});

describe("finding a page", () => {
  const routes = buildRoutes(
    detail([
      page("/", "/", 0, [["/products/1", "/products/:id"]], { title: "Home" }),
      page("/products/1", "/products/:id", 1, [], { title: "Blue teapot" }),
      page("/about", "/about", 1, [], { title: "About products" }),
    ]),
  );

  it("matches the route, the title or an address, routes first", () => {
    expect(searchRoutes(routes, "products").map((r) => r.route)).toEqual(["/products/:id", "/about"]);
    expect(searchRoutes(routes, "teapot").map((r) => r.route)).toEqual(["/products/:id"]);
    expect(searchRoutes(routes, "products/1").map((r) => r.route)).toEqual(["/products/:id"]);
    expect(searchRoutes(routes, "  ")).toEqual([]);
  });
});

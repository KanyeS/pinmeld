/**
 * Site maps: a crawl of the pretend shop fills in route by route, left to right by clicks from the start page, each
 * card the page's skeleton with its problems outlined. Leo opens a page, finds a problem and comments on it, which pins
 * the comment to the element on the live page. Visitors can click any card to see its problems.
 *
 * The map and panel have fixed sizes (the map scrolls sideways on narrow screens), so nothing around them moves.
 */
import { $, h } from "../lib/dom";
import { LEO } from "../lib/people";
import { type Ctx, scene } from "../lib/scene";
import { Stage } from "../lib/stage";

/** A part of a page's skeleton: the regions, headings, text and controls a crawl reads, without styles. */
type Part = "nav" | "h1" | "img" | "text" | "short" | "button" | "field" | "row";

interface Problem {
  level: "error" | "warning";
  text: string;
  rule: string;
  /** Which part of the skeleton it's on. */
  part: number;
}

interface Route {
  path: string;
  depth: number;
  y: number;
  from?: string;
  pages: number;
  ms: number;
  parts: Part[];
  problems: Problem[];
}

const ROUTES: Route[] = [
  { path: "/", depth: 0, y: 150, pages: 1, ms: 820, parts: ["nav", "h1", "img", "text", "button"], problems: [] },
  { path: "/shop", depth: 1, y: 20, from: "/", pages: 1, ms: 940, parts: ["nav", "h1", "row", "row"], problems: [] },
  {
    path: "/journal",
    depth: 1,
    y: 150,
    from: "/",
    pages: 1,
    ms: 610,
    parts: ["nav", "h1", "text", "text", "short"],
    problems: [],
  },
  {
    path: "/help/:topic",
    depth: 1,
    y: 280,
    from: "/",
    pages: 3,
    ms: 450,
    parts: ["nav", "h1", "text", "short", "text"],
    problems: [{ level: "warning", text: "Heading levels skip from h1 to h4", rule: "heading-order", part: 3 }],
  },
  {
    path: "/product/:slug",
    depth: 2,
    y: 0,
    from: "/shop",
    pages: 6,
    ms: 1380,
    parts: ["nav", "img", "h1", "short", "row", "button"],
    problems: [
      { level: "error", text: "Image has no alt text", rule: "WCAG 1.1.1 · image-alt", part: 1 },
      { level: "error", text: "Size buttons have no name", rule: "WCAG 4.1.2 · button-name", part: 4 },
      { level: "warning", text: "Add to cart can only be clicked with a mouse", rule: "Keyboard", part: 5 },
    ],
  },
  {
    path: "/cart",
    depth: 2,
    y: 140,
    from: "/shop",
    pages: 1,
    ms: 700,
    parts: ["nav", "h1", "row", "row", "button"],
    problems: [],
  },
  {
    path: "/journal/:post",
    depth: 2,
    y: 280,
    from: "/journal",
    pages: 4,
    ms: 990,
    parts: ["nav", "h1", "img", "text", "text"],
    problems: [
      { level: "warning", text: "Text contrast 3.9:1, needs 4.5:1", rule: "WCAG 1.4.3 · color-contrast", part: 3 },
    ],
  },
  {
    path: "/checkout",
    depth: 3,
    y: 140,
    from: "/cart",
    pages: 1,
    ms: 1110,
    parts: ["nav", "h1", "field", "field", "button"],
    problems: [
      { level: "error", text: "Card field labelled only by a placeholder", rule: "WCAG 1.3.1 · label", part: 3 },
    ],
  },
];

const COLUMN = 168;
const CARD_W = 140;
const totalPages = ROUTES.reduce((n, r) => n + r.pages, 0);
const errors = ROUTES.flatMap((r) => r.problems).filter((p) => p.level === "error").length;
const warnings = ROUTES.flatMap((r) => r.problems).filter((p) => p.level === "warning").length;

function skeleton(route: Route, big = false): HTMLElement {
  const marked = new Map(route.problems.map((p) => [p.part, p.level]));
  return h(
    "div",
    { className: `skel${big ? " big" : ""}` },
    ...route.parts.map((part, i) => {
      const level = marked.get(i);
      return h("i", { className: `s-${part}${level ? ` bad ${level}` : ""}` });
    }),
  );
}

export function sitemaps(): void {
  const canvas = $("#map-canvas");
  const edges = $<SVGSVGElement>("#map-edges");
  const status = $("#map-status");
  const panel = $("#map-panel");
  const inner = h("div", { className: "map-inner" });
  canvas.append(inner);
  inner.append(edges);

  const cards = new Map<string, HTMLElement>();
  for (const route of ROUTES) {
    const errs = route.problems.filter((p) => p.level === "error").length;
    const warns = route.problems.length - errs;
    const card = h(
      "button",
      {
        type: "button",
        className: `map-card${errs ? " has-error" : warns ? " has-warning" : ""}`,
        title: `Open ${route.path}`,
      },
      h(
        "span",
        { className: "mc-head" },
        h("code", { textContent: route.path }),
        route.problems.length ? h("b", { textContent: String(route.problems.length) }) : "",
      ),
      skeleton(route),
    );
    card.style.left = `${16 + route.depth * COLUMN}px`;
    card.style.top = `${route.y}px`;
    card.addEventListener("click", () => {
      takeOver();
      open(route);
    });
    inner.append(card);
    cards.set(route.path, card);
  }

  const drawEdges = (shown: Set<string>) => {
    edges.replaceChildren();
    for (const route of ROUTES) {
      if (!route.from || !shown.has(route.path)) continue;
      const a = cards.get(route.from)!;
      const b = cards.get(route.path)!;
      const x1 = a.offsetLeft + CARD_W;
      const y1 = a.offsetTop + a.offsetHeight / 2;
      const x2 = b.offsetLeft;
      const y2 = b.offsetTop + b.offsetHeight / 2;
      const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
      const mid = (x1 + x2) / 2;
      path.setAttribute("d", `M${x1} ${y1}C${mid} ${y1} ${mid} ${y2} ${x2} ${y2}`);
      edges.append(path);
    }
  };

  let comment: HTMLElement | null = null;
  /** The page panel: the page large, its problems, and what to do about each. */
  const open = (route: Route) => {
    for (const [path, card] of cards) card.classList.toggle("on", path === route.path);
    const big = skeleton(route, true);
    const list = h(
      "ul",
      { className: "mp-problems" },
      ...route.problems.map((p) => {
        const go = h("span", { className: "pbtn", textContent: "Go to" });
        const say = h("span", { className: "pbtn", textContent: "Comment" });
        const li = h(
          "li",
          { className: p.level },
          h("span", { className: "mp-text" }, h("b", { textContent: p.text }), h("small", { textContent: p.rule })),
          h("span", { className: "mp-actions" }, say, go),
        );
        li.addEventListener("pointerenter", () => big.children[p.part]?.classList.add("focus"));
        li.addEventListener("pointerleave", () => big.children[p.part]?.classList.remove("focus"));
        say.addEventListener("click", () => commented(say));
        return li;
      }),
    );
    panel.replaceChildren(
      h("div", { className: "mp-head" }, h("code", { textContent: route.path })),
      h("p", {
        className: "mp-meta",
        textContent: `${route.pages} ${route.pages === 1 ? "page" : "pages"} · loaded in ${(route.ms / 1000).toFixed(1)} s`,
      }),
      big,
      route.problems.length ? list : h("p", { className: "map-empty", textContent: "No problems found on this page." }),
    );
  };
  const commented = (button: HTMLElement) => {
    button.textContent = "Commented";
    button.classList.add("done");
    comment?.remove();
    comment = h(
      "p",
      { className: "mp-saved" },
      "Pinned to the element on ",
      h("code", { textContent: "shop.example/product/trail-runner-2" }),
    );
    panel.append(comment);
  };

  const stage = new Stage($("#map-app"));
  const leo = stage.person(LEO);

  const reset = () => {
    for (const card of cards.values()) card.classList.remove("in", "reading", "on");
    drawEdges(new Set());
    status.textContent = "";
    status.className = "map-status";
    panel.replaceChildren(h("p", { className: "map-empty", textContent: "Click a page to see its problems." }));
    comment = null;
    leo.hide();
  };
  const showAll = () => {
    for (const card of cards.values()) card.classList.add("in");
    drawEdges(new Set(ROUTES.map((r) => r.path)));
    status.textContent = `${totalPages} pages · ${ROUTES.length} routes · ${errors} errors · ${warnings} warnings`;
    status.className = "map-status done";
  };

  /** The crawl: one route at a time, as the extension reads about a page a second. */
  const crawl = async (ctx: Ctx) => {
    const shown = new Set<string>();
    let pages = 0;
    status.className = "map-status busy";
    for (const route of [...ROUTES].sort((a, b) => a.depth - b.depth)) {
      const card = cards.get(route.path)!;
      card.classList.add("in", "reading");
      shown.add(route.path);
      drawEdges(shown);
      pages += route.pages;
      status.textContent = `Mapping shop.example… ${pages} pages`;
      await ctx.sleep(520);
      card.classList.remove("reading");
    }
    showAll();
  };

  let stopped = false;
  const run = scene(
    $("#site-maps"),
    async (ctx) => {
      reset();
      await ctx.sleep(500);
      await crawl(ctx);
      await ctx.sleep(900);
      const product = ROUTES.find((r) => r.path === "/product/:slug")!;
      await leo.moveTo(ctx, { el: cards.get(product.path)!, x: 0.5, y: 0.4 }, 1100);
      open(product);
      await ctx.sleep(1000);
      const first = $(".mp-problems li", panel);
      await leo.moveTo(ctx, { el: first, x: 0.3 }, 900);
      $(".skel.big", panel).children[product.problems[0]!.part]?.classList.add("focus");
      await ctx.sleep(1200);
      const say = $(".mp-actions .pbtn", first);
      await leo.moveTo(ctx, { el: say }, 700);
      commented(say);
      await ctx.sleep(3600);
      leo.hide();
      await ctx.sleep(1200);
    },
    { gap: 600, reset },
  );
  const takeOver = () => {
    if (stopped) return;
    stopped = true;
    run.stop();
    leo.hide();
    showAll();
  };
}

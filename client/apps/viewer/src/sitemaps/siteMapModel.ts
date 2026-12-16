import type {
  AxeViolation,
  SiteMapFindingResponse,
  SiteMapPageResponse,
  SiteMapRunDetailResponse,
  SkeletonBlock,
} from "@pinmeld/api";

/**
 * A site map run as routes: pages that differ only by an id are one route (`/products/:id`), drawn as one card, with an
 * arrow wherever a page of one route links to a page of another. Pure, and tested in test/siteMapModel.test.ts.
 */

/** How a route is doing: the worst of its pages. */
export type Health = "ok" | "issues" | "leaves" | "broken" | "unvisited";

export type Severity = "error" | "warning" | "info";

export interface Route {
  route: string;
  /** Its pages the crawl visited. */
  pages: SiteMapPageResponse[];
  /** Every address of it seen, visited or only linked to. */
  urls: string[];
  /** Fewest clicks from the start page; for a route only linked to, one more than the pages linking to it. */
  depth: number | null;
  health: Health;
  /** Routes it links to, and that link to it. */
  out: Set<string>;
  in: Set<string>;
  isStart: boolean;
  /** The page drawn for it: the shallowest, which comes with its skeleton. */
  shown: SiteMapPageResponse | null;
  /** Problems on its shown page. */
  counts: Record<Severity, number>;
}

/** Deeper than this counts as hard to find (the server reports it too). */
export const DEEP_CLICKS = 4;

export const HEALTH_LABELS: Record<Health, string> = {
  ok: "Fine",
  issues: "Has problems",
  leaves: "Sends visitors elsewhere",
  broken: "Broken",
  unvisited: "Linked, not visited",
};

export const HEALTH_COLORS: Record<Health, string> = {
  ok: "#30A46C",
  issues: "#E8A100",
  leaves: "#7C8594",
  broken: "#E5484D",
  unvisited: "#A1A1AA",
};

export const SEVERITY_COLORS: Record<Severity, string> = { error: "#E5484D", warning: "#E8A100", info: "#7C8594" };

const RANK: Record<Health, number> = { ok: 0, unvisited: 1, leaves: 2, issues: 3, broken: 4 };

/* ------------------------------------------------------------------ problems on a page */

/** Structure problems the skeleton records, as the server words them (SiteMapFindings.cs). */
export const STRUCTURE: Record<string, { severity: Severity; title: string; detail: string }> = {
  "no-label": {
    severity: "error",
    title: "Form field has no label",
    detail: "Screen readers can't say what to type in it.",
  },
  "placeholder-label": {
    severity: "warning",
    title: "Form field labelled only by its placeholder",
    detail: "The placeholder disappears once someone types, and many screen readers skip it.",
  },
  "no-name": { severity: "error", title: "Button has no name", detail: "Screen readers announce it only as “button”." },
  "no-text": { severity: "error", title: "Link has no text", detail: "Screen readers can't say where it goes." },
  "no-alt": {
    severity: "error",
    title: "Image has no alt text",
    detail: 'Screen readers can\'t describe it. Give decorative images alt="".',
  },
  keyboard: {
    severity: "warning",
    title: "Can't be reached with the keyboard",
    detail: "It looks clickable, but isn't a link or button and has no tabindex.",
  },
  "skipped-level": {
    severity: "warning",
    title: "Heading skips a level",
    detail: "Screen-reader users move between headings by level, so a gap looks like missing content.",
  },
  "empty-heading": {
    severity: "warning",
    title: "Heading is empty",
    detail: "Screen readers announce a heading with nothing in it.",
  },
  "no-h1": { severity: "warning", title: "No main heading (h1)", detail: "A main heading says what the page is." },
  "many-h1": {
    severity: "info",
    title: "More than one main heading (h1)",
    detail: "One h1 makes the page's subject clear.",
  },
  "no-main": {
    severity: "warning",
    title: "No main region",
    detail: "A <main> lets keyboard and screen-reader users skip to the content.",
  },
  "no-lang": {
    severity: "warning",
    title: "Page doesn't say its language",
    detail: "Without lang on <html>, screen readers may use the wrong voice.",
  },
  "no-title": {
    severity: "error",
    title: "Page has no title",
    detail: "Tabs, bookmarks and screen readers name the page by it.",
  },
};

/** What axe-core reports itself, so the skeleton's own check is left out for pages it ran on. */
const AXE_COVERS = new Set([
  "no-label",
  "no-name",
  "no-text",
  "no-alt",
  "skipped-level",
  "empty-heading",
  "no-h1",
  "no-main",
  "no-lang",
  "no-title",
]);

export function impactSeverity(impact: string): Severity {
  return impact === "critical" || impact === "serious" ? "error" : impact === "moderate" ? "warning" : "info";
}

/** One problem on a page, with where it is in the skeleton. */
export interface PageIssue {
  key: string;
  severity: Severity;
  title: string;
  detail: string;
  /** axe's rule id, or the skeleton's problem code. */
  rule: string;
  source: "axe" | "structure";
  link: string | null;
  /** Its elements: their boxes, selectors, tags and a bit of their text, to highlight and to comment on. */
  elements: IssueElement[];
}

export interface IssueElement {
  box: number[] | null;
  selector: string | null;
  tag: string;
  text: string;
}

/** The tag a selector ends with (`main > form > input#q` → input), or from the start of some HTML. */
export function tagOf(selector: string | null, html?: string): string {
  const fromHtml = html?.match(/^<([a-zA-Z][\w-]*)/)?.[1];
  if (fromHtml) return fromHtml.toLowerCase();
  const last = selector?.split(">").at(-1)?.trim() ?? "";
  return last.match(/^([a-zA-Z][\w-]*)/)?.[1]?.toLowerCase() ?? "";
}

/**
 * Everything wrong with a page, most serious first: axe-core's rules, then what the skeleton records that axe doesn't
 * cover (or all of it, when axe couldn't run).
 */
export function pageIssues(page: SiteMapPageResponse): PageIssue[] {
  const issues: PageIssue[] = [];
  for (const v of page.axe ?? []) issues.push(axeIssue(v));

  const axeRan = page.axe !== null && page.axe !== undefined;
  const skeleton = page.skeleton;
  const keep = (code: string) => code in STRUCTURE && !(axeRan && AXE_COVERS.has(code));
  if (skeleton) {
    for (const code of skeleton.issues.filter(keep)) issues.push(structureIssue(code, []));
    const byCode = new Map<string, SkeletonBlock[]>();
    for (const block of skeleton.blocks)
      for (const code of (block.i ?? []).filter(keep)) byCode.set(code, [...(byCode.get(code) ?? []), block]);
    for (const [code, blocks] of byCode)
      issues.push(
        structureIssue(
          code,
          blocks.map((b) => ({ box: b.r, selector: b.s ?? null, tag: tagOf(b.s ?? null), text: b.t ?? "" })),
        ),
      );
  } else if (page.clickables.length > 0) {
    issues.push(
      structureIssue(
        "keyboard",
        page.clickables.map((c) => ({ box: null, selector: null, tag: "", text: c.text })),
      ),
    );
  }
  const order: Record<Severity, number> = { error: 0, warning: 1, info: 2 };
  return issues.sort((a, b) => order[a.severity] - order[b.severity]);
}

function axeIssue(v: AxeViolation): PageIssue {
  return {
    key: `axe:${v.id}`,
    severity: impactSeverity(v.impact),
    title: v.help,
    detail: `${v.impact[0]?.toUpperCase()}${v.impact.slice(1)} · ${v.count} ${v.count === 1 ? "element" : "elements"}`,
    rule: v.id,
    source: "axe",
    link: v.url || null,
    elements: v.nodes.map((n) => ({ box: n.r ?? null, selector: n.s || null, tag: tagOf(n.s, n.html), text: n.html })),
  };
}

function structureIssue(code: string, elements: IssueElement[]): PageIssue {
  const s = STRUCTURE[code]!;
  const many = elements.length > 1 ? ` (${elements.length})` : "";
  return {
    key: `structure:${code}`,
    severity: s.severity,
    title: s.title + many,
    detail: s.detail,
    rule: code,
    source: "structure",
    link: null,
    elements,
  };
}

export function countIssues(page: SiteMapPageResponse): Record<Severity, number> {
  const counts: Record<Severity, number> = { error: 0, warning: 0, info: 0 };
  for (const issue of pageIssues(page)) counts[issue.severity]++;
  return counts;
}

/* ------------------------------------------------------------------ routes */

function healthOf(page: SiteMapPageResponse, origin: string): Health {
  if (page.error || (page.status ?? 0) >= 400) return "broken";
  if (page.finalUrl && !page.finalUrl.startsWith(`${origin}/`) && page.finalUrl !== origin) return "leaves";
  if (page.depth > DEEP_CLICKS) return "issues";
  const counts = countIssues(page);
  if (counts.error + counts.warning > 0) return "issues";
  return "ok";
}

export function buildRoutes(detail: Pick<SiteMapRunDetailResponse, "pages" | "run">): Map<string, Route> {
  const origin = new URL(detail.run.startUrl).origin;
  const routes = new Map<string, Route>();
  const routeOf = (route: string) => {
    let r = routes.get(route);
    if (!r) {
      r = {
        route,
        pages: [],
        urls: [],
        depth: null,
        health: "unvisited",
        out: new Set(),
        in: new Set(),
        isStart: false,
        shown: null,
        counts: { error: 0, warning: 0, info: 0 },
      };
      routes.set(route, r);
    }
    return r;
  };
  const urlsOf = new Map<string, Set<string>>();
  const addUrl = (route: string, url: string) => {
    const set = urlsOf.get(route) ?? new Set<string>();
    urlsOf.set(route, set);
    set.add(url);
  };

  for (const page of detail.pages) {
    const r = routeOf(page.route);
    r.pages.push(page);
    addUrl(page.route, page.url);
    r.depth = r.depth === null ? page.depth : Math.min(r.depth, page.depth);
    if (page.depth === 0) r.isStart = true;
    const h = healthOf(page, origin);
    if (r.health === "unvisited" || RANK[h] > RANK[r.health]) r.health = h;
    if (shows(page, r.shown)) r.shown = page;
  }
  for (const page of detail.pages) {
    for (const link of page.links) {
      const target = routeOf(link.route || link.url);
      addUrl(target.route, link.url);
      if (target.route === page.route) continue;
      routeOf(page.route).out.add(target.route);
      target.in.add(page.route);
    }
  }
  for (const [route, urls] of urlsOf) routeOf(route).urls = [...urls].sort();
  for (const r of routes.values()) finish(r, routes);
  return routes;
}

/** Whether a page is better to draw for its route: one with a skeleton (the server sends the shallowest's), else the shallowest. */
function shows(page: SiteMapPageResponse, current: SiteMapPageResponse | null): boolean {
  if (!current) return true;
  if (!!page.skeleton !== !!current.skeleton) return !!page.skeleton;
  return page.depth < current.depth;
}

/** Counts a route's problems, and gives one only linked to a depth: one more than the pages linking to it. */
function finish(r: Route, routes: Map<string, Route>) {
  if (r.shown) r.counts = countIssues(r.shown);
  if (r.depth !== null) return;
  const from = [...r.in].map((i) => routes.get(i)?.depth).filter((d): d is number => typeof d === "number");
  r.depth = from.length > 0 ? Math.min(...from) + 1 : null;
}

/** Counts for the summary line. */
export function tally(routes: Map<string, Route>): Record<Health, number> {
  const counts: Record<Health, number> = { ok: 0, issues: 0, leaves: 0, broken: 0, unvisited: 0 };
  for (const r of routes.values()) counts[r.health]++;
  return counts;
}

/** Routes whose route, an address or the page's title contains every word of the query, best first. */
export function searchRoutes(routes: Map<string, Route>, query: string): Route[] {
  const words = query.toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length === 0) return [];
  const scored: { r: Route; score: number }[] = [];
  for (const r of routes.values()) {
    const route = r.route.toLowerCase();
    const title = (r.shown?.title ?? "").toLowerCase();
    const hay = [route, title, ...r.urls.map((u) => u.toLowerCase())].join("\n");
    if (!words.every((w) => hay.includes(w))) continue;
    // Matches in the route itself first, then in the title, then only in an address; shorter routes first.
    const score = words.every((w) => route.includes(w)) ? 0 : words.every((w) => title.includes(w)) ? 1 : 2;
    scored.push({ r, score });
  }
  return scored
    .sort((a, b) => a.score - b.score || a.r.route.length - b.r.route.length || a.r.route.localeCompare(b.r.route))
    .map((s) => s.r);
}

/* ------------------------------------------------------------------ the diagram's layout */

export const CARD_WIDTH = 220;
export const CARD_HEIGHT = 290;
const GAP_X = 110;
const GAP_Y = 36;
/** Up to this many cards stand in one column before they wrap into a block of several. */
const MAX_ROWS = 4;

export interface Placed {
  route: string;
  x: number;
  y: number;
  /** The route it's first reached from, on a shortest path; null for the start and for routes nothing links to. */
  parent: string | null;
}

export type SiteMapLayout = "paths" | "columns" | "graph";

/** Maps with more routes than this open as a graph (until someone picks a layout): rows of cards get hard to read. */
export const GRAPH_FROM_ROUTES = 150;

/**
 * Each route's parent on a shortest path from the start: of the routes a click shallower that link to it, the one
 * met first (going band by band, in name order within a band). Null for the start and for routes nothing reaches.
 */
function shortestPathParents(routes: Map<string, Route>): Map<string, string | null> {
  const ordered = [...routes.values()].sort(
    (a, b) => (a.depth ?? Infinity) - (b.depth ?? Infinity) || a.route.localeCompare(b.route),
  );
  const order = new Map<string, number>();
  const parents = new Map<string, string | null>();
  for (const r of ordered) {
    let parent: string | null = null;
    if (!r.isStart && r.depth !== null) {
      for (const i of r.in) {
        if (routes.get(i)?.depth !== r.depth - 1 || !order.has(i)) continue;
        if (parent === null || order.get(i)! < order.get(parent)!) parent = i;
      }
    }
    order.set(r.route, order.size);
    parents.set(r.route, parent);
  }
  return parents;
}

/**
 * Lays routes out along the paths people click: each route sits just right of the page it's first reached from, and
 * its own branches stack below one another, so an arrow runs from a card to the cards beside it. Routes that lead
 * nowhere else gather in a block next to their parent (a few cards wide rather than one endless column), and routes
 * nothing reaches go in a block under the tree.
 */
export function layoutRoutes(routes: Map<string, Route>, layout: SiteMapLayout = "paths"): Placed[] {
  if (layout === "columns") return layoutColumns(routes);
  if (layout === "graph") return []; // laid out by forces as it's drawn (see SiteMapGraph)
  const parents = shortestPathParents(routes);
  const children = new Map<string, string[]>();
  for (const [route, parent] of parents) {
    if (parent === null) continue;
    children.set(parent, [...(children.get(parent) ?? []), route]);
  }
  const STEP_X = CARD_WIDTH + GAP_X;
  const STEP_Y = CARD_HEIGHT + GAP_Y;
  const placed: Placed[] = [];

  /** Places a route's subtree with its card at (x, y); gives the height the subtree takes. */
  const place = (route: string, x: number, y: number): number => {
    placed.push({ route, x, y, parent: parents.get(route) ?? null });
    const kids = (children.get(route) ?? []).sort((a, b) => a.localeCompare(b));
    const branches = kids.filter((k) => (children.get(k)?.length ?? 0) > 0);
    const leaves = kids.filter((k) => (children.get(k)?.length ?? 0) === 0);
    let below = y;
    for (const b of branches) below += place(b, x + STEP_X, below);
    if (leaves.length > 0) {
      // A short run of leaves stays one column; a long one becomes a block about twice as tall as it is wide.
      const cols = leaves.length <= MAX_ROWS ? 1 : Math.min(8, Math.ceil(Math.sqrt(leaves.length / 2)));
      const rows = Math.ceil(leaves.length / cols);
      leaves.forEach((leaf, i) => {
        placed.push({
          route: leaf,
          x: x + STEP_X * (1 + (i % cols)),
          y: below + Math.floor(i / cols) * STEP_Y,
          parent: route,
        });
      });
      below += rows * STEP_Y;
    }
    return Math.max(STEP_Y, below - y);
  };

  const roots = [...routes.values()]
    .filter((r) => parents.get(r.route) === null)
    .sort((a, b) => Number(b.isStart) - Number(a.isStart) || a.route.localeCompare(b.route));
  let y = 0;
  const loose: string[] = [];
  for (const r of roots) {
    if (!r.isStart && !children.has(r.route)) loose.push(r.route);
    else y += place(r.route, 0, y);
  }
  if (loose.length > 0) {
    // Leave a gap a card tall between the tree and what nothing reaches.
    if (y > 0) y += STEP_Y / 2;
    const cols = Math.max(MAX_ROWS, Math.ceil(Math.sqrt(loose.length * 2)));
    loose.forEach((route, i) => {
      placed.push({ route, x: (i % cols) * STEP_X, y: y + Math.floor(i / cols) * STEP_Y, parent: null });
    });
  }
  return placed;
}

/**
 * The older layout: one band per click from the start, cards in it in the order of the cards that lead to them,
 * wrapping into more columns when a band is tall.
 */
function layoutColumns(routes: Map<string, Route>): Placed[] {
  const parents = shortestPathParents(routes);
  const byDepth = new Map<number, Route[]>();
  const unreached: Route[] = [];
  for (const r of routes.values()) {
    if (r.depth === null) unreached.push(r);
    else byDepth.set(r.depth, [...(byDepth.get(r.depth) ?? []), r]);
  }
  const depths = [...byDepth.keys()].sort((a, b) => a - b);
  if (unreached.length > 0) byDepth.set((depths.at(-1) ?? -1) + 1, unreached);
  const bands = [...byDepth.keys()].sort((a, b) => a - b);

  const order = new Map<string, number>();
  const placed: Placed[] = [];
  let column = 0;
  for (const depth of bands) {
    const band = byDepth
      .get(depth)!
      .map((r) => ({ r, parent: parents.get(r.route) ?? null }))
      .sort(
        (a, b) =>
          (a.parent === null ? -1 : (order.get(a.parent) ?? -1)) -
            (b.parent === null ? -1 : (order.get(b.parent) ?? -1)) || a.r.route.localeCompare(b.r.route),
      );
    const columns = Math.max(1, Math.ceil(band.length / MAX_ROWS));
    const rows = Math.ceil(band.length / columns);
    band.forEach(({ r, parent }, i) => {
      order.set(r.route, order.size);
      placed.push({
        route: r.route,
        x: (column + Math.floor(i / rows)) * (CARD_WIDTH + GAP_X),
        y: (i % rows) * (CARD_HEIGHT + GAP_Y),
        parent,
      });
    });
    column += columns;
  }
  return placed;
}

/** The diagram's arrows: the shortest-path tree, or every link between routes. */
export function routeEdges(
  routes: Map<string, Route>,
  placed: Placed[],
  all: boolean,
): { id: string; source: string; target: string; tree: boolean }[] {
  const tree = new Set(placed.filter((p) => p.parent).map((p) => `${p.parent}→${p.route}`));
  if (!all) return [...tree].map((id) => ({ id, source: id.split("→")[0]!, target: id.split("→")[1]!, tree: true }));
  return [...routes.values()].flatMap((r) =>
    [...r.out].map((target) => {
      const id = `${r.route}→${target}`;
      return { id, source: r.route, target, tree: tree.has(id) };
    }),
  );
}

/* ------------------------------------------------------------------ the report */

export interface Report {
  pages: number;
  routes: number;
  bySeverity: Record<Severity, number>;
  /** Pages axe-core checked, and couldn't. */
  checked: number;
  unchecked: number;
  /** axe's rules, most pages first. */
  rules: SiteMapFindingResponse[];
  structure: SiteMapFindingResponse[];
  /** Pages with the most problems. */
  worst: { page: SiteMapPageResponse; counts: Record<Severity, number> }[];
  slowest: SiteMapPageResponse[];
  /** Load time across pages that reported one. */
  medianLoad: number | null;
}

export function buildReport(detail: SiteMapRunDetailResponse, routes: Map<string, Route>): Report {
  const bySeverity: Record<Severity, number> = { error: 0, warning: 0, info: 0 };
  for (const f of detail.findings) bySeverity[f.severity]++;
  const loads = detail.pages
    .map((p) => p.timing?.load)
    .filter((l): l is number => typeof l === "number")
    .sort((a, b) => a - b);
  const worst = detail.pages
    .map((page) => ({ page, counts: countIssues(page) }))
    .filter((w) => w.counts.error + w.counts.warning > 0)
    .sort((a, b) => b.counts.error - a.counts.error || b.counts.warning - a.counts.warning)
    .slice(0, 8);
  return {
    pages: detail.pages.length,
    routes: [...routes.values()].filter((r) => r.pages.length > 0).length,
    bySeverity,
    checked: detail.pages.filter((p) => p.axe).length,
    unchecked: detail.pages.filter((p) => !p.axe && !p.error).length,
    rules: detail.findings.filter((f) => f.kind === "accessibility"),
    structure: detail.findings.filter((f) => f.kind === "structure"),
    worst,
    slowest: detail.pages
      .filter((p) => typeof p.timing?.load === "number")
      .sort((a, b) => (b.timing?.load ?? 0) - (a.timing?.load ?? 0))
      .slice(0, 5),
    medianLoad: loads.length > 0 ? (loads[Math.floor(loads.length / 2)] ?? null) : null,
  };
}

/* ------------------------------------------------------------------ comparing runs */

/** Findings about many pages are the same finding however its first page changes; others are about their page. */
function findingKey(f: SiteMapFindingResponse): string {
  return ["accessibility", "structure", "keyboard", "feature"].includes(f.kind)
    ? `${f.kind}|${f.rule ?? f.title}${f.siteWide ? "|site-wide" : ""}`
    : `${f.kind}|${f.rule ?? f.title}|${f.url ?? ""}`;
}

const isBroken = (p: SiteMapPageResponse) => !!p.error || (p.status ?? 0) >= 400;

export interface Comparison {
  routesAdded: string[];
  routesGone: string[];
  newlyBroken: SiteMapPageResponse[];
  fixed: SiteMapPageResponse[];
  newFindings: SiteMapFindingResponse[];
  resolvedFindings: SiteMapFindingResponse[];
}

/** What changed from an earlier run to a later one. */
export function compareRuns(
  earlier: Pick<SiteMapRunDetailResponse, "pages" | "findings">,
  later: Pick<SiteMapRunDetailResponse, "pages" | "findings">,
): Comparison {
  const routesBefore = new Set(earlier.pages.map((p) => p.route));
  const routesAfter = new Set(later.pages.map((p) => p.route));
  const before = new Map(earlier.pages.map((p) => [p.url, p]));
  const after = new Map(later.pages.map((p) => [p.url, p]));
  const keysBefore = new Set(earlier.findings.map(findingKey));
  const keysAfter = new Set(later.findings.map(findingKey));
  return {
    routesAdded: [...routesAfter].filter((r) => !routesBefore.has(r)).sort(),
    routesGone: [...routesBefore].filter((r) => !routesAfter.has(r)).sort(),
    newlyBroken: later.pages.filter((p) => isBroken(p) && before.has(p.url) && !isBroken(before.get(p.url)!)),
    fixed: earlier.pages.filter((p) => isBroken(p) && after.has(p.url) && !isBroken(after.get(p.url)!)),
    newFindings: later.findings.filter((f) => !keysBefore.has(findingKey(f))),
    resolvedFindings: earlier.findings.filter((f) => !keysAfter.has(findingKey(f))),
  };
}

/** Where a route's last part sits: the route before it, and whether it's a placeholder. */
export function lastPart(route: string): { parent: string; part: string; placeholder: boolean } | null {
  const path = route.split("#")[0] ?? route;
  const segments = path.split("/");
  const part = segments.at(-1) ?? "";
  if (segments.length < 2 || !part) return null;
  return {
    parent: segments.length === 2 ? "/" : segments.slice(0, -1).join("/"),
    part,
    placeholder: part.includes(":"),
  };
}

/** The most addresses offered for a page. */
const MAX_ADDRESSES = 10;

/**
 * The full addresses a page was found at: pages are kept without their query (`/watch`), but links reached them with
 * one (`/watch?v=1`, `/watch?v=2`), which some pages need to show anything. From every link to the page in the run, and
 * the map's start address when this is its start page. Empty when no link to it had a query.
 */
export function pageAddresses(pageUrl: string, routes: Iterable<Route>, startUrl: string): string[] {
  const found = new Set<string>();
  try {
    const start = new URL(startUrl);
    if (start.search && start.origin + start.pathname === pageUrl) found.add(start.href);
  } catch {
    // Not an address: nothing to add.
  }
  for (const route of routes) {
    for (const page of route.pages) {
      for (const link of page.links) {
        if (link.url !== pageUrl || !link.opens) continue;
        for (const open of link.opens) {
          if (found.size >= MAX_ADDRESSES) return [...found];
          found.add(open);
        }
      }
    }
  }
  return [...found];
}

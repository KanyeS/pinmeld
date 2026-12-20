import type { Route } from "./siteMapModel";

/** Where each route goes on the map: by path, in columns or as a graph, and the lines between them. */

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

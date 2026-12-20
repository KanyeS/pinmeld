/**
 * Where a board's arrows go: straight from card to card when nothing is in the way, otherwise bent round the cards
 * between them, so an arrow never crosses a card it isn't about. Used on screen and in the exported pictures. Pure, and
 * unit-tested in test/boardRouting.test.ts.
 */

export interface Pt {
  x: number;
  y: number;
}

/** A point on an arrow's way; a turn also has how far from it the line may start to curve without nearing the card. */
export interface RoutePoint extends Pt {
  curve?: number;
}

/** A card as it's drawn, in board coordinates. */
export interface RouteBox extends Pt {
  id: string;
  w: number;
  h: number;
  /** A drawn line or pen stroke: arrows may join it, and may cross it. */
  mark?: boolean | undefined;
}

/** Drawn lines, arrows and pen strokes are marks on the board rather than cards: other arrows may cross them. */
export const isMark = (kind: string) => kind === "line" || kind === "arrow" || kind === "draw";

/** Something to join: an arrow's id and the cards at its ends. */
export interface RouteEdge {
  id: string;
  from: string;
  to: string;
}

/** How far from a card an arrow turns, where there's room; between closer cards, it goes down the middle. */
const CLEARANCE = 14;
/** The least room kept, for cards that touch or overlap. */
const LEAST_CLEARANCE = 2;
/** Corners looked at for one arrow before giving up on it (only a board packed solid gets near this). */
const MAX_CORNERS = 4000;

interface Obstacle extends RouteBox {
  index: number;
  /** The room kept around it. */
  pad: number;
}

const centre = (b: RouteBox): Pt => ({ x: b.x + b.w / 2, y: b.y + b.h / 2 });

function contains(outer: RouteBox, inner: RouteBox): boolean {
  return (
    inner.x >= outer.x - 1 &&
    inner.y >= outer.y - 1 &&
    inner.x + inner.w <= outer.x + outer.w + 1 &&
    inner.y + inner.h <= outer.y + outer.h + 1
  );
}

/** The part of a→b strictly inside the box grown by `grow`, as fractions of the way along; null if it misses. */
function crossing(a: Pt, b: Pt, box: RouteBox, grow: number): [number, number] | null {
  let enter = 0;
  let leave = 1;
  const clip = (from: number, delta: number, min: number, max: number) => {
    if (Math.abs(delta) < 1e-9) return from > min && from < max;
    const t1 = (min - from) / delta;
    const t2 = (max - from) / delta;
    enter = Math.max(enter, Math.min(t1, t2));
    leave = Math.min(leave, Math.max(t1, t2));
    return enter < leave;
  };
  if (!clip(a.x, b.x - a.x, box.x - grow, box.x + box.w + grow)) return null;
  if (!clip(a.y, b.y - a.y, box.y - grow, box.y + box.h + grow)) return null;
  return [enter, leave];
}

/** Whether a line through these points crosses the box itself. */
export function crossesBox(points: readonly Pt[], box: RouteBox): boolean {
  return points.some((p, i) => i > 0 && crossing(points[i - 1]!, p, box, 0) !== null);
}

/** Where the line from a box's centre towards a point leaves the box. */
function edgePoint(box: RouteBox, toward: Pt): Pt {
  const c = centre(box);
  const dx = toward.x - c.x;
  const dy = toward.y - c.y;
  if (dx === 0 && dy === 0) return c;
  const scale = 1 / Math.max(Math.abs(dx) / (box.w / 2 || 1), Math.abs(dy) / (box.h / 2 || 1));
  return { x: c.x + dx * scale, y: c.y + dy * scale };
}

/** The cards in a grid of cells, so a line is only checked against the ones near it. */
class Obstacles {
  readonly all: Obstacle[];
  readonly byId: Map<string, Obstacle>;
  private readonly cells: number[][];
  private readonly left: number;
  private readonly top: number;
  private readonly size: number;
  private readonly columns: number;
  private readonly rows: number;
  private readonly seen: Uint32Array;
  private stamp = 0;

  constructor(boxes: readonly RouteBox[]) {
    this.all = boxes.map((b, index) => ({
      id: b.id,
      x: b.x,
      y: b.y,
      w: b.w,
      h: b.h,
      mark: b.mark,
      index,
      pad: CLEARANCE,
    }));
    this.byId = new Map(this.all.map((o) => [o.id, o]));
    this.seen = new Uint32Array(this.all.length);
    let [left, top, right, bottom] = [Infinity, Infinity, -Infinity, -Infinity];
    for (const o of this.all) {
      left = Math.min(left, o.x - CLEARANCE);
      top = Math.min(top, o.y - CLEARANCE);
      right = Math.max(right, o.x + o.w + CLEARANCE);
      bottom = Math.max(bottom, o.y + o.h + CLEARANCE);
    }
    this.left = left;
    this.top = top;
    this.size = Math.max(200, (right - left) / 100, (bottom - top) / 100) || 200;
    this.columns = this.all.length ? Math.floor((right - left) / this.size) + 1 : 0;
    this.rows = this.all.length ? Math.floor((bottom - top) / this.size) + 1 : 0;
    this.cells = Array.from({ length: this.columns * this.rows }, () => []);
    for (const o of this.all) {
      if (o.mark) continue;
      const [c0, c1] = [this.column(o.x - CLEARANCE), this.column(o.x + o.w + CLEARANCE)];
      const [r0, r1] = [this.row(o.y - CLEARANCE), this.row(o.y + o.h + CLEARANCE)];
      for (let r = r0; r <= r1; r++) for (let c = c0; c <= c1; c++) this.cells[r * this.columns + c]!.push(o.index);
    }
    for (const o of this.all) if (!o.mark) o.pad = this.roomFor(o);
  }

  private column = (x: number) => Math.min(this.columns - 1, Math.max(0, Math.floor((x - this.left) / this.size)));
  private row = (y: number) => Math.min(this.rows - 1, Math.max(0, Math.floor((y - this.top) / this.size)));

  /** Half the gap to the nearest card, so there's always a way between two cards that don't touch. */
  private roomFor(o: Obstacle): number {
    let room = CLEARANCE;
    for (let r = this.row(o.y - CLEARANCE); r <= this.row(o.y + o.h + CLEARANCE); r++)
      for (let c = this.column(o.x - CLEARANCE); c <= this.column(o.x + o.w + CLEARANCE); c++)
        for (const i of this.cells[r * this.columns + c]!) {
          const b = this.all[i]!;
          if (b === o || contains(o, b) || contains(b, o)) continue;
          const gap = Math.max(b.x - o.x - o.w, o.x - b.x - b.w, b.y - o.y - o.h, o.y - b.y - b.h);
          room = Math.min(room, Math.max(LEAST_CLEARANCE, gap / 2));
        }
    return room;
  }

  /** The first card a→b comes too close to, leaving out those in `except`. */
  firstHit(a: Pt, b: Pt, except: ReadonlySet<number>): Obstacle | null {
    const stamp = ++this.stamp;
    let best: Obstacle | null = null;
    let bestAt = Infinity;
    const c0 = this.column(Math.min(a.x, b.x));
    const c1 = this.column(Math.max(a.x, b.x));
    const slope = b.x === a.x ? 0 : (b.y - a.y) / (b.x - a.x);
    for (let c = c0; c <= c1; c++) {
      let [y0, y1] = [a.y, b.y];
      if (c0 !== c1) {
        // Only the rows the line passes in this column of cells.
        const within = (x: number) => Math.min(Math.max(a.x, b.x), Math.max(Math.min(a.x, b.x), x));
        y0 = a.y + slope * (within(this.left + c * this.size) - a.x);
        y1 = a.y + slope * (within(this.left + (c + 1) * this.size) - a.x);
      }
      for (let r = this.row(Math.min(y0, y1)); r <= this.row(Math.max(y0, y1)); r++) {
        for (const i of this.cells[r * this.columns + c]!) {
          if (this.seen[i] === stamp) continue;
          this.seen[i] = stamp;
          if (except.has(i)) continue;
          const o = this.all[i]!;
          // A hair inside the room kept, so a line may run along it from corner to corner.
          const at = crossing(a, b, o, o.pad - 0.5);
          if (at && at[0] < bestAt) {
            best = o;
            bestAt = at[0];
          }
        }
      }
    }
    return best;
  }

  /** Whether a label here would cover a card (a column or frame around it isn't covered by it). */
  covered(box: RouteBox): boolean {
    if (!this.columns) return false;
    for (let r = this.row(box.y); r <= this.row(box.y + box.h); r++)
      for (let c = this.column(box.x); c <= this.column(box.x + box.w); c++)
        for (const i of this.cells[r * this.columns + c]!) {
          const o = this.all[i]!;
          const apart = o.x >= box.x + box.w || box.x >= o.x + o.w || o.y >= box.y + box.h || box.y >= o.y + o.h;
          if (!apart && !this.holds(o)) return true;
        }
    return false;
  }

  /** Whether other cards sit in this one, as in a column or frame. */
  private holds(o: Obstacle): boolean {
    this.holders ??= new Set(
      this.all.filter((a) => this.all.some((b) => a !== b && contains(a, b))).map((a) => a.index),
    );
    return this.holders.has(o.index);
  }
  private holders?: Set<number>;

  /** The cards whose kept room a point is in. */
  around(p: Pt): Obstacle[] {
    if (!this.columns) return [];
    return this.cells[this.row(p.y) * this.columns + this.column(p.x)]!.flatMap((i) => {
      const o = this.all[i]!;
      const g = o.pad - 0.5;
      return p.x > o.x - g && p.x < o.x + o.w + g && p.y > o.y - g && p.y < o.y + o.h + g ? [o] : [];
    });
  }
}

/** A smallest-first queue. */
class Queue<T> {
  private items: { at: number; value: T }[] = [];

  push(at: number, value: T): void {
    const items = this.items;
    let i = items.push({ at, value }) - 1;
    while (i > 0) {
      const up = (i - 1) >> 1;
      if (items[up]!.at <= items[i]!.at) break;
      [items[up], items[i]] = [items[i]!, items[up]!];
      i = up;
    }
  }

  pop(): T | undefined {
    const items = this.items;
    const first = items[0];
    const last = items.pop();
    if (!first || !last) return undefined;
    if (items.length) {
      items[0] = last;
      for (let i = 0; ; ) {
        const l = 2 * i + 1;
        let least = i;
        if (l < items.length && items[l]!.at < items[least]!.at) least = l;
        if (l + 1 < items.length && items[l + 1]!.at < items[least]!.at) least = l + 1;
        if (least === i) break;
        [items[least], items[i]] = [items[i]!, items[least]!];
        i = least;
      }
    }
    return first.value;
  }
}

interface Step {
  key: number;
  at: RoutePoint;
  cost: number;
  previous: Step | null;
}

function cornerOf(o: Obstacle, n: number): RoutePoint {
  return {
    curve: o.pad,
    x: n & 1 ? o.x + o.w + o.pad : o.x - o.pad,
    y: n & 2 ? o.y + o.h + o.pad : o.y - o.pad,
  };
}

const distance = (a: Pt, b: Pt) => Math.hypot(a.x - b.x, a.y - b.y);

/**
 * A short way from one point to another, turning only at cards' corners (A*). From each corner it tries the goal, then the
 * corners of whatever was in the way, and of whatever was in the way of those. Null if the cards leave no way through.
 * The cards it turns at are added to `met` (with no way through, every card it tried).
 */
function wayRound(
  obstacles: Obstacles,
  start: Pt,
  goal: Pt,
  except: ReadonlySet<number>,
  met: Set<number>,
): RoutePoint[] | null {
  const GOAL = -1;
  const queue = new Queue<Step>();
  const best = new Map<number, number>();
  const done = new Set<number>();
  const hits = new Set<number>();
  queue.push(0, { key: -2, at: start, cost: 0, previous: null });
  for (let step = queue.pop(); step; step = queue.pop()) {
    if (done.has(step.key)) continue;
    done.add(step.key);
    if (step.key === GOAL) {
      const points: RoutePoint[] = [];
      for (let s: Step | null = step; s; s = s.previous) {
        points.unshift(s.at);
        if (s.key >= 0) met.add(s.key >> 2);
      }
      return points;
    }
    if (done.size > MAX_CORNERS) break;
    const from = step;
    const tried = new Set<number>();
    const ahead: { key: number; at: RoutePoint }[] = [{ key: GOAL, at: goal }];
    for (let next = ahead.pop(); next; next = ahead.pop()) {
      const hit = obstacles.firstHit(from.at, next.at, except);
      if (hit) {
        if (tried.has(hit.index)) continue;
        tried.add(hit.index);
        hits.add(hit.index);
        for (let n = 0; n < 4; n++) {
          const key = hit.index * 4 + n;
          if (!done.has(key)) ahead.push({ key, at: cornerOf(hit, n) });
        }
        continue;
      }
      const cost = from.cost + distance(from.at, next.at);
      if (cost >= (best.get(next.key) ?? Infinity)) continue;
      best.set(next.key, cost);
      queue.push(cost + distance(next.at, goal), { key: next.key, at: next.at, cost, previous: from });
    }
  }
  for (const i of hits) met.add(i);
  return null;
}

/** A spot on a card that no card on top of it covers, as near its middle as there is; its middle if it's all covered. */
function anchorOf(obstacles: Obstacles, box: Obstacle, except: ReadonlySet<number>): Pt {
  const free = (p: Pt) => obstacles.around(p).every((o) => except.has(o.index));
  const middle = centre(box);
  if (free(middle)) return middle;
  const spots: Pt[] = [];
  for (let i = 1; i < 10; i++)
    for (let j = 1; j < 10; j++) spots.push({ x: box.x + (box.w * i) / 10, y: box.y + (box.h * j) / 10 });
  spots.sort((a, b) => distance(a, middle) - distance(b, middle));
  return spots.find(free) ?? middle;
}

/** The part of a line between two cards: from where it last leaves the first to where it first meets the second. */
function trim(points: RoutePoint[], from: RouteBox, to: RouteBox): RoutePoint[] | null {
  const along = (i: number, t: number): Pt => {
    const [a, b] = [points[i]!, points[i + 1]!];
    return { x: a.x + (b.x - a.x) * t, y: a.y + (b.y - a.y) * t };
  };
  let start: { i: number; t: number } | null = null;
  for (let i = points.length - 2; i >= 0 && !start; i--) {
    const at = crossing(points[i]!, points[i + 1]!, from, 0);
    if (at) start = { i, t: at[1] };
  }
  if (!start) return null;
  for (let i = start.i; i < points.length - 1; i++) {
    const at = crossing(points[i]!, points[i + 1]!, to, 0);
    if (!at) continue;
    if (i === start.i && at[0] <= start.t) return null; // the cards overlap
    return [along(start.i, start.t), ...points.slice(start.i + 1, i + 1), along(i, at[0])];
  }
  return null;
}

/** From a column or frame to something in it (or back): straight in from whichever side is clear, the nearest first. */
function fromContainer(obstacles: Obstacles, outer: Obstacle, inner: Obstacle): Pt[] {
  const c = centre(inner);
  const ways: [Pt, Pt][] = [
    [
      { x: outer.x, y: c.y },
      { x: inner.x, y: c.y },
    ],
    [
      { x: outer.x + outer.w, y: c.y },
      { x: inner.x + inner.w, y: c.y },
    ],
    [
      { x: c.x, y: outer.y },
      { x: c.x, y: inner.y },
    ],
    [
      { x: c.x, y: outer.y + outer.h },
      { x: c.x, y: inner.y + inner.h },
    ],
  ];
  ways.sort((a, b) => distance(...a) - distance(...b));
  const except = new Set([outer.index, inner.index]);
  for (const o of obstacles.all) if (contains(o, outer)) except.add(o.index);
  return ways.find(([a, b]) => !obstacles.firstHit(a, b, except)) ?? ways[0]!;
}

function route(obstacles: Obstacles, from: Obstacle, to: Obstacle, met: Set<number>): RoutePoint[] {
  if (from !== to && contains(from, to)) return fromContainer(obstacles, from, to);
  if (from !== to && contains(to, from)) return fromContainer(obstacles, to, from).reverse();
  // Columns and frames around either card, and what's inside either one, aren't in the way.
  const except = new Set([from.index, to.index]);
  for (const o of obstacles.all)
    if (contains(o, from) || contains(o, to) || contains(from, o) || contains(to, o)) except.add(o.index);

  const straight = [edgePoint(from, centre(to)), edgePoint(to, centre(from))];
  const start = anchorOf(obstacles, from, except);
  const goal = anchorOf(obstacles, to, except);
  // Cards right on top of an end can't be avoided: the arrow has to come out from under them.
  for (const p of [start, goal])
    for (const o of obstacles.around(p)) {
      met.add(o.index);
      except.add(o.index);
    }
  const points = wayRound(obstacles, start, goal, except, met);
  return (points && trim(points, from, to)) ?? straight;
}

/**
 * Keeps a board's arrows routed as cards move: only the arrows a change could matter to are worked out again, so
 * dragging one card on a big board stays smooth.
 */
export class Router {
  private obstacles = new Obstacles([]);
  private known = new Map<string, { from: string; to: string; points: RoutePoint[]; met: Set<string> }>();

  /** The way each arrow goes, by its id. An arrow whose way hasn't changed keeps the very same array. */
  update(boxes: readonly RouteBox[], edges: readonly RouteEdge[]): Map<string, RoutePoint[]> {
    const before = this.obstacles;
    const now = new Obstacles(boxes);
    this.obstacles = now;
    const changed = new Set<string>();
    const moved: Obstacle[] = [];
    for (const o of now.all) {
      const was = before.byId.get(o.id);
      if (
        was &&
        was.mark === o.mark &&
        was.x === o.x &&
        was.y === o.y &&
        was.w === o.w &&
        was.h === o.h &&
        was.pad === o.pad
      )
        continue;
      changed.add(o.id);
      if (!o.mark) moved.push(o);
    }
    for (const o of before.all) if (!now.byId.has(o.id)) changed.add(o.id);

    const next: typeof this.known = new Map();
    const routes = new Map<string, RoutePoint[]>();
    for (const e of edges) {
      const from = now.byId.get(e.from);
      const to = now.byId.get(e.to);
      if (!from || !to) continue;
      let known = this.known.get(e.id);
      const stands =
        known &&
        known.from === e.from &&
        known.to === e.to &&
        !changed.has(e.from) &&
        !changed.has(e.to) &&
        ![...known.met].some((id) => changed.has(id)) &&
        !moved.some((o) => known!.points.some((p, i) => i > 0 && crossing(known!.points[i - 1]!, p, o, o.pad - 0.5)));
      if (!known || !stands) {
        const met = new Set<number>();
        const points = route(now, from, to, met);
        known = { from: e.from, to: e.to, points, met: new Set([...met].map((i) => now.all[i]!.id)) };
      }
      next.set(e.id, known);
      routes.set(e.id, known.points);
    }
    this.known = next;
    return routes;
  }

  /**
   * Where along its way an arrow's label goes: halfway if it covers no card there, otherwise the nearest place to halfway
   * where it doesn't (halfway if there's none).
   */
  labelAt(points: readonly Pt[], size: { w: number; h: number }): Pt {
    for (const off of [0, 0.08, 0.16, 0.24, 0.32, 0.4])
      for (const fraction of off ? [0.5 - off, 0.5 + off] : [0.5]) {
        const at = pointAlong(points, fraction);
        if (!this.obstacles.covered({ id: "", x: at.x - size.w / 2, y: at.y - size.h / 2, ...size })) return at;
      }
    return pointAlong(points, 0.5);
  }
}

/* ------------------------------------------------------------------ drawing a route */

const f = (n: number) => Math.round(n * 10) / 10;

/** A route as an SVG path, its turns rounded. A turn's curve stays within the room kept around the card it turns at. */
export function routePath(points: readonly RoutePoint[]): string {
  if (points.length < 2) return "";
  let d = `M ${f(points[0]!.x)} ${f(points[0]!.y)}`;
  for (let i = 1; i < points.length - 1; i++) {
    const [before, at, after] = [points[i - 1]!, points[i]!, points[i + 1]!];
    const toward = (p: Pt) => {
      const length = distance(at, p);
      const t = length ? Math.min(at.curve ?? 0, length / 2) / length : 0;
      return { x: at.x + (p.x - at.x) * t, y: at.y + (p.y - at.y) * t };
    };
    const [a, b] = [toward(before), toward(after)];
    d += ` L ${f(a.x)} ${f(a.y)} Q ${f(at.x)} ${f(at.y)} ${f(b.x)} ${f(b.y)}`;
  }
  const end = points[points.length - 1]!;
  return `${d} L ${f(end.x)} ${f(end.y)}`;
}

/** The point a fraction of the way along a route. */
export function pointAlong(points: readonly Pt[], fraction: number): Pt {
  let left = points.reduce((sum, p, i) => (i ? sum + distance(points[i - 1]!, p) : 0), 0) * fraction;
  for (let i = 1; i < points.length; i++) {
    const [a, b] = [points[i - 1]!, points[i]!];
    const length = distance(a, b);
    if (left <= length && length > 0)
      return { x: a.x + ((b.x - a.x) * left) / length, y: a.y + ((b.y - a.y) * left) / length };
    left -= length;
  }
  return points[points.length - 1]!;
}

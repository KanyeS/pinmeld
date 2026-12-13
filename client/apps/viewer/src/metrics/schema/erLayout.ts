import {
  forceCollide,
  forceLink,
  forceManyBody,
  forceSimulation,
  forceX,
  forceY,
  type SimulationNodeDatum,
} from "d3-force";

/** What the layout needs of a table. */
export interface ErTable {
  key: string;
  columns: { name: string; type: string; primaryKey: boolean }[];
}

/** What the layout needs of a relation. */
export interface ErRelation {
  id: string;
  from: string;
  fromColumns: string[];
  to: string;
  toColumns: string[];
  kind: string;
}

export interface ErBox {
  key: string;
  x: number;
  y: number;
  w: number;
  h: number;
  /** The columns drawn, in order; the rest are summed up in a last line. */
  shown: string[];
  more: number;
}

export interface ErLine {
  id: string;
  kind: string;
  /** From the referring column (the "many" end) to the referred one (the "one" end). */
  x1: number;
  y1: number;
  x2: number;
  y2: number;
  /** Which way each end leaves its box: 1 right, -1 left. */
  out1: 1 | -1;
  out2: 1 | -1;
}

export interface ErLayout {
  boxes: ErBox[];
  lines: ErLine[];
  width: number;
  height: number;
}

export const HEADER = 30;
export const ROW = 20;
export const MAX_ROWS = 12;
const PAD = 24;

/** A box's width from its longest line (monospace-ish, so a fixed width per character is near enough). */
function boxWidth(table: ErTable): number {
  const longest = Math.max(
    table.key.length * 7.5,
    ...table.columns.map((c) => (c.name.length + c.type.length) * 6.6 + 40),
  );
  return Math.round(Math.min(320, Math.max(170, longest + 24)));
}

/** The columns a box shows: those in relations first after the keys, so lines meet a row, then the rest in order. */
function shownColumns(table: ErTable, related: Set<string>): { shown: string[]; more: number } {
  const keys = table.columns.filter((c) => c.primaryKey).map((c) => c.name);
  const linked = table.columns.filter((c) => !c.primaryKey && related.has(c.name)).map((c) => c.name);
  const rest = table.columns.filter((c) => !c.primaryKey && !related.has(c.name)).map((c) => c.name);
  const order = [...keys, ...linked, ...rest];
  const keep = new Set(order.length > MAX_ROWS ? order.slice(0, MAX_ROWS - 1) : order);
  // In the table's own order, so it reads as the database has it.
  return { shown: table.columns.filter((c) => keep.has(c.name)).map((c) => c.name), more: order.length - keep.size };
}

interface Body extends SimulationNodeDatum {
  key: string;
  w: number;
  h: number;
}

/**
 * Lays tables out as boxes with d3-force: related tables pull together, every box keeps clear of the others. Starts from a
 * grid in key order, so the same schema gets the same picture.
 */
export function layoutEr(tables: ErTable[], relations: ErRelation[]): ErLayout {
  const keys = new Set(tables.map((t) => t.key));
  const lines = relations.filter((r) => keys.has(r.from) && keys.has(r.to) && r.from !== r.to);
  const related = new Map<string, Set<string>>();
  for (const r of lines) {
    for (const [table, columns] of [
      [r.from, r.fromColumns],
      [r.to, r.toColumns],
    ] as const) {
      const set = related.get(table) ?? new Set<string>();
      for (const c of columns) set.add(c);
      related.set(table, set);
    }
  }

  const sorted = [...tables].sort((a, b) => a.key.localeCompare(b.key));
  const across = Math.max(1, Math.ceil(Math.sqrt(sorted.length)));
  const shown = new Map(sorted.map((t) => [t.key, shownColumns(t, related.get(t.key) ?? new Set())]));
  const bodies: Body[] = sorted.map((t, i) => {
    const s = shown.get(t.key)!;
    const w = boxWidth(t);
    const h = HEADER + ROW * (s.shown.length + (s.more ? 1 : 0)) + 8;
    return { key: t.key, w, h, x: (i % across) * 340, y: Math.floor(i / across) * 300 };
  });
  const byKey = new Map(bodies.map((b) => [b.key, b]));

  if (bodies.length > 1) {
    const simulation = forceSimulation(bodies)
      .force(
        "link",
        forceLink(lines.map((r) => ({ source: byKey.get(r.from)!, target: byKey.get(r.to)! }))).distance(
          (l) => ((l.source as Body).w + (l.target as Body).w) / 2 + 90,
        ),
      )
      .force("charge", forceManyBody().strength(-900))
      .force("collide", forceCollide<Body>((b) => Math.hypot(b.w, b.h) / 2 + 24).iterations(2))
      .force("x", forceX(0).strength(0.04))
      .force("y", forceY(0).strength(0.06))
      .stop();
    simulation.tick(300);
  }

  const minX = Math.min(...bodies.map((b) => (b.x ?? 0) - b.w / 2));
  const minY = Math.min(...bodies.map((b) => (b.y ?? 0) - b.h / 2));
  const boxes: ErBox[] = bodies.map((b) => ({
    key: b.key,
    x: Math.round((b.x ?? 0) - b.w / 2 - minX + PAD),
    y: Math.round((b.y ?? 0) - b.h / 2 - minY + PAD),
    w: b.w,
    h: b.h,
    ...shown.get(b.key)!,
  }));
  const boxOf = new Map(boxes.map((b) => [b.key, b]));
  const rowY = (box: ErBox, column: string | undefined) => {
    const i = column ? box.shown.indexOf(column) : -1;
    return box.y + (i < 0 ? HEADER / 2 : HEADER + ROW * i + ROW / 2 + 4);
  };

  return {
    boxes,
    lines: lines.map((r) => {
      const a = boxOf.get(r.from)!;
      const b = boxOf.get(r.to)!;
      const right = a.x + a.w / 2 <= b.x + b.w / 2;
      return {
        id: r.id,
        kind: r.kind,
        x1: right ? a.x + a.w : a.x,
        y1: rowY(a, r.fromColumns[0]),
        x2: right ? b.x : b.x + b.w,
        y2: rowY(b, r.toColumns[0]),
        out1: right ? 1 : -1,
        out2: right ? -1 : 1,
      };
    }),
    width: Math.max(0, ...boxes.map((b) => b.x + b.w)) + PAD,
    height: Math.max(0, ...boxes.map((b) => b.y + b.h)) + PAD,
  };
}

/** `focus` and the tables up to `hops` relations away from it, either way. */
export function nearTables(relations: ErRelation[], focus: string, hops: number): Set<string> {
  const seen = new Set([focus]);
  let edge = [focus];
  for (let i = 0; i < hops && edge.length; i++) {
    const next: string[] = [];
    for (const r of relations) {
      for (const [a, b] of [
        [r.from, r.to],
        [r.to, r.from],
      ] as const) {
        if (edge.includes(a) && !seen.has(b)) {
          seen.add(b);
          next.push(b);
        }
      }
    }
    edge = next;
  }
  return seen;
}

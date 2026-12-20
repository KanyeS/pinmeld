import {
  forceCollide,
  forceLink,
  forceManyBody,
  forceSimulation,
  forceX,
  forceY,
  type SimulationNodeDatum,
} from "d3-force";
import type * as Y from "yjs";
import { cardsOf, LOCAL } from "../boardModel";
import type { Arrow, Card } from "../boardTypes";
import { outerGroup, type Placed } from "./arrange";

/**
 * Spreading a board's cards out the way the docs graph lays docs out: cards tied by arrows pull together, every card
 * pushes the others away, so related cards end up in clusters across the board rather than in one long column (a
 * board of a big database's tables, say). Groups move as one, locked cards stay where they are, and cards in a column
 * move with it. One step to undo.
 */

/** Something laid out as one: a card, or a group of them (its bounding box). */
export interface SpreadUnit {
  key: string;
  x: number;
  y: number;
  w: number;
  h: number;
  /** Stays where it is; the rest settle round it. */
  fixed?: boolean;
}

/** The room kept between cards. */
const GAP = 48;
/** How long the layout runs: enough for a thousand cards to settle. */
const TICKS = 200;

interface Body extends SimulationNodeDatum {
  key: string;
  w: number;
  h: number;
  r: number;
}

/**
 * Where each unit goes (its new top left), laid out by forces with `links` (pairs of unit keys) as springs. The result
 * starts where the units' top left corner was, so the spread-out board stays roughly in place. Pure: the same units
 * and links always give the same places.
 */
export function spreadPositions(units: SpreadUnit[], links: [string, string][]): Map<string, { x: number; y: number }> {
  const out = new Map<string, { x: number; y: number }>();
  if (units.length < 2) return out;
  const known = new Set(units.map((u) => u.key));
  const pairs = dedupe(links.filter(([a, b]) => a !== b && known.has(a) && known.has(b)));

  // Start connected cards near one another: in the order a walk from the busiest card meets them, on a spiral.
  const order = walkOrder(units, pairs);
  const bodies: Body[] = order.map((u) => {
    const r = Math.max(u.w, u.h) / 2 + GAP / 2;
    return {
      key: u.key,
      w: u.w,
      h: u.h,
      r,
      ...(u.fixed ? { x: u.x + u.w / 2, y: u.y + u.h / 2, fx: u.x + u.w / 2, fy: u.y + u.h / 2 } : {}),
    };
  });
  spiral(bodies);
  const byKey = new Map(bodies.map((b) => [b.key, b]));
  const simulation = forceSimulation(bodies)
    .randomSource(seeded(1))
    .force(
      "link",
      forceLink<Body, { source: string; target: string }>(pairs.map(([source, target]) => ({ source, target })))
        .id((b) => b.key)
        .distance((l) => (l.source as unknown as Body).r + (l.target as unknown as Body).r)
        .strength(0.5),
    )
    .force(
      "charge",
      forceManyBody<Body>()
        .strength((b) => -b.r * 6)
        .theta(1.2),
    )
    .force(
      "collide",
      forceCollide<Body>((b) => b.r)
        .strength(1)
        .iterations(1),
    )
    // A light pull to the middle keeps cards with no arrows from drifting off, as a ring round the clusters.
    .force("x", forceX<Body>(0).strength(0.04))
    .force("y", forceY<Body>(0).strength(0.04))
    .stop();
  simulation.tick(TICKS);
  untangle(bodies);

  // Back where the cards were: the spread's top left at the old top left (unless something fixed anchors it).
  const anchored = bodies.some((b) => b.fx != null);
  const left = Math.min(...units.map((u) => u.x));
  const top = Math.min(...units.map((u) => u.y));
  const minX = Math.min(...bodies.map((b) => (b.x ?? 0) - b.w / 2));
  const minY = Math.min(...bodies.map((b) => (b.y ?? 0) - b.h / 2));
  const dx = anchored ? 0 : left - minX;
  const dy = anchored ? 0 : top - minY;
  for (const u of units) {
    const b = byKey.get(u.key)!;
    out.set(u.key, { x: Math.round((b.x ?? 0) - b.w / 2 + dx), y: Math.round((b.y ?? 0) - b.h / 2 + dy) });
  }
  return out;
}

/**
 * Spreads the board's cards out (see {@link spreadPositions}). `boxes` are where the cards are drawn and how big (cards
 * grow with their content), for the board's top-level cards; `arrows` tie them.
 */
export function spreadOut(doc: Y.Doc, cards: Card[], boxes: Placed[], arrows: Arrow[]): number {
  const byId = new Map(cards.map((c) => [c.id, c]));
  const unitOf = (id: string): string | null => {
    let card = byId.get(id);
    // A card in a column moves with its column.
    while (card?.parent && byId.has(card.parent)) card = byId.get(card.parent);
    if (!card) return null;
    return outerGroup(card) ?? card.id;
  };
  const members = new Map<string, Placed[]>();
  for (const b of boxes) {
    const card = byId.get(b.id);
    if (!card || card.parent) continue;
    const key = unitOf(b.id);
    if (key) members.set(key, [...(members.get(key) ?? []), b]);
  }
  const units: SpreadUnit[] = [...members].map(([key, list]) => {
    const x = Math.min(...list.map((b) => b.x));
    const y = Math.min(...list.map((b) => b.y));
    return {
      key,
      x,
      y,
      w: Math.max(...list.map((b) => b.x + b.w)) - x,
      h: Math.max(...list.map((b) => b.y + b.h)) - y,
      fixed: list.some((b) => byId.get(b.id)?.locked),
    };
  });
  const links = arrows.flatMap((a): [string, string][] => {
    const from = unitOf(a.from);
    const to = unitOf(a.to);
    return from && to && from !== to ? [[from, to]] : [];
  });
  const places = spreadPositions(units, links);
  let moved = 0;
  doc.transact(() => {
    for (const unit of units) {
      const to = places.get(unit.key);
      if (!to || unit.fixed) continue;
      const dx = to.x - unit.x;
      const dy = to.y - unit.y;
      if (!dx && !dy) continue;
      for (const b of members.get(unit.key) ?? []) {
        const map = cardsOf(doc).get(b.id);
        if (!map) continue;
        map.set("x", Math.round((map.get("x") as number) + dx));
        map.set("y", Math.round((map.get("y") as number) + dy));
        moved++;
      }
    }
  }, LOCAL);
  return moved;
}

function dedupe(pairs: [string, string][]): [string, string][] {
  const seen = new Set<string>();
  return pairs.filter(([a, b]) => {
    const key = a < b ? `${a}\u0000${b}` : `${b}\u0000${a}`;
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}

/** The units in the order walks from the busiest ones meet them (breadth first), then those on their own. */
function walkOrder(units: SpreadUnit[], pairs: [string, string][]): SpreadUnit[] {
  const near = new Map<string, string[]>();
  for (const [a, b] of pairs) {
    near.set(a, [...(near.get(a) ?? []), b]);
    near.set(b, [...(near.get(b) ?? []), a]);
  }
  const byKey = new Map(units.map((u) => [u.key, u]));
  const starts = [...units].sort(
    (a, b) => (near.get(b.key)?.length ?? 0) - (near.get(a.key)?.length ?? 0) || a.key.localeCompare(b.key),
  );
  const seen = new Set<string>();
  const order: SpreadUnit[] = [];
  for (const start of starts) {
    if (seen.has(start.key)) continue;
    seen.add(start.key);
    const queue = [start.key];
    while (queue.length > 0) {
      const key = queue.shift()!;
      order.push(byKey.get(key)!);
      for (const next of [...(near.get(key) ?? [])].sort()) {
        if (seen.has(next)) continue;
        seen.add(next);
        queue.push(next);
      }
    }
  }
  return order;
}

/** Places the bodies that aren't fixed on a spiral, in order, far enough apart for their size. */
function spiral(bodies: Body[]): void {
  const step = bodies.reduce((sum, b) => sum + b.r, 0) / bodies.length;
  bodies.forEach((b, i) => {
    if (b.fx != null) return;
    const angle = i * Math.PI * (3 - Math.sqrt(5));
    const radius = step * Math.sqrt(i + 0.5) * 1.6;
    b.x = Math.cos(angle) * radius;
    b.y = Math.sin(angle) * radius;
  });
}

/**
 * Cards are boxes, not circles: pushes apart any two whose boxes (with the gap) still overlap after the forces, along
 * the way they overlap least, over a grid of where they are, until nothing overlaps.
 */
function untangle(bodies: Body[]): void {
  const size = Math.max(...bodies.map((b) => Math.max(b.w, b.h))) + GAP;
  for (let pass = 0; pass < 60; pass++) {
    const grid = new Map<string, Body[]>();
    for (const b of bodies) {
      const key = `${Math.floor((b.x ?? 0) / size)},${Math.floor((b.y ?? 0) / size)}`;
      const cell = grid.get(key);
      if (cell) cell.push(b);
      else grid.set(key, [b]);
    }
    let moved = false;
    for (const a of bodies) {
      const gx = Math.floor((a.x ?? 0) / size);
      const gy = Math.floor((a.y ?? 0) / size);
      for (let i = -1; i <= 1; i++)
        for (let j = -1; j <= 1; j++)
          for (const b of grid.get(`${gx + i},${gy + j}`) ?? []) {
            if (b === a || a.key > b.key) continue;
            const ox = (a.w + b.w) / 2 + GAP - Math.abs((a.x ?? 0) - (b.x ?? 0));
            const oy = (a.h + b.h) / 2 + GAP - Math.abs((a.y ?? 0) - (b.y ?? 0));
            if (ox <= 0 || oy <= 0) continue;
            moved = true;
            const aFixed = a.fx != null;
            const bFixed = b.fx != null;
            if (aFixed && bFixed) continue;
            const share = aFixed ? [0, 1] : bFixed ? [1, 0] : [0.5, 0.5];
            if (ox < oy) {
              const dir = (a.x ?? 0) <= (b.x ?? 0) ? -1 : 1;
              a.x = (a.x ?? 0) + dir * ox * share[0]!;
              b.x = (b.x ?? 0) - dir * ox * share[1]!;
            } else {
              const dir = (a.y ?? 0) <= (b.y ?? 0) ? -1 : 1;
              a.y = (a.y ?? 0) + dir * oy * share[0]!;
              b.y = (b.y ?? 0) - dir * oy * share[1]!;
            }
          }
    }
    if (!moved) return;
  }
}

/** A repeatable stand-in for Math.random, so the same board spreads out the same way. */
function seeded(seed: number): () => number {
  let s = seed >>> 0;
  return () => {
    s = (s * 1664525 + 1013904223) >>> 0;
    return s / 2 ** 32;
  };
}

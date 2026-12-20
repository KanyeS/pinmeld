/**
 * Arranging what's on a board, for any cards (drawings, notes, docs…): grouping, aligning and spacing out, stacking
 * order, locking, duplicating, and copying to the clipboard. Each is one Yjs transaction, so one step to undo.
 *
 * Groups: a card's `groups` lists the groups it's in, innermost first; the last is its outermost group, the one a click
 * picks. Grouping a selection adds a new outermost group to each card in it; ungrouping takes that group away.
 */

import * as Y from "yjs";
import { arrowsOf, cardsOf, LOCAL, newId, readCards } from "../boardModel";
import type { Card } from "../boardTypes";

export const outerGroup = (card: Pick<Card, "groups">): string | undefined => card.groups?.[card.groups.length - 1];

/** `ids` and every card in the same outermost group as one of them. */
export function withGroups(cards: Card[], ids: Iterable<string>): Set<string> {
  const picked = new Set(ids);
  const groups = new Set<string>();
  for (const c of cards) if (picked.has(c.id) && outerGroup(c)) groups.add(outerGroup(c)!);
  if (groups.size) for (const c of cards) if (outerGroup(c) && groups.has(outerGroup(c)!)) picked.add(c.id);
  return picked;
}

/** Groups the cards (two or more) into a new group. Returns its id. */
export function group(doc: Y.Doc, ids: string[]): string | null {
  const maps = ids.flatMap((id) => cardsOf(doc).get(id) ?? []);
  if (maps.length < 2) return null;
  const id = newId();
  doc.transact(() => {
    for (const map of maps) {
      const groups = map.get("groups");
      map.set("groups", [...(Array.isArray(groups) ? (groups as string[]) : []), id]);
    }
  }, LOCAL);
  return id;
}

/** Takes the cards' outermost groups apart (each card stays in any inner group). */
export function ungroup(doc: Y.Doc, ids: string[]): boolean {
  const cards = readCards(doc);
  const gone = new Set(cards.filter((c) => ids.includes(c.id)).flatMap((c) => outerGroup(c) ?? []));
  if (!gone.size) return false;
  doc.transact(() => {
    for (const [, map] of cardsOf(doc)) {
      const groups = map.get("groups");
      if (!Array.isArray(groups) || !groups.some((g) => gone.has(g))) continue;
      const left = (groups as string[]).filter((g) => !gone.has(g));
      if (left.length) map.set("groups", left);
      else map.delete("groups");
    }
  }, LOCAL);
  return true;
}

export function setLocked(doc: Y.Doc, ids: string[], locked: boolean): void {
  doc.transact(() => {
    for (const id of ids) {
      const map = cardsOf(doc).get(id);
      if (!map) continue;
      if (locked) map.set("locked", true);
      else map.delete("locked");
    }
  }, LOCAL);
}

/* ------------------------------------------------------------------ aligning */

export interface Placed {
  id: string;
  x: number;
  y: number;
  w: number;
  h: number;
}

export type Alignment = "left" | "center" | "right" | "top" | "middle" | "bottom";

/** Cards as units: a group moves as one, so aligning lines up groups, not the cards inside them. */
function units(cards: Card[], boxes: Placed[]): Placed[][] {
  const byId = new Map(cards.map((c) => [c.id, c]));
  const out = new Map<string, Placed[]>();
  for (const b of boxes) {
    const key = outerGroup(byId.get(b.id) ?? {}) ?? b.id;
    out.set(key, [...(out.get(key) ?? []), b]);
  }
  return [...out.values()];
}

function bounds(boxes: Placed[]): Placed {
  const x = Math.min(...boxes.map((b) => b.x));
  const y = Math.min(...boxes.map((b) => b.y));
  return {
    id: "",
    x,
    y,
    w: Math.max(...boxes.map((b) => b.x + b.w)) - x,
    h: Math.max(...boxes.map((b) => b.y + b.h)) - y,
  };
}

function moveBy(doc: Y.Doc, moves: Map<string, { dx: number; dy: number }>): void {
  doc.transact(() => {
    for (const [id, { dx, dy }] of moves) {
      const map = cardsOf(doc).get(id);
      if (!map || (!dx && !dy) || map.get("locked") === true) continue;
      map.set("x", Math.round((map.get("x") as number) + dx));
      map.set("y", Math.round((map.get("y") as number) + dy));
    }
  }, LOCAL);
}

/** Lines up the cards' (or their groups') edges or middles with the selection's. `boxes` are where they're drawn. */
export function align(doc: Y.Doc, boxes: Placed[], how: Alignment): void {
  const all = units(readCards(doc), boxes);
  if (all.length < 2) return;
  const outer = bounds(boxes);
  const moves = new Map<string, { dx: number; dy: number }>();
  for (const unit of all) {
    const b = bounds(unit);
    let dx = 0;
    let dy = 0;
    if (how === "left") dx = outer.x - b.x;
    if (how === "center") dx = outer.x + outer.w / 2 - (b.x + b.w / 2);
    if (how === "right") dx = outer.x + outer.w - (b.x + b.w);
    if (how === "top") dy = outer.y - b.y;
    if (how === "middle") dy = outer.y + outer.h / 2 - (b.y + b.h / 2);
    if (how === "bottom") dy = outer.y + outer.h - (b.y + b.h);
    for (const p of unit) moves.set(p.id, { dx, dy });
  }
  moveBy(doc, moves);
}

/** Spaces three or more cards (or groups) out evenly, keeping the first and last where they are. */
export function distribute(doc: Y.Doc, boxes: Placed[], axis: "x" | "y"): void {
  const all = units(readCards(doc), boxes).map((u) => ({ unit: u, b: bounds(u) }));
  if (all.length < 3) return;
  const size = axis === "x" ? "w" : "h";
  all.sort((a, b) => a.b[axis] + a.b[size] / 2 - (b.b[axis] + b.b[size] / 2));
  const outer = bounds(boxes);
  const used = all.reduce((sum, u) => sum + u.b[size], 0);
  const gap = (outer[size] - used) / (all.length - 1);
  const moves = new Map<string, { dx: number; dy: number }>();
  let at = outer[axis];
  for (const { unit, b } of all) {
    const d = at - b[axis];
    for (const p of unit) moves.set(p.id, axis === "x" ? { dx: d, dy: 0 } : { dx: 0, dy: d });
    at += b[size] + gap;
  }
  moveBy(doc, moves);
}

/* ------------------------------------------------------------------ stacking order */

export type Layer = "front" | "forward" | "backward" | "back";

/** The stacking order after moving `ids` (cards' ids, bottom first). Pure, for testing. */
export function restack(order: string[], ids: Set<string>, how: Layer): string[] {
  const out = [...order];
  if (how === "front") return [...out.filter((id) => !ids.has(id)), ...out.filter((id) => ids.has(id))];
  if (how === "back") return [...out.filter((id) => ids.has(id)), ...out.filter((id) => !ids.has(id))];
  if (how === "forward") {
    for (let i = out.length - 2; i >= 0; i--) {
      if (ids.has(out[i]!) && !ids.has(out[i + 1]!)) [out[i], out[i + 1]] = [out[i + 1]!, out[i]!];
    }
  } else {
    for (let i = 1; i < out.length; i++) {
      if (ids.has(out[i]!) && !ids.has(out[i - 1]!)) [out[i], out[i - 1]] = [out[i - 1]!, out[i]!];
    }
  }
  return out;
}

/** Brings cards forward or sends them back. Columns stay under everything, as always. */
export function layer(doc: Y.Doc, ids: string[], how: Layer): void {
  const cards = readCards(doc).filter((c) => c.type !== "column");
  const order = restack(
    cards.map((c) => c.id),
    withGroups(cards, ids),
    how,
  );
  doc.transact(() => {
    order.forEach((id, i) => {
      const map = cardsOf(doc).get(id);
      if (map && map.get("z") !== i + 1) map.set("z", i + 1);
    });
  }, LOCAL);
}

/* ------------------------------------------------------------------ copying */

/** Cards and the arrows between them, as plain JSON (shared texts as `{ $text }`), for the clipboard and duplicating. */
export interface Clip {
  cards: { id: string; fields: Record<string, unknown> }[];
  arrows: { from: string; to: string; fields: Record<string, unknown> }[];
}

function plain(value: unknown): unknown {
  if (value instanceof Y.Text) return { $text: value.toString() };
  if (value instanceof Y.Map) return Object.fromEntries([...value.entries()].map(([k, v]) => [k, plain(v)]));
  return value;
}

function shared(value: unknown): unknown {
  if (value && typeof value === "object" && "$text" in value && typeof value.$text === "string")
    return new Y.Text(value.$text);
  return value;
}

/** The cards (and their columns' cards) and the arrows among them. Positions are made absolute. */
export function copyCards(doc: Y.Doc, ids: Iterable<string>): Clip {
  const picked = new Set(ids);
  const cards = cardsOf(doc);
  // A column brings its cards with it.
  for (const [id, map] of cards) if (picked.has(map.get("parent") as string)) picked.add(id);
  const out: Clip = { cards: [], arrows: [] };
  for (const id of picked) {
    const map = cards.get(id);
    if (!map) continue;
    const fields = plain(map) as Record<string, unknown>;
    const parent = fields.parent as string | undefined;
    if (parent && !picked.has(parent)) {
      const column = cards.get(parent);
      fields.x = (fields.x as number) + ((column?.get("x") as number) ?? 0);
      fields.y = (fields.y as number) + ((column?.get("y") as number) ?? 0);
      delete fields.parent;
    }
    delete fields.locked;
    out.cards.push({ id, fields });
  }
  for (const [, map] of arrowsOf(doc)) {
    const from = map.get("from") as string;
    const to = map.get("to") as string;
    if (picked.has(from) && picked.has(to))
      out.arrows.push({ from, to, fields: plain(map) as Record<string, unknown> });
  }
  return out;
}

/** Whether something read from the clipboard is one of our clips. */
export function isClip(v: unknown): v is Clip {
  const c = v as Clip | null;
  return (
    !!c && Array.isArray(c.cards) && Array.isArray(c.arrows) && c.cards.every((x) => x && typeof x.id === "string")
  );
}

/**
 * Puts a clip on the board, moved so its top-left corner is at `at` (or by `offset`), on top of everything, with new
 * ids (and new groups, so the copy doesn't join the original's). Returns the new cards' ids.
 */
export function pasteClip(doc: Y.Doc, clip: Clip, place: { at?: { x: number; y: number }; offset?: number }): string[] {
  const top = clip.cards.filter((c) => !c.fields.parent);
  const minX = Math.min(...top.map((c) => Number(c.fields.x) || 0));
  const minY = Math.min(...top.map((c) => Number(c.fields.y) || 0));
  const dx = place.at ? place.at.x - minX : (place.offset ?? 0);
  const dy = place.at ? place.at.y - minY : (place.offset ?? 0);
  const ids = new Map(clip.cards.map((c) => [c.id, newId()]));
  const groups = new Map<string, string>();
  const regroup = (g: string) => {
    if (!groups.has(g)) groups.set(g, newId());
    return groups.get(g)!;
  };
  let z = 0;
  for (const map of cardsOf(doc).values()) z = Math.max(z, Number(map.get("z")) || 0);
  // Keep the clip's own stacking order.
  const ordered = [...clip.cards].sort((a, b) => (Number(a.fields.z) || 0) - (Number(b.fields.z) || 0));
  doc.transact(() => {
    for (const card of ordered) {
      const map = new Y.Map<unknown>();
      for (const [key, value] of Object.entries(card.fields)) {
        if (key === "parent") {
          const parent = ids.get(value as string);
          if (parent) map.set("parent", parent);
        } else if (key === "groups" && Array.isArray(value)) map.set("groups", (value as string[]).map(regroup));
        else map.set(key, shared(value));
      }
      if (!card.fields.parent || !ids.has(card.fields.parent as string)) {
        map.set("x", Math.round((Number(card.fields.x) || 0) + dx));
        map.set("y", Math.round((Number(card.fields.y) || 0) + dy));
      }
      map.set("z", ++z);
      cardsOf(doc).set(ids.get(card.id)!, map);
    }
    for (const arrow of clip.arrows) {
      const from = ids.get(arrow.from);
      const to = ids.get(arrow.to);
      if (!from || !to) continue;
      const map = new Y.Map<unknown>();
      for (const [key, value] of Object.entries(arrow.fields)) map.set(key, value);
      map.set("from", from);
      map.set("to", to);
      arrowsOf(doc).set(newId(), map);
    }
  }, LOCAL);
  return [...ids.values()];
}

/** Copies cards in place, nudged down and right. Returns the copies' ids. */
export function duplicate(doc: Y.Doc, ids: string[]): string[] {
  const clip = copyCards(doc, ids);
  return clip.cards.length ? pasteClip(doc, clip, { offset: 16 }) : [];
}

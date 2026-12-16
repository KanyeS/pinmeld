import { describe, expect, it } from "vitest";
import { type SpreadUnit, spreadPositions } from "../src/boards/shapes/spreadOut";

/** A big database's board as it's made today: tables in one tall column, each tied to a few others. */
function column(count: number): { units: SpreadUnit[]; links: [string, string][] } {
  const units = Array.from({ length: count }, (_, i) => ({ key: `t${i}`, x: 40, y: 40 + i * 320, w: 220, h: 300 }));
  const links: [string, string][] = [];
  for (let i = 1; i < count; i++) {
    // Clusters of ten round a hub, hubs tied in a chain.
    links.push([`t${i}`, `t${i - (i % 10)}`]);
    if (i % 10 === 0) links.push([`t${i}`, `t${i - 10}`]);
  }
  return { units, links };
}

function overlaps(units: SpreadUnit[], places: Map<string, { x: number; y: number }>): number {
  let count = 0;
  const boxes = units.map((u) => ({ ...u, ...places.get(u.key)! }));
  for (let i = 0; i < boxes.length; i++)
    for (let j = i + 1; j < boxes.length; j++) {
      const a = boxes[i]!;
      const b = boxes[j]!;
      if (a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h) count++;
    }
  return count;
}

describe("spreading a board out like the graph", () => {
  it("turns a tall column into clusters, with no cards on top of each other", () => {
    const { units, links } = column(300);
    const places = spreadPositions(units, links);
    expect(overlaps(units, places)).toBe(0);
    const xs = units.map((u) => places.get(u.key)!.x);
    const ys = units.map((u) => places.get(u.key)!.y);
    const wide = Math.max(...xs) - Math.min(...xs) + 220;
    const tall = Math.max(...ys) - Math.min(...ys) + 300;
    // Roughly as wide as it's tall, not 96,000 pixels down.
    expect(wide / tall).toBeGreaterThan(0.4);
    expect(wide / tall).toBeLessThan(2.5);
    // Starts where the board's cards started.
    expect(Math.min(...xs)).toBe(40);
    expect(Math.min(...ys)).toBe(40);
  });

  it("keeps cards tied by arrows nearer each other than cards that aren't", () => {
    const { units, links } = column(200);
    const places = spreadPositions(units, links);
    const centre = (k: string) => {
      const p = places.get(k)!;
      return { x: p.x + 110, y: p.y + 150 };
    };
    const dist = (a: string, b: string) => Math.hypot(centre(a).x - centre(b).x, centre(a).y - centre(b).y);
    const tied = links.reduce((s, [a, b]) => s + dist(a, b), 0) / links.length;
    let apart = 0;
    for (let i = 0; i < 200; i++) apart += dist(`t${i}`, `t${(i * 37 + 101) % 200}`);
    expect(tied).toBeLessThan((apart / 200) * 0.5);
  });

  it("leaves locked cards where they are, and is the same every time", () => {
    const { units, links } = column(40);
    units[5] = { ...units[5]!, fixed: true };
    const first = spreadPositions(units, links);
    expect(first.get("t5")).toEqual({ x: 40, y: 40 + 5 * 320 });
    expect(spreadPositions(units, links)).toEqual(first);
  });

  it("lays out a thousand cards quickly enough to wait for", () => {
    const { units, links } = column(1000);
    const started = performance.now();
    const places = spreadPositions(units, links);
    expect(places.size).toBe(1000);
    expect(performance.now() - started).toBeLessThan(8000);
  });
});

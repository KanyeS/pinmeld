import { describe, expect, it } from "vitest";
import { type BoardExportData, boardSvg } from "../src/boards/boardExport";
import { crossesBox, type Pt, type RouteBox, type RoutePoint, Router, routePath } from "../src/boards/routing";

const box = (id: string, x: number, y: number, w = 100, h = 60): RouteBox => ({ id, x, y, w, h });
const arrow = (from: string, to: string) => ({ id: `${from}>${to}`, from, to });

/** The route as it's drawn: its curves as many short lines. */
function drawn(points: RoutePoint[]): Pt[] {
  const numbers = routePath(points).match(/[MLQ][^MLQ]*/g)!;
  const out: Pt[] = [];
  for (const part of numbers) {
    const n = part.slice(1).trim().split(" ").map(Number);
    if (part[0] !== "Q") {
      out.push({ x: n[0]!, y: n[1]! });
      continue;
    }
    const from = out[out.length - 1]!;
    for (let i = 1; i <= 10; i++) {
      const t = i / 10;
      const mix = (a: number, b: number, c: number) => (1 - t) ** 2 * a + 2 * t * (1 - t) * b + t * t * c;
      out.push({ x: mix(from.x, n[0]!, n[2]!), y: mix(from.y, n[1]!, n[3]!) });
    }
  }
  return out;
}

function crossed(route: RoutePoint[], boxes: RouteBox[], ...except: string[]): string[] {
  const line = drawn(route);
  return boxes.filter((b) => !except.includes(b.id) && crossesBox(line, b)).map((b) => b.id);
}

describe("routing a board's arrows", () => {
  it("goes straight when nothing is in the way, and round a card that is", () => {
    const [a, b] = [box("a", 0, 0), box("b", 400, 0)];
    const router = new Router();
    expect(router.update([a, b], [arrow("a", "b")]).get("a>b")).toEqual([
      { x: 100, y: 30 },
      { x: 400, y: 30 },
    ]);
    const between = box("c", 200, -20);
    const route = router.update([a, b, between], [arrow("a", "b")]).get("a>b")!;
    expect(route.length).toBeGreaterThan(2);
    expect(crossed(route, [a, b, between], "a", "b")).toEqual([]);
    // And straight again once it's moved away.
    expect(router.update([a, b, box("c", 200, 300)], [arrow("a", "b")]).get("a>b")).toHaveLength(2);
  });

  it("goes round the cards between two in the same column, not round the column", () => {
    const column = box("col", 0, 0, 120, 300);
    const cards = [box("a", 10, 40), box("b", 10, 110), box("c", 10, 180)];
    const route = new Router().update([column, ...cards], [arrow("a", "c")]).get("a>c")!;
    expect(crossed(route, cards, "a", "c")).toEqual([]);
  });

  it("joins a column to a card in it without crossing the others", () => {
    const boxes = [box("col", 0, 0, 120, 300), box("a", 10, 40), box("b", 10, 110), box("c", 10, 180)];
    const route = new Router().update(boxes, [arrow("col", "b")]).get("col>b")!;
    expect(crossed(route, boxes, "col", "b")).toEqual([]);
  });

  it("starts from the part of a card that isn't covered by another", () => {
    const boxes = [box("a", 0, 0, 200, 100), box("top", 60, -20, 300, 140), box("b", 600, 20)];
    const route = new Router().update(boxes, [arrow("a", "b")]).get("a>b")!;
    expect(crossed(route, boxes, "a", "b")).toEqual([]);
  });

  it("lets arrows cross drawn lines, and join them", () => {
    const line = { ...box("line", 200, -100, 20, 300), mark: true };
    const routes = new Router().update([box("a", 0, 0), box("b", 400, 0), line], [arrow("a", "b"), arrow("a", "line")]);
    expect(routes.get("a>b")).toHaveLength(2);
    expect(routes.get("a>line")).toBeDefined();
  });

  it("never crosses a card on crowded boards, also as cards are dragged about", () => {
    let seed = 7;
    const random = () => {
      seed = (Math.imul(seed, 1103515245) + 12345) >>> 0;
      return (seed >>> 8) / 2 ** 24;
    };
    for (let board = 0; board < 40; board++) {
      // Cards of any size in a jittered grid, some nearly touching, none overlapping.
      const boxes = Array.from({ length: 49 }, (_, i) =>
        box(
          `${i}`,
          (i % 7) * 200 + random() * 30,
          Math.floor(i / 7) * 150 + random() * 30,
          60 + random() * 109,
          30 + random() * 89,
        ),
      );
      const edges = Array.from({ length: 60 }, () =>
        arrow(`${Math.floor(random() * 49)}`, `${Math.floor(random() * 49)}`),
      ).filter((e, i, all) => e.from !== e.to && all.findIndex((o) => o.id === e.id) === i);
      const router = new Router();
      for (let move = 0; move < 4; move++) {
        const routes = router.update(boxes, edges);
        for (const e of edges) expect(crossed(routes.get(e.id)!, boxes, e.from, e.to), `${board} ${e.id}`).toEqual([]);
        const i = Math.floor(random() * 49);
        boxes[i] = { ...boxes[i]!, x: (i % 7) * 200 + random() * 30, y: Math.floor(i / 7) * 150 + random() * 30 };
      }
    }
  });

  it("keeps the same route for arrows a moved card doesn't matter to", () => {
    const boxes = [box("a", 0, 0), box("b", 400, 0), box("c", 0, 500), box("d", 400, 500)];
    const edges = [arrow("a", "b"), arrow("c", "d")];
    const router = new Router();
    const first = router.update(boxes, edges);
    const second = router.update([boxes[0]!, boxes[1]!, boxes[2]!, box("d", 420, 520)], edges);
    expect(second.get("a>b")).toBe(first.get("a>b"));
    expect(second.get("c>d")).not.toBe(first.get("c>d"));
  });

  it("moves a label off a card it would cover", () => {
    const boxes = [box("a", 0, 0), box("b", 600, 0), box("near", 310, 45, 80, 60)];
    const router = new Router();
    const route = router.update(boxes, [arrow("a", "b")]).get("a>b")!;
    const at = router.labelAt(route, { w: 60, h: 40 });
    expect(Math.abs(at.x - 350)).toBeGreaterThan(40);
  });

  it("goes round cards in exported pictures too", () => {
    const item = (id: string, x: number) => ({
      id,
      type: "note" as const,
      x,
      y: 0,
      w: 100,
      h: 60,
      title: "",
      body: id,
    });
    const data: BoardExportData = {
      title: "T",
      items: [item("a", 0), item("c", 200), item("b", 400)],
      connections: [{ from: "a", to: "b", kind: "drawn" }],
    };
    expect(boardSvg(data, (t) => t.length * 7).svg).toMatch(/<path d="M [^"]* Q /);
  });
});

describe("routing big boards", () => {
  it("finds every long arrow on a board of a thousand cards a way through", () => {
    const boxes = Array.from({ length: 1000 }, (_, i) =>
      box(`${i}`, (i % 32) * 320, Math.floor(i / 32) * 280, 240, 200 + (i % 5) * 10),
    );
    const edges = Array.from({ length: 300 }, (_, i) => arrow(`${(i * 37) % 1000}`, `${(i * 91 + 13) % 1000}`)).filter(
      (e) => e.from !== e.to,
    );
    const routes = new Router().update(boxes, edges);
    expect(edges.filter((e) => crossed(routes.get(e.id)!, boxes, e.from, e.to).length > 0)).toEqual([]);
  });
});

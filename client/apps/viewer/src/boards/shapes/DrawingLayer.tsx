import { useReactFlow, ViewportPortal } from "@xyflow/react";
import { type RefObject, useEffect, useMemo, useRef, useState } from "react";
import type * as Y from "yjs";
import { addArrow, addShape, removeCards } from "../boardModel";
import type { Card } from "../boardTypes";
import type { BoardNode } from "../cards";
import type { BoardEdge } from "../edges";
import { justAdded } from "./ShapeNode";
import { drawShape, penOutline } from "./shapeDraw";
import {
  boxBetween,
  constrain,
  containerAt,
  editShape,
  fitPoints,
  LINEAR,
  type Pt,
  type ShapeKind,
  segmentHitsShape,
  styleFor,
  thinPoints,
} from "./shapeModel";
import { snap, type Tools } from "./tools";

/** What's being drawn right now: the shape so far, in board coordinates. */
type Stroke =
  | { kind: "box"; shape: ShapeKind; start: Pt; end: Pt }
  | { kind: "line"; shape: "line" | "arrow"; points: Pt[]; moving: Pt; clicked: boolean }
  | { kind: "pen"; points: Pt[] };

const DRAWING: ReadonlySet<string> = new Set(["rectangle", "ellipse", "diamond", "line", "arrow", "draw", "text"]);

/** Whether a tool draws or acts on the board itself, so the board's own clicks and drags are switched off. */
export function takesPointer(tool: Tools["tool"]): boolean {
  return DRAWING.has(tool) || tool === "eraser" || tool === "laser";
}

/**
 * Drawing on the board with the tool in hand: drag out a box, ellipse or diamond; drag a line or arrow (or click
 * point after point, then double-click or press Enter); draw with the pen; click to write text; rub drawings out; or
 * point with the laser for others to follow. Holding Shift makes boxes square and turns lines in 15° steps.
 *
 * An arrow drawn from one card to another is tied to them (it's one of the board's arrows, and follows them when they
 * move); anywhere else it's a drawing on its own.
 */
export function DrawingLayer({
  tools,
  doc,
  wrapper,
  cards,
  onAdded,
  onLaser,
}: {
  tools: Tools;
  doc: Y.Doc;
  wrapper: RefObject<HTMLDivElement | null>;
  cards: Card[];
  /** A drawing was added: select it. */
  onAdded: (id: string) => void;
  /** The laser's trail, for others to see (null when it's put down). */
  onLaser: (points: number[] | null) => void;
}) {
  const flow = useReactFlow<BoardNode, BoardEdge>();
  const [stroke, setStroke] = useState<Stroke | null>(null);
  const strokeRef = useRef<Stroke | null>(null);
  const [erasing, setErasing] = useState<Set<string>>(new Set());
  const [laser, setLaser] = useState<{ x: number; y: number; t: number }[]>([]);
  const { tool, style } = tools;

  const set = (s: Stroke | null) => {
    strokeRef.current = s;
    setStroke(s);
  };

  // Shapes the eraser is over show faded until it's lifted.
  useEffect(() => {
    const el = wrapper.current;
    if (!el) return;
    for (const node of el.querySelectorAll(".react-flow__node.board-erasing")) node.classList.remove("board-erasing");
    for (const id of erasing)
      el.querySelector(`.react-flow__node[data-id="${CSS.escape(id)}"]`)?.classList.add("board-erasing");
  }, [erasing, wrapper]);

  // The latest of everything the listeners need, without re-adding them on every render.
  const latest = useRef({ tools, cards, onAdded, onLaser });
  latest.current = { tools, cards, onAdded, onLaser };

  useEffect(() => {
    const el = wrapper.current;
    if (!el || !takesPointer(tool)) return;
    const at = (e: PointerEvent, snapped = true): Pt => {
      const p = flow.screenToFlowPosition({ x: e.clientX, y: e.clientY });
      const on = snapped && latest.current.tools.grid;
      return { x: snap(p.x, on), y: snap(p.y, on) };
    };
    const onBoard = (e: Event) => {
      const target = e.target as HTMLElement;
      return (
        !!target.closest(".react-flow__pane, .react-flow__node, .react-flow__edges") &&
        !target.closest(".react-flow__panel, .board-popup")
      );
    };

    const erased = new Set<string>();
    let lastErase: Pt | null = null;
    const eraseAlong = (a: Pt, b: Pt) => {
      const slack = 6 / flow.getZoom();
      for (const c of latest.current.cards) {
        if (c.type !== "shape" || c.locked || erased.has(c.id)) continue;
        if (segmentHitsShape(c, a, b, slack + c.strokeWidth / 2)) erased.add(c.id);
      }
      setErasing(new Set(erased));
    };

    let lastLaserSent = 0;
    const laserTrail: { x: number; y: number; t: number }[] = [];
    const laserTo = (p: Pt) => {
      const now = performance.now();
      laserTrail.push({ ...p, t: now });
      while (laserTrail.length && now - laserTrail[0]!.t > 900) laserTrail.shift();
      setLaser([...laserTrail]);
      if (now - lastLaserSent > 60) {
        lastLaserSent = now;
        latest.current.onLaser(laserTrail.slice(-24).flatMap((q) => [Math.round(q.x), Math.round(q.y)]));
      }
    };

    const down = (e: PointerEvent) => {
      if (e.button !== 0 || !onBoard(e)) return;
      e.preventDefault();
      e.stopPropagation();
      el.setPointerCapture(e.pointerId);
      const current = strokeRef.current;
      const p = at(e);
      if (tool === "eraser") {
        erased.clear();
        lastErase = at(e, false);
        eraseAlong(lastErase, lastErase);
        return;
      }
      if (tool === "laser") {
        laserTo(at(e, false));
        return;
      }
      if (tool === "text") {
        const { style } = latest.current.tools;
        // In a rectangle, ellipse or diamond: write its label.
        const container = containerAt(latest.current.cards, at(e, false));
        if (container) {
          editShape(container.id);
          latest.current.tools.drew();
          return;
        }
        const id = addShape(doc, {
          kind: "text",
          box: { x: p.x, y: p.y - style.fontSize * 0.65, w: 240, h: style.fontSize * 1.25 },
          style: { ...styleFor("text", style), align: "left" },
        });
        justAdded.add(id);
        latest.current.onAdded(id);
        latest.current.tools.drew();
        return;
      }
      if (tool === "draw") return set({ kind: "pen", points: [at(e, false)] });
      if (tool === "line" || tool === "arrow") {
        // Clicking point by point: each click adds a corner.
        if (current?.kind === "line") return set({ ...current, points: [...current.points, p], moving: p });
        return set({ kind: "line", shape: tool, points: [p], moving: p, clicked: false });
      }
      set({ kind: "box", shape: tool as ShapeKind, start: p, end: p });
    };

    const move = (e: PointerEvent) => {
      const s = strokeRef.current;
      if (tool === "eraser" && lastErase && e.buttons & 1) {
        const p = at(e, false);
        eraseAlong(lastErase, p);
        lastErase = p;
        return;
      }
      if (tool === "laser") {
        if (e.buttons & 1) laserTo(at(e, false));
        return;
      }
      if (!s) return;
      if (s.kind === "pen") {
        const events = typeof e.getCoalescedEvents === "function" ? e.getCoalescedEvents() : [e];
        set({ kind: "pen", points: [...s.points, ...(events.length ? events : [e]).map((x) => at(x, false))] });
      } else if (s.kind === "box") {
        const p = at(e);
        set({ ...s, end: e.shiftKey ? constrain(s.start, p, s.shape) : p });
      } else {
        const p = at(e);
        const from = s.points[s.points.length - 1]!;
        set({ ...s, moving: e.shiftKey ? constrain(from, p, s.shape) : p });
      }
    };

    const finishLine = (s: Extract<Stroke, { kind: "line" }>) => {
      set(null);
      const pts = s.points.filter(
        (p, i) => i === 0 || Math.hypot(p.x - s.points[i - 1]!.x, p.y - s.points[i - 1]!.y) > 1,
      );
      if (pts.length < 2) return;
      const { tools: t, onAdded } = latest.current;
      // An arrow from one card to another: tie it to them.
      if (s.shape === "arrow" && pts.length === 2) {
        const from = cardAt(pts[0]!);
        const to = cardAt(pts[1]!);
        if (from && to && from !== to) {
          const id = addArrow(doc, from, to, {
            strokeWidth: t.style.strokeWidth,
            strokeStyle: t.style.strokeStyle,
            roughness: t.style.roughness,
            startHead: t.style.startHead,
            endHead: t.style.endHead,
            color: t.style.stroke,
          });
          if (id) {
            t.drew();
            return;
          }
        }
      }
      const fitted = fitPoints(pts);
      const id = addShape(doc, {
        kind: s.shape,
        box: fitted.box,
        points: fitted.points,
        style: styleFor(s.shape, t.style),
      });
      onAdded(id);
      t.drew();
    };

    const up = (e: PointerEvent) => {
      if (el.hasPointerCapture(e.pointerId)) el.releasePointerCapture(e.pointerId);
      const s = strokeRef.current;
      const { tools: t, onAdded } = latest.current;
      if (tool === "eraser" && lastErase) {
        lastErase = null;
        if (erased.size) removeCards(doc, erased);
        erased.clear();
        setErasing(new Set());
        return;
      }
      if (tool === "laser") {
        latest.current.onLaser(null);
        return;
      }
      if (!s) return;
      if (s.kind === "pen") {
        set(null);
        const pts = thinPoints(s.points, 1 / flow.getZoom());
        if (pts.length === 1) pts.push({ x: pts[0]!.x + 0.5, y: pts[0]!.y + 0.5 });
        const fitted = fitPoints(pts, t.style.strokeWidth * 2 + 2);
        onAdded(
          addShape(doc, { kind: "draw", box: fitted.box, points: fitted.points, style: styleFor("draw", t.style) }),
        );
        t.drew();
      } else if (s.kind === "box") {
        set(null);
        let box = boxBetween(s.start, s.end);
        // A click without a drag makes one of a usual size there.
        if (box.w < 4 && box.h < 4) box = { x: s.start.x - 80, y: s.start.y - 50, w: 160, h: 100 };
        onAdded(addShape(doc, { kind: s.shape, box, style: styleFor(s.shape, t.style) }));
        t.drew();
      } else {
        const p = s.moving;
        const first = s.points[0]!;
        const dragged = Math.hypot(p.x - first.x, p.y - first.y) > 4 / flow.getZoom();
        if (!s.clicked && s.points.length === 1) {
          // Dragged out in one go: done. A click: keep going, point by point.
          if (dragged) finishLine({ ...s, points: [first, p] });
          else set({ ...s, clicked: true });
        }
      }
    };

    const dbl = (e: MouseEvent) => {
      const s = strokeRef.current;
      if (s?.kind !== "line") return;
      e.preventDefault();
      e.stopPropagation();
      finishLine(s);
    };

    const key = (e: KeyboardEvent) => {
      const s = strokeRef.current;
      if (s?.kind === "line" && (e.key === "Enter" || e.key === "Escape")) {
        e.preventDefault();
        e.stopPropagation();
        finishLine(s);
      }
    };

    /** The card under a point on the board, top first (drawn lines don't count). */
    const cardAt = (p: Pt): string | undefined => {
      const hits = flow
        .getNodes()
        .filter(
          (n) =>
            n.type !== "comment" &&
            !(n.type === "shape" && LINEAR.has((n.data as { card: { kind: ShapeKind } }).card.kind)),
        )
        .flatMap((n) => {
          const internal = flow.getInternalNode(n.id);
          if (!internal) return [];
          const { x, y } = internal.internals.positionAbsolute;
          const w = internal.measured.width ?? 0;
          const h = internal.measured.height ?? 0;
          return p.x >= x && p.y >= y && p.x <= x + w && p.y <= y + h ? [{ id: n.id, z: internal.internals.z }] : [];
        })
        .sort((a, b) => b.z - a.z);
      return hits[0]?.id;
    };

    el.addEventListener("pointerdown", down, true);
    el.addEventListener("pointermove", move, true);
    el.addEventListener("pointerup", up, true);
    el.addEventListener("dblclick", dbl, true);
    window.addEventListener("keydown", key, true);
    return () => {
      el.removeEventListener("pointerdown", down, true);
      el.removeEventListener("pointermove", move, true);
      el.removeEventListener("pointerup", up, true);
      el.removeEventListener("dblclick", dbl, true);
      window.removeEventListener("keydown", key, true);
      // Putting the tool down finishes a line drawn point by point.
      const s = strokeRef.current;
      if (s?.kind === "line") finishLine(s);
      else set(null);
    };
  }, [tool, flow, doc, wrapper]);

  // The laser's trail fades over a second.
  useEffect(() => {
    if (!laser.length) return;
    const id = requestAnimationFrame(() => setLaser((trail) => trail.filter((p) => performance.now() - p.t < 900)));
    return () => cancelAnimationFrame(id);
  }, [laser]);

  const preview = useMemo(() => {
    if (!stroke) return null;
    if (stroke.kind === "pen") {
      return { x: 0, y: 0, w: 0, h: 0, paths: [{ d: penOutline(stroke.points, style.strokeWidth), fill: true }] };
    }
    if (stroke.kind === "box") {
      const box = boxBetween(stroke.start, stroke.end);
      const drawn = drawShape(
        { ...style, ...styleFor(stroke.shape, style), kind: stroke.shape, seed: 7 },
        box.w,
        box.h,
        "var(--board-ink)",
      );
      return {
        ...box,
        paths: drawn.paths.map((p) => ({
          d: p.d,
          fill: p.paint === "fill",
          color: p.color,
          width: p.width,
          dash: p.dash,
        })),
      };
    }
    const pts = [...stroke.points, stroke.moving];
    const drawn = drawShape(
      {
        ...style,
        ...styleFor(stroke.shape, style),
        kind: stroke.shape,
        seed: 7,
        points: pts.flatMap((p) => [p.x, p.y]),
      },
      0,
      0,
      "var(--board-ink)",
    );
    return {
      x: 0,
      y: 0,
      w: 0,
      h: 0,
      paths: drawn.paths.map((p) => ({
        d: p.d,
        fill: p.paint === "fill",
        color: p.color,
        width: p.width,
        dash: p.dash,
      })),
    };
  }, [stroke, style]);

  return (
    <ViewportPortal>
      {preview && (
        <svg
          className="board-draw-preview"
          style={{ transform: `translate(${preview.x}px, ${preview.y}px)`, opacity: style.opacity / 100 }}
          width={Math.max(1, preview.w)}
          height={Math.max(1, preview.h)}
          aria-hidden="true"
        >
          {preview.paths.map((p, i) => (
            <path
              key={i}
              d={p.d}
              style={
                p.fill
                  ? { fill: "color" in p ? p.color : (style.stroke ?? "var(--board-ink)"), stroke: "none" }
                  : {
                      fill: "none",
                      stroke: "color" in p ? p.color : undefined,
                      strokeWidth: "width" in p ? p.width : 1,
                      strokeDasharray: "dash" in p ? p.dash : undefined,
                    }
              }
              strokeLinecap="round"
              strokeLinejoin="round"
            />
          ))}
        </svg>
      )}
      {laser.length > 1 && <LaserTrail points={laser} color="#ef4444" />}
    </ViewportPortal>
  );
}

/** A laser pointer's trail: thick and bright at the pointer, thinning and fading behind it. */
export function LaserTrail({ points, color }: { points: { x: number; y: number; t?: number }[]; color: string }) {
  const n = points.length;
  return (
    <svg className="board-draw-preview" width={1} height={1} aria-hidden="true">
      {points.slice(1).map((p, i) => {
        const a = points[i]!;
        const k = (i + 1) / n;
        return (
          <line
            key={i}
            x1={a.x}
            y1={a.y}
            x2={p.x}
            y2={p.y}
            stroke={color}
            strokeWidth={1 + 5 * k}
            strokeOpacity={0.15 + 0.85 * k}
            strokeLinecap="round"
          />
        );
      })}
      <circle cx={points[n - 1]!.x} cy={points[n - 1]!.y} r={4} fill={color} />
    </svg>
  );
}

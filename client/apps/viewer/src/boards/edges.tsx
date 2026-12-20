import { BaseEdge, type Edge, EdgeLabelRenderer, type EdgeProps } from "@xyflow/react";
import { Sparkles } from "lucide-react";
import { useEffect, useMemo, useRef, useState } from "react";
import { useBoard } from "./boardContext";
import { updateArrow } from "./boardModel";
import type { ArrowAnimation, ArrowSketch } from "./boardTypes";
import type { BoardNode } from "./cards";
import { isMark, type Pt, pointAlong, type RouteBox, type RoutePoint, Router, routePath } from "./routing";
import { drawShape } from "./shapes/shapeDraw";
import { DEFAULT_STYLE } from "./shapes/shapeModel";

/** An arrow someone drew (stored on the board), or one drawn for a [[link]] or a linked comment (not stored). */
export type ArrowEdge = Edge<
  {
    label?: string | undefined;
    color?: string | undefined;
    animation?: ArrowAnimation | undefined;
    sketch?: ArrowSketch | undefined;
    route?: RoutePoint[];
    labelAt?: Pt;
  },
  "arrow"
>;

/** A steady number from an arrow's id, so its hand-drawn wobble is the same every time. */
export function seedOf(id: string): number {
  let h = 2166136261;
  for (let i = 0; i < id.length; i++) h = Math.imul(h ^ id.charCodeAt(i), 16777619);
  return (h >>> 0) % 2 ** 31;
}

/** An arrow drawn with the arrow tool: hand-drawn, with its own arrowheads, between where it leaves and meets the cards. */
function SketchedArrow({
  id,
  route,
  color,
  sketch,
  selected,
}: {
  id: string;
  route: RoutePoint[];
  color?: string | undefined;
  sketch: ArrowSketch;
  selected?: boolean | undefined;
}) {
  const drawn = useMemo(
    () =>
      drawShape(
        {
          ...DEFAULT_STYLE,
          ...sketch,
          stroke: color,
          kind: "arrow",
          points: route.flatMap((p) => [p.x, p.y]),
          // Rounding bends would swing the line out over the cards it's going round.
          edges: "sharp",
          seed: seedOf(id),
        },
        0,
        0,
        "var(--board-ink)",
      ),
    [id, route, color, sketch],
  );
  return (
    <g className={selected ? "board-sketch-arrow selected" : "board-sketch-arrow"}>
      {drawn.paths.map((p, i) => (
        <path
          key={i}
          d={p.d}
          style={
            p.paint === "fill"
              ? { fill: p.color, stroke: "none" }
              : { fill: "none", stroke: p.color, strokeWidth: p.width, strokeDasharray: p.dash }
          }
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      ))}
    </g>
  );
}

/** The animate button goes round: still, moving, moving slowly, still. */
const NEXT_ANIMATION: Record<"none" | ArrowAnimation, ArrowAnimation | null> = {
  none: "fast",
  fast: "slow",
  slow: null,
};
const ANIMATION_LABEL = {
  none: "Animate the arrow",
  fast: "Animate the arrow slowly",
  slow: "Stop animating the arrow",
} as const;
export type LinkEdge = Edge<{ route?: RoutePoint[] }, "link">;
export type BoardEdge = ArrowEdge | LinkEdge;

/** About how big a label is drawn (.board-edge-label), to find it a place clear of the cards. */
const labelSize = (label: string) => ({ w: label.length * 6.5 + 18, h: 24 });

/**
 * The board's arrows with the way each one goes, round any card between the two it joins. Follows cards as they're dragged
 * and as they grow with their content; arrows whose way doesn't change aren't redrawn.
 */
export function useRoutedEdges(nodes: BoardNode[], edges: BoardEdge[]): BoardEdge[] {
  const [router] = useState(() => new Router());
  const boxes = useMemo(() => boxesOf(nodes), [nodes]);
  const last = useRef(new Map<string, { edge: BoardEdge; routed: BoardEdge }>());
  return useMemo(() => {
    const routes = router.update(
      boxes,
      edges.map((e) => ({ id: e.id, from: e.source, to: e.target })),
    );
    const next: typeof last.current = new Map();
    const all = edges.map((edge) => {
      const was = last.current.get(edge.id);
      const route = routes.get(edge.id);
      // The label's place is looked for each time: a card can come under it without touching the arrow.
      const label = edge.type === "arrow" ? edge.data?.label : undefined;
      const at = route && (label ? router.labelAt(route, labelSize(label)) : pointAlong(route, 0.5));
      const old = was?.routed.data as ArrowEdge["data"];
      const routed =
        was?.edge === edge && old?.route === route && old?.labelAt?.x === at?.x && old?.labelAt?.y === at?.y
          ? was.routed
          : ({ ...edge, data: { ...edge.data, route, labelAt: at } } as BoardEdge);
      next.set(edge.id, { edge, routed });
      return routed;
    });
    last.current = next;
    return all;
  }, [router, boxes, edges]);
}

/** Where each card is drawn. */
function boxesOf(nodes: BoardNode[]): RouteBox[] {
  const byId = new Map(nodes.map((n) => [n.id, n]));
  return nodes.flatMap((n) => {
    const card = n.type === "comment" ? undefined : n.data.card;
    const parent = n.parentId ? byId.get(n.parentId) : undefined;
    return [
      {
        id: n.id,
        x: n.position.x + (parent?.position.x ?? 0),
        y: n.position.y + (parent?.position.y ?? 0),
        w: n.measured?.width ?? n.width ?? card?.w ?? 0,
        h: n.measured?.height ?? n.height ?? card?.h ?? 0,
        mark: card?.type === "shape" && isMark(card.kind),
      },
    ];
  });
}

export function ArrowEdgeView({ id, data, selected, markerEnd }: EdgeProps<ArrowEdge>) {
  const route = data?.route;
  const path = useMemo(() => routePath(route ?? []), [route]);
  const at = data?.labelAt;
  const { doc, canEdit } = useBoard();
  const [editing, setEditing] = useState(false);
  const [label, setLabel] = useState(data?.label ?? "");
  useEffect(() => setLabel(data?.label ?? ""), [data?.label]);
  if (!route || !at) return null;
  const save = () => {
    setEditing(false);
    if (label.trim() !== (data?.label ?? "")) updateArrow(doc, id, { label: label.trim() || null });
  };
  const animation = data?.animation ?? "none";
  const sketch = data?.sketch;
  return (
    <>
      {sketch && <SketchedArrow id={id} route={route} color={data?.color} sketch={sketch} selected={selected} />}
      <BaseEdge
        id={id}
        path={path}
        {...(sketch || !markerEnd ? {} : { markerEnd })}
        interactionWidth={16}
        className={data?.animation ? `board-arrow-${data.animation}` : undefined}
        style={
          sketch
            ? // The hand-drawn arrow shows; this line only animates (dashes moving) or stays out of sight.
              data?.animation
              ? { stroke: data?.color ?? "var(--board-arrow)", strokeWidth: sketch.strokeWidth, opacity: 0.6 }
              : { stroke: "transparent", strokeWidth: sketch.strokeWidth }
            : { stroke: data?.color ?? "var(--board-arrow)", strokeWidth: selected ? 2.5 : 1.75 }
        }
      />
      {(editing || data?.label || (selected && canEdit)) && (
        <EdgeLabelRenderer>
          <div
            className="board-edge-label nodrag nopan"
            style={{ transform: `translate(-50%, -50%) translate(${at.x}px, ${at.y}px)` }}
            onDoubleClick={() => canEdit && setEditing(true)}
          >
            {editing ? (
              <input
                // biome-ignore lint/a11y/noAutofocus: opened by double-clicking the label, to type it
                autoFocus
                className="w-32 bg-transparent text-center outline-none"
                value={label}
                maxLength={200}
                aria-label="Arrow label"
                onChange={(e) => setLabel(e.target.value)}
                onBlur={save}
                onKeyDown={(e) => {
                  e.stopPropagation();
                  if (e.key === "Enter") save();
                  if (e.key === "Escape") {
                    setLabel(data?.label ?? "");
                    setEditing(false);
                  }
                }}
              />
            ) : (
              data?.label || <span className="text-muted-foreground">Double-click to label</span>
            )}
            {selected && canEdit && !editing && (
              <button
                type="button"
                className={`board-arrow-animate ${data?.animation ? "active" : ""}`}
                title={ANIMATION_LABEL[animation]}
                aria-label={ANIMATION_LABEL[animation]}
                aria-pressed={Boolean(data?.animation)}
                onClick={(e) => {
                  e.stopPropagation();
                  updateArrow(doc, id, { animation: NEXT_ANIMATION[animation] });
                }}
              >
                <Sparkles className="size-3" />
                {data?.animation === "slow" && <span>slow</span>}
              </button>
            )}
          </div>
        </EdgeLabelRenderer>
      )}
    </>
  );
}

/** A [[link]] between two docs on the board, or a doc's link to a comment: dashed, and follows the docs' text. */
export function LinkEdgeView({ id, data, markerEnd }: EdgeProps<LinkEdge>) {
  const route = data?.route;
  const path = useMemo(() => routePath(route ?? []), [route]);
  if (!route) return null;
  return (
    <BaseEdge
      id={id}
      path={path}
      {...(markerEnd ? { markerEnd } : {})}
      style={{ stroke: "var(--board-link)", strokeWidth: 1.5, strokeDasharray: "6 5" }}
    />
  );
}

export const edgeTypes = { arrow: ArrowEdgeView, link: LinkEdgeView };

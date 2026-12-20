import { cn } from "@pinmeld/ui/lib/utils";
import { Handle, type Node, NodeResizer, Position } from "@xyflow/react";
import type { ReactNode } from "react";
import { useBoard } from "./boardContext";
import { updateCard } from "./boardModel";
import type { Card } from "./boardTypes";

/** What every card on a board has: its frame, the points arrows join at, and its buttons. */

/** What a card's node carries: the card as stored. */
export type CardNode = Node<{ card: Card }, Card["type"]>;

/** Handles on all four sides; with loose connections any of them starts or ends an arrow. */
export function Handles() {
  return (
    <>
      {[Position.Top, Position.Right, Position.Bottom, Position.Left].map((p) => (
        <Handle key={p} id={p} type="source" position={p} className="board-handle" />
      ))}
    </>
  );
}

/** A card's frame: the outline others' selections show in, handles for arrows, and the resize grips when selected. */
export function Frame({
  id,
  selected,
  minWidth = 140,
  minHeight = 60,
  className,
  style,
  children,
}: {
  id: string;
  selected: boolean;
  minWidth?: number;
  minHeight?: number;
  className?: string;
  style?: React.CSSProperties | undefined;
  children: ReactNode;
}) {
  const { doc, canEdit, selectedBy } = useBoard();
  const others = selectedBy.get(id);
  return (
    <>
      {canEdit && (
        <NodeResizer
          isVisible={selected}
          minWidth={minWidth}
          minHeight={minHeight}
          lineClassName="board-resize-line"
          handleClassName="board-resize-handle"
          onResizeEnd={(_, p) => updateCard(doc, id, { x: p.x, y: p.y, w: p.width, h: p.height })}
        />
      )}
      {others?.length ? (
        <div className="board-selected-by" aria-hidden="true">
          {others.map((o) => (
            <span key={o.name + o.color} style={{ background: o.color }}>
              {o.name}
            </span>
          ))}
        </div>
      ) : null}
      <div
        className={cn("board-card", selected && "board-card-selected", className)}
        style={{
          ...style,
          ...(others?.length
            ? { boxShadow: others.map((o, i) => `0 0 0 ${2 + i * 2}px ${o.color}`).join(", ") }
            : null),
        }}
      >
        {children}
      </div>
      {canEdit && <Handles />}
    </>
  );
}

export function CardButton({
  title,
  onClick,
  disabled,
  children,
}: {
  title: string;
  onClick: () => void;
  disabled?: boolean;
  children: ReactNode;
}) {
  return (
    <button
      type="button"
      className="nodrag grid size-6 shrink-0 place-items-center rounded-md text-muted-foreground hover:bg-muted hover:text-foreground disabled:hidden [&_svg]:size-3.5"
      title={title}
      aria-label={title}
      disabled={disabled}
      onClick={onClick}
    >
      {children}
    </button>
  );
}

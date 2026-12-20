import { cn } from "@pinmeld/ui/lib/utils";
import { type NodeProps, NodeResizer } from "@xyflow/react";
import { Lock } from "lucide-react";
import { useEffect, useMemo, useRef, useState } from "react";
import type * as Y from "yjs";
import { useBoard } from "../boardContext";
import { removeCards, updateCard } from "../boardModel";
import type { ShapeCard } from "../boardTypes";
import { type CardNode, Handles } from "../cardFrame";
import { useSharedText } from "../cards";
import { setText } from "../noteText";
import { drawShape } from "./shapeDraw";
import { CONTAINERS, EDIT_SHAPE, FONTS, LINEAR, scalePoints } from "./shapeModel";

/** The theme's ink: what "no colour picked" draws in. */
const INK = "var(--board-ink)";

/**
 * A drawing on the board. Only its lines (or its inside, when it's filled) take the pointer, so a click in an empty
 * rectangle reaches what's under it, as on paper. Double-click a box shape to write its label, or free text to edit it.
 */
export function ShapeNode({ id, data, selected, width, height }: NodeProps<CardNode>) {
  const card = data.card as ShapeCard;
  const { doc, canEdit, selectedBy } = useBoard();
  const others = selectedBy.get(id);
  // While it's being resized, draw it at the size it's being dragged to.
  const w = width ?? card.w;
  const h = height ?? card.h;
  const points = useMemo(
    () => (card.points ? scalePoints(card.points, card, { w, h }) : undefined),
    [card.points, card, w, h],
  );
  const drawn = useMemo(() => drawShape({ ...card, points }, w, h, INK), [card, points, w, h]);
  const [editing, setEditing] = useState(false);
  const editable = canEdit && !card.locked;
  const hasText = card.kind === "text" || CONTAINERS.has(card.kind);

  // Double-clicking inside an empty shape, or clicking in it with the text tool, reaches the board, which asks it here.
  useEffect(() => {
    if (!editable || !hasText) return;
    const onEdit = (e: Event) => (e as CustomEvent<string>).detail === id && setEditing(true);
    window.addEventListener(EDIT_SHAPE, onEdit);
    return () => window.removeEventListener(EDIT_SHAPE, onEdit);
  }, [editable, hasText, id]);

  // A new text shape opens ready to type in.
  useEffect(() => {
    if (card.kind === "text" && editable && card.text && card.text.length === 0 && justAdded.delete(id))
      setEditing(true);
  }, [card.kind, card.text, editable, id]);

  // Clicking away from a shape that's being written in ends the writing, even if its box never got the focus.
  const wasSelected = useRef(selected);
  useEffect(() => {
    if (wasSelected.current && !selected) {
      setEditing(false);
      // Free text left empty (say, by a writer who closed the tab mid-way) goes once it's clicked away from.
      if (card.kind === "text" && editable && card.text?.toString().trim() === "") removeCards(doc, [id]);
    }
    wasSelected.current = selected;
  }, [selected, card.kind, card.text, editable, doc, id]);

  const ink = card.stroke ?? INK;
  const slack = Math.max(10, card.strokeWidth + 8);
  return (
    <div
      className={cn("board-shape", selected && "board-shape-selected", card.kind === "text" && "board-shape-text")}
      style={{ width: w, height: card.kind === "text" ? undefined : h, opacity: card.opacity / 100 }}
      onDoubleClick={(e) => {
        if (!editable || !hasText) return;
        e.stopPropagation();
        setEditing(true);
      }}
    >
      {editable && card.kind !== "text" && (
        <NodeResizer
          isVisible={selected}
          minWidth={LINEAR.has(card.kind) ? 2 : 8}
          minHeight={LINEAR.has(card.kind) ? 2 : 8}
          lineClassName="board-resize-line"
          handleClassName="board-resize-handle"
          onResizeEnd={(_, p) =>
            updateCard(doc, id, {
              x: p.x,
              y: p.y,
              w: p.width,
              h: p.height,
              ...(card.points ? { points: scalePoints(card.points, card, { w: p.width, h: p.height }) } : null),
            })
          }
        />
      )}
      {editable && card.kind === "text" && (
        <NodeResizer
          isVisible={selected}
          minWidth={24}
          minHeight={10}
          lineClassName="board-resize-line"
          handleClassName="board-resize-handle"
          onResizeEnd={(_, p) => updateCard(doc, id, { x: p.x, y: p.y, w: p.width })}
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
      {card.kind !== "text" && (
        <svg
          className="board-shape-svg"
          width={w}
          height={h}
          viewBox={`0 0 ${w} ${h}`}
          aria-hidden="true"
          style={others?.length ? { filter: `drop-shadow(0 0 2px ${others[0]!.color})` } : undefined}
        >
          {drawn.paths.map((p, i) =>
            p.paint === "fill" ? (
              <path key={i} d={p.d} style={{ fill: p.color, stroke: "none" }} />
            ) : (
              <path
                key={i}
                d={p.d}
                style={{ fill: "none", stroke: p.color, strokeWidth: p.width, strokeDasharray: p.dash }}
                strokeLinecap="round"
                strokeLinejoin="round"
              />
            ),
          )}
          <path
            className="board-shape-hit"
            d={drawn.hit}
            style={{
              strokeWidth: slack,
              pointerEvents: drawn.hitInside || (hasText && card.text?.length) ? "all" : "stroke",
            }}
          />
        </svg>
      )}
      {hasText && card.text && (
        <ShapeText card={card} text={card.text} editing={editing} onDone={() => setEditing(false)} ink={ink} />
      )}
      {selected && card.locked && (
        <span className="board-shape-lock" title="Locked">
          <Lock className="size-3" />
        </span>
      )}
      {editable && card.kind !== "draw" && !LINEAR.has(card.kind) && <Handles />}
      {editing && <EmptyRemover id={id} text={card.text} kind={card.kind} doc={doc} />}
    </div>
  );
}

/** Text shapes added this session that should open for typing: the board marks them as it adds them. */
export const justAdded = new Set<string>();

function ShapeText({
  card,
  text,
  editing,
  onDone,
  ink,
}: {
  card: ShapeCard;
  text: Y.Text;
  editing: boolean;
  onDone: () => void;
  ink: string;
}) {
  const area = useRef<HTMLTextAreaElement>(null);
  const value = useSharedText(text, area);
  useEffect(() => {
    if (editing) {
      area.current?.focus();
      area.current?.select();
    }
  }, [editing]);
  const style: React.CSSProperties = {
    fontFamily: FONTS[card.font],
    fontSize: card.fontSize,
    lineHeight: 1.25,
    textAlign: card.align,
    color: ink,
  };
  const label = card.kind !== "text";
  if (editing)
    return (
      <div className={cn("board-shape-label", label ? "board-shape-label-box" : "")}>
        <textarea
          ref={area}
          className="board-shape-input nodrag nowheel nopan"
          style={style}
          value={value}
          rows={Math.max(1, value.split("\n").length)}
          aria-label={label ? "Label" : "Text"}
          placeholder={label ? "" : "Text"}
          onChange={(e) => setText(text, e.target.value)}
          onBlur={onDone}
          onKeyDown={(e) => {
            e.stopPropagation(); // Backspace and Delete edit the text, not the board
            if (e.key === "Escape" || (e.key === "Enter" && (e.metaKey || e.ctrlKey))) e.currentTarget.blur();
          }}
        />
      </div>
    );
  if (!value) return null;
  return (
    <div className={cn("board-shape-label", label ? "board-shape-label-box" : "")}>
      <div className="board-shape-words" style={style}>
        {value}
      </div>
    </div>
  );
}

/** When editing ends, free text left empty goes away (as it does on paper: nothing was written). */
function EmptyRemover({ id, text, kind, doc }: { id: string; text?: Y.Text | undefined; kind: string; doc: Y.Doc }) {
  useEffect(
    () => () => {
      if (kind === "text" && text && text.toString().trim() === "") removeCards(doc, [id]);
    },
    [id, text, kind, doc],
  );
  return null;
}

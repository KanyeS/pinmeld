import { Button } from "@pinmeld/ui/components/button";
import { useReactFlow } from "@xyflow/react";
import { ArrowLeft } from "lucide-react";
import { type ReactNode, useMemo, useState } from "react";
import type * as Y from "yjs";
import { type GraphItem, type GraphLink, GraphPane } from "@/components/graph/GraphPane";
import { absolutePosition } from "./boardModel";
import { type BoardNames, cardLabel } from "./boardSearch";
import type { Arrow, Card } from "./boardTypes";
import type { Placed } from "./shapes/arrange";
import { spreadOut } from "./shapes/spreadOut";

/** Each kind of card's dot: its icon, its colour, and what the legend calls it. */
const LOOKS: Record<Card["type"], { icon: string; color: string; name: string }> = {
  doc: { icon: "file-text", color: "#3E63DD", name: "Docs" },
  note: { icon: "sticky-note", color: "#E8A100", name: "Notes" },
  image: { icon: "image", color: "#7C8594", name: "Pictures" },
  link: { icon: "link-2", color: "#0D9488", name: "Links" },
  column: { icon: "columns-3", color: "#7C8594", name: "Columns" },
  task: { icon: "square-check", color: "#8E4EC6", name: "Tasks" },
  chart: { icon: "chart-line", color: "#30A46C", name: "Charts" },
  table: { icon: "table-2", color: "#0090FF", name: "Tables" },
  shape: { icon: "shapes", color: "#A1A1AA", name: "Text and shapes" },
};

/** Drawn lines aren't things on the board so much as marks on it: they're left off the graph. */
function onGraph(card: Card): boolean {
  return !(card.type === "shape" && (card.kind === "line" || card.kind === "arrow" || card.kind === "draw"));
}

/**
 * The board as a graph, over the board itself: a dot per card, its arrows (and the columns cards sit in) as links, laid
 * out by forces so what's tied together clusters. Much easier to read than hundreds of cards in rows. A click goes back
 * to the board with that card selected and in view.
 */
export function BoardGraph({
  cards,
  arrows,
  names,
  onPick,
  onClose,
}: {
  cards: Card[];
  arrows: Arrow[];
  names: BoardNames;
  onPick: (cardId: string) => void;
  onClose: () => void;
}) {
  const shown = useMemo(() => cards.filter(onGraph), [cards]);
  const items = useMemo<GraphItem[]>(
    () =>
      shown.map((c) => ({
        id: c.id,
        label: cardLabel(c, names),
        color: LOOKS[c.type].color,
        icon: LOOKS[c.type].icon,
      })),
    [shown, names],
  );
  const links = useMemo<GraphLink[]>(
    () => [
      ...arrows.map((a) => ({ from: a.from, to: a.to })),
      ...shown.flatMap((c) => (c.parent ? [{ from: c.id, to: c.parent }] : [])),
    ],
    [arrows, shown],
  );
  const kinds = useMemo(() => [...new Set(shown.map((c) => c.type))], [shown]);

  return (
    <div className="absolute inset-0 z-20">
      <GraphPane
        items={items}
        links={links}
        onOpen={(id) => onPick(id)}
        settingsKey="pinmeld.board.graph"
        ariaLabel="Graph of the board's cards and the arrows between them"
        searchLabel="Find a card…"
        controls={
          <Button size="sm" variant="outline" onClick={onClose} className="bg-background">
            <ArrowLeft /> Back to the board
          </Button>
        }
        legend={
          <span className="flex flex-wrap items-center gap-x-3 gap-y-1">
            {kinds.map((k) => (
              <span key={k} className="inline-flex items-center gap-1">
                <span className="size-2.5 rounded-full" style={{ background: LOOKS[k].color }} aria-hidden />
                {LOOKS[k].name}
              </span>
            ))}
          </span>
        }
      />
    </div>
  );
}

/**
 * The board's graph view and "Spread out like the graph", for the board's canvas: `overlay` is drawn over the board while
 * the graph is shown, and a click there goes back to the board with that card selected and in view.
 */
export function useGraphView({
  doc,
  cards,
  arrows,
  names,
  select,
}: {
  doc: Y.Doc;
  cards: Card[];
  arrows: Arrow[];
  names: BoardNames;
  select: (ids: Iterable<string>) => void;
}): { show: () => void; spreadOut: () => void; overlay: ReactNode } {
  const flow = useReactFlow();
  const [open, setOpen] = useState(false);

  const showCard = (id: string) => {
    setOpen(false);
    select([id]);
    const byId = new Map(cards.map((c) => [c.id, c]));
    const card = byId.get(id);
    if (!card) return;
    const at = absolutePosition(card, byId);
    const drawn = flow.getNode(id);
    const w = drawn?.measured?.width ?? card.w;
    const h = drawn?.measured?.height ?? card.h;
    void flow.setCenter(at.x + w / 2, at.y + h / 2, { duration: 400, zoom: Math.max(flow.getZoom(), 0.8) });
  };

  /** Spreads the cards out as they're drawn now (cards grow with their content), then shows the whole board. */
  const spread = () => {
    const ids = new Set(cards.map((c) => c.id));
    const boxes: Placed[] = flow.getNodes().flatMap((n) =>
      ids.has(n.id)
        ? [
            {
              id: n.id,
              x: n.position.x,
              y: n.position.y,
              w: n.measured?.width ?? n.width ?? 0,
              h: n.measured?.height ?? n.height ?? 0,
            },
          ]
        : [],
    );
    if (spreadOut(doc, cards, boxes, arrows) > 0)
      requestAnimationFrame(() => void flow.fitView({ padding: 0.1, duration: 500 }));
  };

  const overlay = open && (
    // The board's own handlers (double-click to add a note, keys, drops) aren't for the graph.
    // biome-ignore lint/a11y/noStaticElementInteractions: only stops the board's handlers; the graph has its own
    <div
      className="contents"
      onDoubleClick={(e) => e.stopPropagation()}
      onKeyDown={(e) => {
        e.stopPropagation();
        if (e.key === "Escape") setOpen(false);
      }}
      onDragOver={(e) => e.stopPropagation()}
      onDrop={(e) => e.stopPropagation()}
    >
      <BoardGraph cards={cards} arrows={arrows} names={names} onPick={showCard} onClose={() => setOpen(false)} />
    </div>
  );
  return { show: () => setOpen(true), spreadOut: spread, overlay };
}

import { cn } from "@pinmeld/ui/lib/utils";
import { Panel, useReactFlow } from "@xyflow/react";
import { Search, X } from "lucide-react";
import { useEffect, useId, useMemo, useRef, useState } from "react";
import { absolutePosition } from "./boardModel";
import { type BoardNames, searchBoard } from "./boardSearch";
import type { Card } from "./boardTypes";

/** How many hits the list shows; the rest are counted. */
const LISTED = 8;

/**
 * Finds cards on the board by their words (notes, doc and task titles, tables, links, columns, text) and takes the
 * view to the one picked, selecting it. Ctrl/⌘+F on the board opens it.
 */
export function BoardSearch({
  cards,
  names,
  onPick,
}: {
  cards: Card[];
  names: BoardNames;
  onPick: (id: string) => void;
}) {
  const flow = useReactFlow();
  const [query, setQuery] = useState("");
  const [active, setActive] = useState(0);
  const input = useRef<HTMLInputElement>(null);
  const listId = useId();
  const found = useMemo(() => searchBoard(cards, query, names), [cards, query, names]);
  const listed = found.slice(0, LISTED);

  useEffect(() => {
    const onKey = (e: globalThis.KeyboardEvent) => {
      if (!(e.ctrlKey || e.metaKey) || e.key.toLowerCase() !== "f") return;
      const inBoard = document.activeElement?.closest(".board-canvas") ?? document.querySelector(".board-canvas:hover");
      if (!inBoard || !input.current || !inBoard.contains(input.current)) return;
      e.preventDefault();
      input.current.focus();
      input.current.select();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, []);

  const pick = (id: string) => {
    const byId = new Map(cards.map((c) => [c.id, c]));
    const card = byId.get(id);
    if (!card) return;
    const at = absolutePosition(card, byId);
    const size = flow.getNode(id)?.measured;
    const w = size?.width ?? card.w;
    const h = size?.height ?? card.h;
    void flow.setCenter(at.x + w / 2, at.y + h / 2, { duration: 400, zoom: Math.max(flow.getZoom(), 0.8) });
    onPick(id);
  };

  return (
    <Panel position="top-right" className="board-search">
      <div className="flex items-center gap-1.5 px-2">
        <Search className="size-3.5 shrink-0 text-muted-foreground" aria-hidden />
        <input
          ref={input}
          type="search"
          value={query}
          placeholder="Find on the board…"
          aria-label="Find a card on the board"
          aria-controls={listId}
          aria-activedescendant={listed[active] ? `${listId}-${active}` : undefined}
          className="h-7 w-full bg-transparent outline-none"
          onChange={(e) => {
            setQuery(e.target.value);
            setActive(0);
          }}
          onKeyDown={(e) => {
            // Keys typed here are the search's, not the board's shortcuts.
            e.stopPropagation();
            if (e.key === "ArrowDown") {
              e.preventDefault();
              setActive((a) => Math.min(a + 1, listed.length - 1));
            } else if (e.key === "ArrowUp") {
              e.preventDefault();
              setActive((a) => Math.max(a - 1, 0));
            } else if (e.key === "Enter" && listed[active]) {
              e.preventDefault();
              pick(listed[active].id);
            } else if (e.key === "Escape") {
              setQuery("");
              input.current?.blur();
            }
          }}
        />
        {query && (
          <button type="button" aria-label="Clear the search" onClick={() => setQuery("")}>
            <X className="size-3.5 text-muted-foreground hover:text-foreground" />
          </button>
        )}
      </div>
      {query.trim() && (
        <div id={listId} role="listbox" className="border-t">
          {listed.length === 0 ? (
            <p className="px-2 py-1.5 text-muted-foreground">Nothing on the board matches.</p>
          ) : (
            listed.map((hit, i) => (
              <div
                key={hit.id}
                id={`${listId}-${i}`}
                role="option"
                aria-selected={i === active}
                tabIndex={-1}
                className={cn("flex cursor-pointer items-baseline gap-2 px-2 py-1", i === active && "bg-accent")}
                onMouseEnter={() => setActive(i)}
                onMouseDown={(e) => e.preventDefault()}
                onClick={() => pick(hit.id)}
              >
                <span className="min-w-0 flex-1 truncate">{hit.label}</span>
                <span className="shrink-0 text-muted-foreground">{hit.kind}</span>
              </div>
            ))
          )}
          {found.length > LISTED && (
            <p className="border-t px-2 py-1 text-muted-foreground">{found.length - LISTED} more</p>
          )}
        </div>
      )}
    </Panel>
  );
}

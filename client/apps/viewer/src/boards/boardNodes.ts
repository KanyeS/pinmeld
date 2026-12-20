import { defined } from "@pinmeld/json";
import { useEffect, useMemo, useState } from "react";
import * as Y from "yjs";
import type { AwarenessUser, DocSession } from "@/docs/collab";
import { arrowsOf, cardsOf, readArrows, readCards } from "./boardModel";
import type { Arrow, Card } from "./boardTypes";
import type { CardNode } from "./cardFrame";
import type { BoardNode } from "./cards";

/** What's on a board as the canvas draws it, kept up to date as people change it, and who else is on it. */

/** Cards and arrows as stored, re-read whenever anyone changes them (typing in a note doesn't count). */
export function useBoardContents(doc: Y.Doc) {
  const [cards, setCards] = useState<Card[]>(() => readCards(doc));
  const [arrows, setArrows] = useState<Arrow[]>(() => readArrows(doc));
  useEffect(() => {
    const onCards = (events: Y.YEvent<Y.AbstractType<unknown>>[]) => {
      if (events.every((e) => e.target instanceof Y.Text)) return;
      setCards(readCards(doc));
    };
    const onArrows = () => setArrows(readArrows(doc));
    cardsOf(doc).observeDeep(onCards);
    arrowsOf(doc).observeDeep(onArrows);
    setCards(readCards(doc));
    setArrows(readArrows(doc));
    return () => {
      cardsOf(doc).unobserveDeep(onCards);
      arrowsOf(doc).unobserveDeep(onArrows);
    };
  }, [doc]);
  return { cards, arrows };
}

export type Box = { x: number; y: number; w: number; h: number };

/** Others' awareness on the board: their pointer, the box they're dragging to select, and what they have selected. */
export function usePeersOnBoard(session: DocSession) {
  const [version, setVersion] = useState(0);
  useEffect(() => {
    // Only others' changes: this person's own pointer and selection needn't redraw the board.
    const bump = (_: unknown, origin: unknown) => origin !== "local" && setVersion((v) => v + 1);
    session.awareness.on("change", bump);
    return () => session.awareness.off("change", bump);
  }, [session]);
  return useMemo(() => {
    void version;
    const pointers: { peerId: string; name: string; color: string; x: number; y: number }[] = [];
    const marquees: { peerId: string; name: string; color: string; box: Box }[] = [];
    const lasers: { peerId: string; color: string; points: { x: number; y: number }[] }[] = [];
    const selectedBy = new Map<string, { name: string; color: string }[]>();
    for (const [clientId, state] of session.awareness.getStates()) {
      if (clientId === session.doc.clientID) continue;
      const user = state.user as AwarenessUser | undefined;
      if (!user) continue;
      const pointer = state.board as { x: number; y: number } | null | undefined;
      if (pointer) pointers.push({ peerId: user.peerId, name: user.name, color: user.color, ...pointer });
      const laser = state.laser as number[] | null | undefined;
      if (Array.isArray(laser) && laser.length >= 4) {
        const points = [];
        for (let i = 0; i + 1 < laser.length; i += 2) points.push({ x: laser[i]!, y: laser[i + 1]! });
        lasers.push({ peerId: user.peerId, color: user.color, points });
      }
      const marquee = state.marquee as Box | null | undefined;
      if (marquee) marquees.push({ peerId: user.peerId, name: user.name, color: user.color, box: marquee });
      for (const id of (state.selection as string[] | undefined) ?? []) {
        selectedBy.set(id, [...(selectedBy.get(id) ?? []), { name: user.name, color: user.color }]);
      }
    }
    return { pointers, marquees, selectedBy, lasers };
  }, [session, version]);
}

/** Cards whose height follows their content. The rest are as tall as stored. */
const FIXED_HEIGHT = new Set<Card["type"]>(["image", "column", "chart"]);

export function toNode(card: Card, cardIds: Set<string>, previous: BoardNode | undefined, canEdit: boolean): CardNode {
  if (card.type === "shape") {
    const keep = previous?.dragging || previous?.resizing;
    return defined({
      id: card.id,
      type: "shape" as const,
      className: "board-shape-node",
      position: keep && previous ? previous.position : { x: card.x, y: card.y },
      data: { card },
      width: keep && previous?.width ? previous.width : card.w,
      // Free text is as tall as its words.
      height: card.kind === "text" ? undefined : keep && previous?.height ? previous.height : card.h,
      zIndex: card.z + 1,
      selected: previous?.selected,
      dragging: previous?.dragging,
      measured: previous?.measured,
      draggable: canEdit && !card.locked,
      deletable: !card.locked,
      connectable: canEdit && card.kind !== "line" && card.kind !== "arrow" && card.kind !== "draw",
    });
  }
  const fixed = FIXED_HEIGHT.has(card.type) || (card.type === "doc" && !!card.expanded);
  const parentId = card.parent && cardIds.has(card.parent) ? card.parent : undefined;
  const keep = previous?.dragging || previous?.resizing; // this person is moving it: their copy wins until they let go
  return defined({
    id: card.id,
    type: card.type,
    position: keep && previous ? previous.position : { x: card.x, y: card.y },
    data: { card },
    parentId,
    width: keep && previous?.width ? previous.width : card.w,
    height: fixed ? (keep && previous?.height ? previous.height : card.h) : undefined,
    zIndex: card.type === "column" ? 0 : card.z + 1,
    selected: previous?.selected,
    dragging: previous?.dragging,
    measured: previous?.measured,
    draggable: canEdit && !card.locked,
    deletable: !card.locked,
    connectable: canEdit,
    dragHandle: card.type === "doc" && card.expanded ? ".board-drag" : undefined,
    style:
      card.type === "doc" && card.expanded ? undefined : { minHeight: FIXED_HEIGHT.has(card.type) ? undefined : 40 },
  });
}

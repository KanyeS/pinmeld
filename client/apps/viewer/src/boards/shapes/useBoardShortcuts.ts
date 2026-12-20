import { dataUrlPicture } from "@pinmeld/docs/pictures";
import type { ReactFlowInstance } from "@xyflow/react";
import { type RefObject, useEffect, useRef } from "react";
import type * as Y from "yjs";
import { addCard, cardsOf, moveCards, removeCards } from "../boardModel";
import type { BoardExportData } from "../boardSvg";
import type { Card } from "../boardTypes";
import type { BoardNode } from "../cards";
import type { BoardEdge } from "../edges";
import { pasteOrDrop, uploadImage } from "../media";
import {
  copyCards,
  duplicate,
  group,
  isClip,
  layer,
  outerGroup,
  pasteClip,
  setLocked,
  ungroup,
  withGroups,
} from "./arrange";
import { toClipboardText } from "./excalidraw";
import { fromClipboardText, type PendingImage } from "./fromExcalidraw";
import { GRID, TOOL_KEYS, type Tools } from "./tools";

type Pt = { x: number; y: number };

export interface ShortcutOptions {
  doc: Y.Doc;
  boardId: string;
  canEdit: boolean;
  flow: ReactFlowInstance<BoardNode, BoardEdge>;
  wrapper: RefObject<HTMLDivElement | null>;
  tools: Tools;
  cards: Card[];
  /** Selects these cards (and only these). */
  select: (ids: Iterable<string>) => void;
  /** Where something pasted goes when the pointer isn't over the board. */
  centreOfView: () => Pt;
  /** What a copied card shows that isn't stored on it (a doc's title), for Excalidraw's copy. */
  describe: (fields: Record<string, unknown>) => Partial<BoardExportData["items"][number]>;
}

/** Whether a key or paste is for a text field rather than the board. */
export function isTyping(target: EventTarget | null): boolean {
  const el = target as HTMLElement | null;
  return !!el && (el.isContentEditable || ["INPUT", "TEXTAREA", "SELECT"].includes(el.tagName));
}

/**
 * The board's keyboard and clipboard, while the pointer is over it (or something on it has focus):
 * - tools by letter or number, Q to keep the tool, Escape to put it down (or clear the selection);
 * - Ctrl A select all, Ctrl D duplicate, Ctrl G / Ctrl Shift G group and ungroup, Ctrl Shift L lock, Ctrl [ and ] (with
 *   Shift: all the way) to send back and bring forward, Ctrl ' for the grid, arrow keys to nudge;
 * - copy and cut as Excalidraw's clipboard (with our own exact copy inside), paste of either, and of links and pictures;
 * - a press on one card of a group picks the whole group, so it moves as one.
 * Returns the pointer's place on the board, which the board keeps up to date, for pasting where it is.
 */
export function useBoardShortcuts(options: ShortcutOptions): RefObject<Pt | null> {
  const pointer = useRef<Pt | null>(null);
  const latest = useRef(options);
  latest.current = options;
  const { doc, flow, wrapper } = options;

  useEffect(() => {
    const over = () => !!wrapper.current?.matches(":hover, :focus-within");
    const selectedIds = () =>
      flow
        .getNodes()
        .filter((n) => n.selected && n.type !== "comment")
        .map((n) => n.id);

    // On Linux the middle button pastes the last text picked out (it's how the button moves text there), which on a
    // board would put a copy of what was copied down. The middle button is for moving the board, so that paste is let go.
    let middleAt = 0;
    const onMiddle = (e: PointerEvent) => {
      if (e.button === 1) middleAt = e.timeStamp;
    };
    const onPaste = (e: ClipboardEvent) => {
      const { canEdit, boardId, select, centreOfView } = latest.current;
      if (!canEdit || !e.clipboardData || isTyping(e.target) || !over()) return;
      if (e.timeStamp - middleAt < 1000) {
        e.preventDefault();
        return;
      }
      e.preventDefault();
      const at = pointer.current ?? centreOfView();
      const text = e.clipboardData.getData("text/plain");
      const pasted = text ? fromClipboardText(text) : null;
      if (!pasted || !isClip(pasted)) {
        void pasteOrDrop(doc, boardId, e.clipboardData, centreOfView());
        return;
      }
      if (pasted.cards.length) select(pasteClip(doc, pasted, { at }));
      if ("images" in pasted && pasted.images?.length) placeImages(pasted.cards, pasted.images, at);
    };

    // Pictures in a drawing copied from Excalidraw: uploaded, then put where they were beside what came with them.
    const placeImages = (cards: { fields: Record<string, unknown> }[], images: PendingImage[], at: Pt) => {
      const left = Math.min(...cards.map((c) => Number(c.fields.x) || 0), ...images.map((i) => i.x));
      const top = Math.min(...cards.map((c) => Number(c.fields.y) || 0), ...images.map((i) => i.y));
      for (const image of images) {
        // Only pictures carried in the clipboard itself, decoded here: a drawing pasted from anywhere mustn't make this
        // page fetch an address it names (Pinmeld's own API among them).
        const blob = dataUrlPicture(image.dataURL);
        if (!blob) continue;
        void uploadImage(latest.current.boardId, blob)
          .then((mediaId) =>
            addCard(
              doc,
              { x: at.x + image.x - left, y: at.y + image.y - top },
              { type: "image", mediaId, w: Math.round(image.w), h: Math.round(image.h) },
            ),
          )
          .catch(() => undefined);
      }
    };

    const onCopy = (e: ClipboardEvent, cut = false) => {
      if (!e.clipboardData || isTyping(e.target) || !over()) return;
      const ids = selectedIds();
      if (!ids.length) return;
      e.preventDefault();
      e.clipboardData.setData("text/plain", toClipboardText(doc, copyCards(doc, ids), latest.current.describe));
      if (cut && latest.current.canEdit) {
        removeCards(
          doc,
          ids.filter((id) => cardsOf(doc).get(id)?.get("locked") !== true),
        );
      }
    };
    const onCut = (e: ClipboardEvent) => onCopy(e, true);

    /** Keys without Ctrl: tools, Escape, nudging. Returns whether the key was the board's. */
    const plainKey = (e: KeyboardEvent, key: string, selected: string[]): boolean => {
      const { tools, select } = latest.current;
      if (key === "escape") {
        if (tools.tool !== "select") tools.setTool("select");
        else select([]);
        return true;
      }
      if (key === "q") {
        tools.setKeepTool(!tools.keepTool);
        return true;
      }
      const tool = TOOL_KEYS[key];
      if (tool && !e.shiftKey) {
        tools.setTool(tool);
        return true;
      }
      // Arrow keys nudge the selection (Shift: a grid step).
      const step = e.shiftKey ? GRID : 1;
      const nudge = { arrowleft: [-step, 0], arrowright: [step, 0], arrowup: [0, -step], arrowdown: [0, step] }[key];
      if (!nudge || !selected.length) return false;
      moveCards(
        doc,
        selected.flatMap((id) => {
          const map = cardsOf(doc).get(id);
          if (!map || map.get("locked") === true || map.get("parent")) return [];
          return [{ id, x: Number(map.get("x")) + nudge[0]!, y: Number(map.get("y")) + nudge[1]! }];
        }),
      );
      return true;
    };

    /** Keys with Ctrl (or ⌘): arranging the selection. Returns whether the key was the board's. */
    const modKey = (e: KeyboardEvent, key: string, selected: string[]): boolean => {
      const { tools, select } = latest.current;
      if (key === "a" && !e.shiftKey) {
        select(
          flow
            .getNodes()
            .filter((n) => n.type !== "comment")
            .map((n) => n.id),
        );
        return true;
      }
      if (key === "'") {
        tools.setGrid(!tools.grid);
        return true;
      }
      if (!selected.length) return false;
      if (key === "d") select(duplicate(doc, selected));
      else if (key === "g" && e.shiftKey) ungroup(doc, selected);
      else if (key === "g") group(doc, selected);
      else if (key === "l" && e.shiftKey)
        setLocked(doc, selected, !selected.every((id) => cardsOf(doc).get(id)?.get("locked") === true));
      else if (e.code === "BracketRight") layer(doc, selected, e.shiftKey ? "front" : "forward");
      else if (e.code === "BracketLeft") layer(doc, selected, e.shiftKey ? "back" : "backward");
      else return false;
      return true;
    };

    // Heard before the app's own shortcuts (K is also "previous in the list"), which leave a key the board took.
    const onKey = (e: KeyboardEvent) => {
      if (!latest.current.canEdit || isTyping(e.target) || e.defaultPrevented || !over() || e.altKey) return;
      if (e.target instanceof Element && e.target.closest('[role="dialog"], [role="menu"], [role="listbox"]')) return;
      const mod = e.metaKey || e.ctrlKey;
      const key = e.key.toLowerCase();
      const used = mod ? modKey(e, key, selectedIds()) : plainKey(e, key, selectedIds());
      if (used) e.preventDefault();
    };

    // Picking one card of a group picks the whole group (before the board starts dragging, so the group moves as one).
    const onDown = (e: PointerEvent) => {
      if (e.button !== 0) return;
      const id = (e.target as HTMLElement).closest(".react-flow__node")?.getAttribute("data-id");
      const { cards, select } = latest.current;
      const card = id ? cards.find((c) => c.id === id) : undefined;
      if (!id || !card || !outerGroup(card) || flow.getNode(id)?.selected) return;
      const keep = e.shiftKey || e.metaKey || e.ctrlKey ? selectedIds() : [];
      select([...keep, ...withGroups(cards, [id])]);
    };

    const el = wrapper.current;
    window.addEventListener("paste", onPaste);
    window.addEventListener("pointerdown", onMiddle, true);
    window.addEventListener("pointerup", onMiddle, true);
    window.addEventListener("copy", onCopy);
    window.addEventListener("cut", onCut);
    window.addEventListener("keydown", onKey, true);
    el?.addEventListener("pointerdown", onDown, true);
    return () => {
      window.removeEventListener("paste", onPaste);
      window.removeEventListener("pointerdown", onMiddle, true);
      window.removeEventListener("pointerup", onMiddle, true);
      window.removeEventListener("copy", onCopy);
      window.removeEventListener("cut", onCut);
      window.removeEventListener("keydown", onKey, true);
      el?.removeEventListener("pointerdown", onDown, true);
    };
  }, [doc, flow, wrapper]);

  return pointer;
}

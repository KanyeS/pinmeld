import { clampPosition, DEFAULT_POSITION, type PanelPosition, parsePosition } from "../lib/panelPosition";
import { remember } from "./call";
import { narrowPage } from "./dock";
import { FORM_CONTROLS, type HeaderOptions } from "./views/chrome";

/** A press that moves less than this is a click, not a drag. */
const DRAG_THRESHOLD_PX = 5;
/** Let go of within this far of the window's right-hand edge, the panel docks there. */
const DOCK_EDGE_PX = 24;
/** A docked panel's header dragged this far from the edge floats it. */
const UNDOCK_DRAG_PX = 80;
/** Where a panel floated by dragging lands: its right-hand edge this far right of the pointer… */
const FLOAT_UNDER_POINTER_PX = 40;
/** …and its bottom this far below it (about the floating panel's height, so the header is under the pointer). */
const FLOATING_HEIGHT_PX = 420;

const PINNED_HINT = "Pinned in place. Click the pin icon to unpin, then drag the header to move the panel.";

/**
 * Where the live panel sits, and dragging it there. The place and whether it's pinned are remembered in the
 * extension's storage, so they're the same on every site (and follow when another tab changes them).
 */
/** How long after the last resize the panel redraws. */
const RESIZE_REDRAW_MS = 200;

export class PanelMover {
  readonly #host: HTMLElement;
  readonly #onNote: (text: string) => void;
  readonly #onChange: () => void;
  /** Where the panel was dragged to. */
  #position: PanelPosition = DEFAULT_POSITION;
  /** Pinned (the default): the panel stays where it is. Unpin it to drag it somewhere else. */
  pinned = true;
  /**
   * Docked to the right-hand side of the window, full height, with the page narrowed to make room (see dock.ts).
   * Remembered like the position, so it's docked on every page and in every tab.
   */
  docked = false;
  /** Set when a drag ends, so the release doesn't also press what's under it. */
  #dragged = false;

  /**
   * @param host The panel's host element, positioned with `right` and `bottom`.
   * @param onNote Shows a short message in the panel (how to move it while pinned).
   * @param onChange The pinned state changed, or the window was resized: redraw.
   */
  constructor(host: HTMLElement, onNote: (text: string) => void, onChange: () => void) {
    this.#host = host;
    this.#onNote = onNote;
    this.#onChange = onChange;
  }

  /** A drag just ended: the click that follows shouldn't press anything. */
  get justDragged(): boolean {
    return this.#dragged;
  }

  /** Takes the remembered place and pinned state from storage. */
  restore(stored: { panelPosition?: unknown; panelPinned?: unknown; panelDocked?: unknown }): void {
    this.pinned = stored.panelPinned !== false;
    this.docked = stored.panelDocked === true;
    this.#position = parsePosition(stored.panelPosition) ?? DEFAULT_POSITION;
    this.place();
  }

  /** Another tab moved or pinned the panel: follow. Returns whether anything changed. */
  follow(changes: Record<string, chrome.storage.StorageChange>): boolean {
    let changed = false;
    if (changes.panelPinned) {
      this.pinned = changes.panelPinned.newValue !== false;
      changed = true;
    }
    if (changes.panelDocked) {
      this.docked = changes.panelDocked.newValue === true;
      changed = true;
    }
    if (changes.panelPosition) {
      this.#position = parsePosition(changes.panelPosition.newValue) ?? DEFAULT_POSITION;
      this.place();
    }
    return changed;
  }

  /** Resized: stay inside the window, and redraw once it settles, since "Made at …px wide" depends on the width. */
  followWindowSize(): void {
    let resizeTimer = 0;
    window.addEventListener("resize", () => {
      this.place();
      clearTimeout(resizeTimer);
      resizeTimer = window.setTimeout(() => this.#onChange(), RESIZE_REDRAW_MS);
    });
  }

  /**
   * Puts the panel at its position, kept inside the window; docked, against the right-hand edge from top to bottom.
   * `docked` is whether it shows docked now (minimised, it's the floating button even while docked).
   */
  place(docked = this.#showsDocked): void {
    this.#showsDocked = docked;
    const style = this.#host.style;
    if (docked) {
      style.top = "0px";
      style.right = "0px";
      style.bottom = "0px";
      return;
    }
    style.top = "auto";
    const box = this.#host.getBoundingClientRect();
    this.#moveTo(clampPosition(this.#position, box, { width: innerWidth, height: innerHeight }));
  }

  /** The header's part in moving the panel: dragging it, putting it back, docking it. */
  headerControls(): Pick<
    HeaderOptions,
    "docked" | "onDock" | "pinned" | "justDragged" | "onDragStart" | "onResetPosition"
  > {
    return {
      docked: this.docked,
      onDock: (docked) => this.setDocked(docked),
      pinned: this.pinned,
      justDragged: () => this.justDragged,
      onDragStart: (e) => this.startDrag(e),
      onResetPosition: () => this.reset(),
    };
  }

  /** Whether the panel was last placed docked. */
  #showsDocked = false;

  /**
   * Shows the panel docked (against the side, the page narrowed beside it) or not; minimised, a docked panel's
   * button floats as usual. Returns whether that changed, so the marks can follow the page's new layout.
   */
  showDocked(docked: boolean): boolean {
    const changed = docked !== this.#showsDocked;
    this.place(docked);
    if (changed) narrowPage(docked);
    return changed;
  }

  setDocked(docked: boolean): void {
    this.docked = docked;
    remember({ panelDocked: docked });
    this.#onChange();
  }

  setPinned(pinned: boolean): void {
    this.pinned = pinned;
    remember({ panelPinned: pinned });
    this.#onChange();
  }

  /** Back to the bottom-right corner (double-click the header while unpinned). */
  reset(): void {
    this.#position = DEFAULT_POSITION;
    this.place();
    remember({ panelPosition: DEFAULT_POSITION });
  }

  #moveTo(position: PanelPosition): void {
    this.#host.style.right = `${position.right}px`;
    this.#host.style.bottom = `${position.bottom}px`;
  }

  /**
   * Drags the panel by its header (tabs and icons included) or the collapsed button. A press that doesn't move is
   * still a click. While pinned, a drag only explains how to move it.
   */
  startDrag(e: PointerEvent): void {
    if (e.button !== 0 || (e.target as Element).closest(FORM_CONTROLS)) return;
    if (this.#showsDocked) {
      this.#dragOffEdge(e);
      return;
    }
    const handle = e.currentTarget as HTMLElement;
    // The open panel docks when it's let go of against the right-hand edge; the minimised button doesn't.
    const canDock = !handle.classList.contains("launcher");
    const box = this.#host.getBoundingClientRect();
    const start = { x: e.clientX, y: e.clientY, right: innerWidth - box.right, bottom: innerHeight - box.bottom };
    let moved = false;
    let dockHere = false;

    const move = (ev: PointerEvent) => {
      const dx = ev.clientX - start.x;
      const dy = ev.clientY - start.y;
      if (!moved) {
        if (Math.hypot(dx, dy) < DRAG_THRESHOLD_PX) return; // still a click
        moved = true;
        if (this.pinned) {
          end();
          // The collapsed button can't show a note; the open panel can.
          if (!handle.classList.contains("launcher")) this.#onNote(PINNED_HINT);
          return;
        }
        // Captured only once it's a drag, so plain clicks still reach the button pressed.
        handle.setPointerCapture(ev.pointerId);
        handle.classList.add("dragging");
      }
      this.#position = clampPosition({ right: start.right - dx, bottom: start.bottom - dy }, box, {
        width: innerWidth,
        height: innerHeight,
      });
      this.#moveTo(this.#position);
      dockHere = canDock && ev.clientX >= innerWidth - DOCK_EDGE_PX;
      this.#host.toggleAttribute("data-dock-target", dockHere);
    };
    const end = () => {
      window.removeEventListener("pointermove", move, true);
      window.removeEventListener("pointerup", end, true);
      window.removeEventListener("pointercancel", end, true);
      handle.classList.remove("dragging");
      this.#host.removeAttribute("data-dock-target");
      if (!moved || this.pinned) return;
      this.#swallowClick();
      if (dockHere) {
        // Floats again where it was before this drag.
        this.#position = { right: start.right, bottom: start.bottom };
        this.setDocked(true);
        return;
      }
      remember({ panelPosition: this.#position });
    };
    window.addEventListener("pointermove", move, true);
    window.addEventListener("pointerup", end, true);
    window.addEventListener("pointercancel", end, true);
  }

  /** The release after a drag isn't a click on whatever is under it. */
  #swallowClick(): void {
    this.#dragged = true;
    window.setTimeout(() => {
      this.#dragged = false;
    }, 0);
  }

  /**
   * Dragging a docked panel's header away from the edge floats it, where it's let go of: its right-hand edge just
   * right of the pointer, its header under it.
   */
  #dragOffEdge(e: PointerEvent): void {
    // Not captured: a press on a tab or icon that doesn't move far is still a click on it.
    const startX = e.clientX;
    let undock = false;
    const move = (ev: PointerEvent) => {
      undock = startX - ev.clientX >= UNDOCK_DRAG_PX;
      this.#host.toggleAttribute("data-undock-target", undock);
    };
    const end = (ev: PointerEvent) => {
      window.removeEventListener("pointermove", move, true);
      window.removeEventListener("pointerup", end, true);
      window.removeEventListener("pointercancel", end, true);
      this.#host.removeAttribute("data-undock-target");
      if (!undock) return;
      this.#swallowClick();
      const right = innerWidth - ev.clientX - FLOAT_UNDER_POINTER_PX;
      this.#position = { right, bottom: innerHeight - ev.clientY - FLOATING_HEIGHT_PX };
      remember({ panelPosition: this.#position });
      this.setDocked(false);
    };
    window.addEventListener("pointermove", move, true);
    window.addEventListener("pointerup", end, true);
    window.addEventListener("pointercancel", end, true);
  }
}

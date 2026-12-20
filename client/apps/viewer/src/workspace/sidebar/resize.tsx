import { Button } from "@pinmeld/ui/components/button";
import { PanelLeftOpen } from "lucide-react";
import { type CSSProperties, type KeyboardEvent, type PointerEvent, useCallback, useState } from "react";
import { useShortcuts } from "@/lib/shortcuts";

/** The sidebar's width in pixels: the default, and the range dragging keeps it in. */
const DEFAULT_WIDTH = 260;
const MIN_WIDTH = 200;
const MAX_WIDTH = 520;
/** Dragging the edge this far left of the minimum collapses the sidebar instead. */
const COLLAPSE_BELOW = 140;
/** Arrow keys on the handle move it this many pixels. */
const KEY_STEP = 16;

const WIDTH_KEY = "pinmeld.docs.sidebarWidth";
const COLLAPSED_KEY = "pinmeld.docs.sidebarCollapsed";

const clamp = (width: number) => Math.min(MAX_WIDTH, Math.max(MIN_WIDTH, Math.round(width)));

function storedWidth(): number {
  const n = Number(localStorage.getItem(WIDTH_KEY));
  return Number.isFinite(n) && n > 0 ? clamp(n) : DEFAULT_WIDTH;
}

export interface SidebarLayout {
  width: number;
  collapsed: boolean;
  setWidth: (width: number) => void;
  setCollapsed: (collapsed: boolean) => void;
  /** For the docs layout: sets the sidebar's column width. */
  style: CSSProperties;
}

/**
 * The docs sidebar's width and whether it's collapsed, remembered in the browser. Ctrl/Cmd+\ collapses and expands it.
 */
export function useSidebarLayout(): SidebarLayout {
  const [width, setWidthState] = useState(storedWidth);
  const [collapsed, setCollapsedState] = useState(() => localStorage.getItem(COLLAPSED_KEY) === "1");

  const setWidth = useCallback((next: number) => {
    const w = clamp(next);
    setWidthState(w);
    localStorage.setItem(WIDTH_KEY, String(w));
  }, []);

  const setCollapsed = useCallback((next: boolean) => {
    setCollapsedState(next);
    localStorage.setItem(COLLAPSED_KEY, next ? "1" : "0");
  }, []);

  useShortcuts([
    {
      id: "toggle-sidebar",
      keys: ["Mod+\\"],
      title: "Show or hide the sidebar",
      group: "Docs",
      run: () =>
        setCollapsedState((c) => {
          localStorage.setItem(COLLAPSED_KEY, c ? "0" : "1");
          return !c;
        }),
    },
  ]);

  return {
    width,
    collapsed,
    setWidth,
    setCollapsed,
    style: { "--docs-sidebar-width": collapsed ? "0px" : `${width}px` } as CSSProperties,
  };
}

/**
 * The sidebar's right edge: drag it to resize, drag it far left to collapse, double-click to reset the width. Arrow
 * keys resize it too.
 */
export function ResizeHandle({ layout }: { layout: SidebarLayout }) {
  const { width, setWidth, setCollapsed } = layout;

  const onPointerDown = (e: PointerEvent<HTMLDivElement>) => {
    if (e.button !== 0) return;
    e.preventDefault();
    const startX = e.clientX;
    const startWidth = width;
    const body = document.body.style;
    const previous = { cursor: body.cursor, userSelect: body.userSelect };
    body.cursor = "col-resize";
    body.userSelect = "none";

    const onMove = (ev: globalThis.PointerEvent) => setWidth(startWidth + ev.clientX - startX);
    const onUp = (ev: globalThis.PointerEvent) => {
      window.removeEventListener("pointermove", onMove);
      window.removeEventListener("pointerup", onUp);
      body.cursor = previous.cursor;
      body.userSelect = previous.userSelect;
      if (startWidth + ev.clientX - startX < COLLAPSE_BELOW) {
        setWidth(startWidth);
        setCollapsed(true);
      }
    };
    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onUp);
  };

  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    if (e.key === "ArrowLeft") setWidth(width - KEY_STEP);
    else if (e.key === "ArrowRight") setWidth(width + KEY_STEP);
    else return;
    e.preventDefault();
  };

  return (
    // biome-ignore lint/a11y/useSemanticElements: a focusable separator is the ARIA pattern for a resize handle; <hr> can't take focus or pointer drags.
    <div
      role="separator"
      aria-orientation="vertical"
      aria-label="Resize sidebar"
      aria-valuenow={width}
      aria-valuemin={MIN_WIDTH}
      aria-valuemax={MAX_WIDTH}
      tabIndex={0}
      title="Drag to resize, double-click to reset"
      className="docs-sidebar-handle"
      onPointerDown={onPointerDown}
      onDoubleClick={() => setWidth(DEFAULT_WIDTH)}
      onKeyDown={onKeyDown}
    />
  );
}

/** Shown at the left edge while the sidebar is collapsed: brings it back. */
export function ExpandSidebar({ layout }: { layout: SidebarLayout }) {
  if (!layout.collapsed) return null;
  return (
    <Button
      variant="outline"
      size="icon"
      className="docs-sidebar-expand"
      title="Show sidebar (Ctrl \)"
      aria-label="Show sidebar"
      onClick={() => layout.setCollapsed(false)}
    >
      <PanelLeftOpen />
    </Button>
  );
}

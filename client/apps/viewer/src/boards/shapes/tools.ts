import { useCallback, useState } from "react";
import { DEFAULT_STYLE, readStyle, type ShapeKind, type ShapeStyle } from "./shapeModel";

/** What a press on the board does: pick and move (select), pan (hand), draw a shape, rub out, or point (laser). */
export type Tool = "select" | "hand" | ShapeKind | "eraser" | "laser";

/** Keys that pick a tool, as on other whiteboards (letters, and numbers in toolbar order). */
export const TOOL_KEYS: Record<string, Tool> = {
  v: "select",
  "1": "select",
  h: "hand",
  r: "rectangle",
  "2": "rectangle",
  d: "diamond",
  "3": "diamond",
  o: "ellipse",
  "4": "ellipse",
  a: "arrow",
  "5": "arrow",
  l: "line",
  "6": "line",
  p: "draw",
  "7": "draw",
  t: "text",
  "8": "text",
  e: "eraser",
  "0": "eraser",
  k: "laser",
};

const STYLE_KEY = "pinmeld.board.style";
const GRID_KEY = "pinmeld.board.grid";

function loadStyle(): ShapeStyle {
  try {
    const saved = JSON.parse(localStorage.getItem(STYLE_KEY) ?? "{}") as Record<string, unknown>;
    return readStyle((key) => saved[key]);
  } catch {
    return DEFAULT_STYLE;
  }
}

/**
 * The tool in hand, the style new drawings get (the last one picked, kept for next time), whether the tool stays in hand
 * after drawing (otherwise it goes back to select, except the pen), and whether things snap to the grid.
 */
export function useTools() {
  const [tool, setTool] = useState<Tool>("select");
  const [style, setStyleState] = useState<ShapeStyle>(loadStyle);
  const [keepTool, setKeepTool] = useState(false);
  const [grid, setGridState] = useState(() => localStorage.getItem(GRID_KEY) === "1");

  const setStyle = useCallback((change: Partial<ShapeStyle>) => {
    setStyleState((s) => {
      const next = { ...s, ...change };
      localStorage.setItem(STYLE_KEY, JSON.stringify(next));
      return next;
    });
  }, []);
  const setGrid = useCallback((on: boolean) => {
    localStorage.setItem(GRID_KEY, on ? "1" : "0");
    setGridState(on);
  }, []);

  /** After drawing something: back to select, unless the tool is kept (or it's the pen, which stays). */
  const drew = useCallback(() => {
    setTool((t) => (keepTool || t === "draw" || t === "eraser" || t === "laser" ? t : "select"));
  }, [keepTool]);

  return { tool, setTool, style, setStyle, keepTool, setKeepTool, grid, setGrid, drew };
}

export type Tools = ReturnType<typeof useTools>;

/** The grid's spacing, matching the board's dots. */
export const GRID = 24;

export const snap = (n: number, on: boolean) => (on ? Math.round(n / GRID) * GRID : n);

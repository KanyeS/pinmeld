import { isDesktop } from "@pinmeld/docs/host";

/**
 * Zoom in the desktop app, on the same keys as a browser's (Mod+=, Mod+-, Mod+0): a browser zooms by itself, the app's
 * window doesn't. Kept in localStorage, so it lasts.
 */

const KEY = "pinmeld.zoom";
const STEPS = [0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2];

const current = (): number => Number(localStorage.getItem(KEY)) || 1;

function apply(level: number): void {
  document.documentElement.style.setProperty("zoom", level === 1 ? "" : String(level));
}

export function setZoom(level: number): void {
  localStorage.setItem(KEY, String(level));
  apply(level);
}

/** The next step in (1) or out (-1), or back to 100% (0). */
export function zoom(direction: 1 | -1 | 0): void {
  if (direction === 0) {
    setZoom(1);
    return;
  }
  const now = current();
  const next =
    direction > 0
      ? (STEPS.find((s) => s > now + 0.001) ?? now)
      : ([...STEPS].reverse().find((s) => s < now - 0.001) ?? now);
  setZoom(next);
}

/** Before the first paint: the zoom from last time. */
export function applyRememberedZoom(): void {
  if (isDesktop()) apply(current());
}

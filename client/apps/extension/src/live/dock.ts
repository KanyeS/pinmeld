/**
 * Docking: while the panel is docked to the side, the page is narrowed by the panel's width, so its content reflows
 * beside the panel instead of under it. The page's own inline margin is put back exactly when the panel floats again
 * (or Pinmeld is paused). Elements a page fixes to the window's right edge can still sit under the panel: they're
 * placed against the window, not the page.
 */

/** The docked panel's width, in CSS pixels (panel.css: .panel.docked). */
export const DOCKED_WIDTH = 400;

let saved: { value: string; priority: string } | null = null;

/** Narrows the page for the docked panel, or puts it back. */
export function narrowPage(on: boolean, root: HTMLElement = document.documentElement): void {
  if (on === (saved !== null)) return;
  const style = root.style;
  if (on) {
    saved = { value: style.getPropertyValue("margin-right"), priority: style.getPropertyPriority("margin-right") };
    style.setProperty("margin-right", `${DOCKED_WIDTH}px`, "important");
  } else if (saved) {
    if (saved.value) style.setProperty("margin-right", saved.value, saved.priority);
    else style.removeProperty("margin-right");
    saved = null;
  }
  // Pages that lay themselves out in script (and Pinmeld's own marks) follow the window's size.
  window.dispatchEvent(new Event("resize"));
}

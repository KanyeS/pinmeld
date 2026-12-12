/**
 * J and K move through the list on screen (comments, tasks, organisations, products…) and Enter opens what's picked:
 * lists mark their rows with `data-list-item`, and the row's link or button is what gets focus, so Enter, Space and
 * screen readers work as they would after tabbing to it.
 */

export const LIST_ITEM = "data-list-item";

/** The rows on screen, in page order: not those in something hidden (or behind an open dialog). */
export function listItems(root: ParentNode = document): HTMLElement[] {
  return [...root.querySelectorAll<HTMLElement>(`[${LIST_ITEM}]`)].filter(
    (el) => !el.closest("[hidden], [inert], [aria-hidden='true']"),
  );
}

/** What in a row takes focus: its first link or button, or the row itself. */
function focusTarget(row: HTMLElement): HTMLElement {
  return row.matches("a, button") ? row : (row.querySelector<HTMLElement>("a[href], button:not([disabled])") ?? row);
}

/** Moves to the next (1) or previous (-1) row from the one focused; from outside the list, to the first or last. */
export function moveInList(step: 1 | -1, root: ParentNode = document): HTMLElement | null {
  const rows = listItems(root);
  if (!rows.length) return null;
  const active = document.activeElement;
  const at = rows.findIndex((row) => row === active || (active instanceof Node && row.contains(active)));
  const next = at < 0 ? (step > 0 ? 0 : rows.length - 1) : Math.min(rows.length - 1, Math.max(0, at + step));
  const row = rows[next]!;
  const target = focusTarget(row);
  if (target === row && !row.hasAttribute("tabindex")) row.tabIndex = -1;
  target.focus({ preventScroll: true });
  row.scrollIntoView?.({ block: "nearest" });
  return row;
}

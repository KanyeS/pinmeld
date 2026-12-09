import { isDesktop } from "@pinmeld/docs/host";

/**
 * In the desktop app, the page someone was on is remembered (in localStorage, which the app keeps separately for each
 * server) and they're taken back to it the next time the app opens. In a browser the address bar does that job, so
 * nothing is remembered there.
 */

export const LAST_PAGE_KEY = "pinmeld.lastPage";

/** Pages worth going back to: not guest share links or the server's own sign-in addresses. */
export function isRememberable(page: string): boolean {
  return page.startsWith("/") && !page.startsWith("//") && !/^\/(s|auth|api|connect|sites)(\/|$|\?)/.test(page);
}

function currentPage(): string {
  return window.location.pathname + window.location.search + window.location.hash;
}

export function rememberPage(storage: Storage = localStorage): void {
  const page = currentPage();
  if (!isRememberable(page)) return;
  try {
    storage.setItem(LAST_PAGE_KEY, page);
  } catch {
    // Storage full or unavailable: nothing to remember then.
  }
}

/**
 * Called before the first render: if the app opened at its start page, goes back to where the person last was, by
 * replacing the address (no extra history entry, no flash of the home page).
 */
export function restoreLastPage(storage: Storage = localStorage): void {
  if (window.location.pathname !== "/" || window.location.search || window.location.hash) return;
  let page: string | null = null;
  try {
    page = storage.getItem(LAST_PAGE_KEY);
  } catch {
    return;
  }
  if (page && page !== "/" && isRememberable(page)) window.history.replaceState(null, "", page);
}

/** Keeps the remembered page up to date: on every move, and when the window loses focus, is hidden or closed. */
export function followPages(storage: Storage = localStorage): void {
  const remember = () => rememberPage(storage);
  window.addEventListener("pinmeld:navigate", remember);
  window.addEventListener("popstate", remember);
  window.addEventListener("pagehide", remember);
  // Some changes replace the address without a navigation (e.g. ?task= on a kanban); catch them when leaving the window.
  window.addEventListener("blur", remember);
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "hidden") remember();
  });
}

/** What main.tsx runs: restore, then follow, in the desktop app only. */
export function rememberLastPageOnDesktop(): void {
  if (!isDesktop()) return;
  restoreLastPage();
  followPages();
}

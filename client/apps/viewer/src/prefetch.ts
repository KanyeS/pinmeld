import { isDesktop } from "@pinmeld/docs/host";

/**
 * The pages that load on demand (docs, graph, boards, kanban, sites), loaded ahead while the app is idle, so opening
 * one later is instant. Only in the desktop app: it keeps the files on disk, so this costs one download per version;
 * a browser would fetch them on every visit, whether the person opens them or not.
 */
const pages = [
  () => import("./workspace/DocsPage"),
  () => import("./workspace/GraphPage"),
  () => import("./kanban/TasksPage"),
  () => import("./sites/SitesPage"),
  () => import("./boards/BoardView"),
  () => import("./kanban/KanbanView"),
  () => import("./sites/SiteView"),
  () => import("./sitemaps/SiteMapView"),
];

/** Waits until the browser has nothing else to do (or a while, where it can't say). */
function idle(): Promise<void> {
  return new Promise((resolve) => {
    if ("requestIdleCallback" in window) window.requestIdleCallback(() => resolve(), { timeout: 3000 });
    else setTimeout(resolve, 1500);
  });
}

export async function prefetchPages(): Promise<void> {
  if (!isDesktop()) return;
  for (const page of pages) {
    await idle();
    // One at a time, so the app stays responsive; a failure just means it loads when opened.
    await page().catch(() => undefined);
  }
}

/**
 * When the server has a newer viewer than the one open, the files of the open one's pages may be gone. Loading the
 * newer viewer is then the way forward; once per page load, so a server that's down doesn't cause a reload loop.
 */
export function reloadWhenPagesAreGone(): void {
  const key = "pinmeld.reloadedForUpdate";
  window.addEventListener("vite:preloadError", (event) => {
    if (sessionStorage.getItem(key) === location.href) return;
    event.preventDefault();
    sessionStorage.setItem(key, location.href);
    location.reload();
  });
  // A load that got this far worked: the next missing file may reload again.
  window.addEventListener("load", () => setTimeout(() => sessionStorage.removeItem(key), 10_000));
}

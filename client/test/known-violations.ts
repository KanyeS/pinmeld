/**
 * Code that broke the rules in layers.test.ts when they were added (2026-12-20). These lists only get shorter: don't add
 * to them to make a test pass, and take an entry off once it's fixed (the tests say when).
 */

/** Folders that depend on one that depends on them. Without these there would be no cycles. */
export const WRONG_WAY: Readonly<Record<string, readonly string[]>> = {
  "apps/viewer": [
    "components -> docs",
    "components -> kanban",
    "components -> metrics",
    "components -> sitemaps",
    "docs -> boards",
    "docs -> kanban",
    "docs -> sitemaps",
    "docs -> sites",
    "metrics -> boards",
    "metrics -> docs",
  ],
  "apps/extension": [],
};

/** What the viewer's lib/ imports from the rest of the viewer. */
export const LIB_IMPORTS: readonly string[] = [
  "lib/appearance.tsx imports docs/builtInLook",
  "lib/orgs.ts imports App",
  "lib/prefetch.ts imports boards/BoardView",
  "lib/prefetch.ts imports docs/DocsPage",
  "lib/prefetch.ts imports docs/GraphPage",
  "lib/prefetch.ts imports kanban/KanbanView",
  "lib/prefetch.ts imports kanban/TasksPage",
  "lib/prefetch.ts imports sitemaps/SiteMapView",
  "lib/prefetch.ts imports sites/SiteView",
  "lib/prefetch.ts imports sites/SitesPage",
  "lib/queries.ts imports docs/docsApi",
];

/** Files past the size where one is worth a look, and how long each may be. */
export const LONG_FILES: Readonly<Record<string, number>> = {
  "apps/extension/src/lib/live.ts": 700,
  "apps/extension/src/live/session.tsx": 800,
  "apps/extension/src/live/views/comment-parts.tsx": 700,
  "apps/review/src/browser.ts": 750,
  "apps/viewer/src/boards/BoardCanvas.tsx": 800,
  "apps/viewer/src/boards/boardExport.ts": 800,
  "apps/viewer/src/boards/boardModel.ts": 750,
  "apps/viewer/src/boards/cards.tsx": 800,
  "apps/viewer/src/boards/shapes/excalidraw.ts": 750,
  "apps/viewer/src/kanban/KanbanColumns.tsx": 650,
  "apps/viewer/src/kanban/TaskPanel.tsx": 750,
  "apps/viewer/src/sitemaps/PagePanel.tsx": 650,
  "apps/viewer/src/sitemaps/siteMapModel.ts": 650,
  "packages/claude/src/index.ts": 650,
  "packages/docs/src/diagramTools.ts": 650,
  "packages/sitemap/src/collect.ts": 650,
};

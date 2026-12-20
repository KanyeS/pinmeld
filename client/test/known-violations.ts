/**
 * Files that were past the size where one is worth a look when the rule in layers.test.ts was added (2026-12-20), and how
 * long each may be. The list only gets shorter: don't add to it to make a test pass, and take a file off once it's split
 * (the test says when).
 */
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

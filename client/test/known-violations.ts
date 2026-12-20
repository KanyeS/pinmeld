/**
 * Files that were past the size where one is worth a look when the rule in layers.test.ts was added (2026-12-20), and how
 * long each may be. The list only gets shorter: don't add to it to make a test pass, and take a file off once it's split
 * (the test says when).
 */
export const LONG_FILES: Readonly<Record<string, number>> = {
  "apps/extension/src/live/session.tsx": 800,
  "apps/viewer/src/boards/BoardCanvas.tsx": 700,
};

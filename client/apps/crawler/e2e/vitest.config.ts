import { defineConfig } from "vitest/config";

/** The crawler with real headless Chromium (Playwright's, installed with `pnpm exec playwright-core install chromium-headless-shell`). */
export default defineConfig({
  test: { include: ["apps/crawler/e2e/**/*.e2e.ts"], environment: "node", testTimeout: 180_000, hookTimeout: 60_000 },
});

import { defineConfig } from "vitest/config";

/** The built viewer on the real server, in real headless Chromium. See README.md for what to build first. */
export default defineConfig({
  test: {
    include: ["apps/viewer/e2e/**/*.e2e.ts"],
    environment: "node",
    testTimeout: 90_000,
    hookTimeout: 120_000,
    retry: 0,
  },
});

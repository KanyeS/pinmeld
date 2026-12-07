import { copyFileSync, mkdirSync } from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import { defineConfig } from "vite";

/**
 * The crawler service for Node (dist/crawler.mjs, and dist/crawler-run.mjs, loaded for the first run), with the shared crawl code inside it; Playwright and
 * axe-core stay ordinary dependencies. axe-core's script is also copied next to it (dist/axe.js), to put into pages.
 */
export default defineConfig({
  build: {
    outDir: "dist",
    target: "node22",
    ssr: "src/main.ts",
    rollupOptions: { output: { entryFileNames: "crawler.mjs", chunkFileNames: "crawler-[name].mjs" } },
  },
  ssr: { noExternal: ["@pinmeld/sitemap"], external: ["playwright-core"] },
  plugins: [
    {
      name: "copy-axe",
      writeBundle() {
        const axe = createRequire(import.meta.url).resolve("axe-core/axe.min.js");
        mkdirSync("dist", { recursive: true });
        copyFileSync(axe, path.join("dist", "axe.js"));
      },
    },
  ],
});

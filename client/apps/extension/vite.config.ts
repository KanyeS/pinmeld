import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig, type Plugin } from "vite";

/** axe-core's script as axe.js, for site maps to inject into the pages they visit (lib/sitemap/tab.ts). MPL-2.0, unmodified. */
function axeScript(): Plugin {
  const require = createRequire(import.meta.url);
  return {
    name: "pinmeld-axe-core",
    generateBundle() {
      this.emitFile({
        type: "asset",
        fileName: "axe.js",
        source: readFileSync(require.resolve("axe-core/axe.min.js"), "utf8"),
      });
    },
  };
}

// Paths are relative to this folder (pnpm runs workspace scripts here).
// Two builds into dist/:
//  - default: the module service worker (background.js) and the popup page (React + the shared shadcn theme)
//  - live: the script that shows comments on pages, as one self-contained IIFE (live.js), because content scripts
//    registered with chrome.scripting can't use ES module imports
const SCRIPTS: Record<string, { entry: string; name: string; file: string }> = {
  live: { entry: "src/live-page.ts", name: "PinmeldLive", file: "live.js" },
  // Runs in the page's own world from the start of loading, to see console errors and failed requests (capture-main.ts).
  capture: { entry: "src/capture-main.ts", name: "PinmeldCapture", file: "capture.js" },
};

// The Claude Code plugin at the repository's root (claude-plugin/): the popup builds the Improve helper's installers
// from its files, so a downloaded installer always matches the helper the plugin installs.
const resolve = {
  alias: {
    "@": path.resolve(import.meta.dirname, "src"),
    "@claude-plugin": path.resolve(import.meta.dirname, "../../../claude-plugin"),
  },
};

export default defineConfig(({ mode }) =>
  SCRIPTS[mode]
    ? {
        resolve,
        build: {
          outDir: "dist",
          emptyOutDir: false,
          target: "chrome120",
          lib: {
            entry: SCRIPTS[mode].entry,
            formats: ["iife"],
            name: SCRIPTS[mode].name,
            fileName: () => SCRIPTS[mode].file,
          },
        },
      }
    : {
        plugins: [react(), tailwindcss(), axeScript()],
        resolve,
        publicDir: "public",
        build: {
          outDir: "dist",
          emptyOutDir: true,
          target: "chrome120",
          modulePreload: false,
          rollupOptions: {
            input: {
              background: "src/background.ts",
              popup: "popup.html",
              recorder: "recorder.html",
              offscreen: "offscreen.html",
              sidebar: "sidebar.html",
              player: "player.html",
              improve: "improve.html",
              sitemap: "sitemap.html",
            },
            output: {
              entryFileNames: "[name].js",
              chunkFileNames: "chunks/[name]-[hash].js",
              assetFileNames: "assets/[name]-[hash][extname]",
            },
          },
        },
      },
);

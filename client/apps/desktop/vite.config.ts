import { defineConfig } from "vite";

// The launcher: one small page, bundled into the app.
export default defineConfig({
  clearScreen: false,
  build: { outDir: "dist", emptyOutDir: true, target: "es2022" },
});

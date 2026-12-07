import { resolve } from "node:path";
import { defineConfig, type Plugin } from "vite";
import { fileOf, shopPages } from "./src/shop/pages";

/**
 * The practice shop's pages (src/shop/pages.ts): written into dist/ by the build, as /try/shop/…/index.html, and
 * served by `vite dev` at the same addresses. Its stylesheet, script and picture are in public/try/shop/.
 */
function practiceShop(): Plugin {
  return {
    name: "practice-shop",
    configureServer(server) {
      server.middlewares.use((request, response, next) => {
        const path = new URL(request.url ?? "/", "http://localhost").pathname;
        const page = shopPages().find((p) => p.path === path || p.path === `${path}/`);
        if (!page) return next();
        response.setHeader("Content-Type", "text/html; charset=utf-8");
        response.end(page.html);
      });
    },
    generateBundle() {
      for (const page of shopPages()) this.emitFile({ type: "asset", fileName: fileOf(page.path), source: page.html });
    },
  };
}

// The showcase at https://pinmeld.online, published to GitHub Pages from dist/ (see .github/workflows/pages.yml).
export default defineConfig({
  plugins: [practiceShop()],
  build: {
    outDir: "dist",
    emptyOutDir: true,
    rollupOptions: {
      input: {
        main: resolve(import.meta.dirname, "index.html"),
        privacy: resolve(import.meta.dirname, "privacy.html"),
        notFound: resolve(import.meta.dirname, "404.html"),
        try: resolve(import.meta.dirname, "try/index.html"),
      },
    },
  },
});

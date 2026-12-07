import type { IncomingMessage, ServerResponse } from "node:http";
import { resolve } from "node:path";
import { defineConfig, type Plugin } from "vite";
import { PRACTICE_ACCOUNT } from "./src/shop/catalog";
import { fileOf, SHOP, shopPages } from "./src/shop/pages";

/**
 * Where `vite dev` and `vite preview` serve the site: fixed, so a local Pinmeld's crawler can be let in
 * (Pinmeld:SiteMaps:DevCrawlerAllow in the server's appsettings.Development.json).
 */
const PORT = 5180;

/**
 * The practice account's header sign-in: a request to the shop with the practice header gets the cookie signing in
 * sets, so its account pages open. Only a server can see a request's headers, so this works in `vite dev` and
 * `vite preview`, not on pinmeld.online (plain files on GitHub Pages), where the sign-in form is the way in.
 */
function headerSignIn(request: IncomingMessage, response: ServerResponse, next: () => void): void {
  const { name, value } = PRACTICE_ACCOUNT.header;
  const path = new URL(request.url ?? "/", "http://localhost").pathname;
  if (path.startsWith(SHOP) && request.headers[name.toLowerCase()] === value) {
    response.setHeader("Set-Cookie", `${PRACTICE_ACCOUNT.cookie}=header; Path=${SHOP}; SameSite=Lax`);
  }
  next();
}

/**
 * The practice shop's pages (src/shop/pages.ts): written into dist/ by the build, as /try/shop/…/index.html, and
 * served by `vite dev` at the same addresses. Its stylesheet, scripts and picture are in public/try/shop/.
 */
function practiceShop(): Plugin {
  return {
    name: "practice-shop",
    configurePreviewServer(server) {
      server.middlewares.use(headerSignIn);
    },
    configureServer(server) {
      server.middlewares.use(headerSignIn);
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
  server: { port: PORT },
  preview: { port: PORT },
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

/**
 * End to end: "Map this site" in Chromium with the built extension, on a small site of the test's own, sending to a fake
 * Pinmeld server. Checks the crawl follows links (also ones an app adds after loading), records broken pages and
 * keyboard traps, keeps to robots.txt, never follows a "Sign out" link, reads sitemap.xml, and finishes the run.
 *
 * Run with `node --test e2e/sitemap-chromium.e2e.ts` after `pnpm build`.
 */
import assert from "node:assert/strict";
import { rm } from "node:fs/promises";
import { createServer, type Server } from "node:http";
import type { AddressInfo } from "node:net";
import path from "node:path";
import { after, before, test } from "node:test";
import { type BrowserContext, chromium } from "playwright-core";
import { withSiteAccess, workDir } from "./driver.ts";
import { FakeServer } from "./fake-server.ts";

const page = (title: string, body: string) =>
  `<!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>${title}</title></head><body>${body}</body></html>`;

/** The test site: what's visited is recorded, so the test can tell what the crawl opened. */
class MappedSite {
  readonly visited: string[] = [];
  #server: Server | null = null;

  get origin(): string {
    return `http://127.0.0.1:${(this.#server!.address() as AddressInfo).port}`;
  }

  start(): Promise<void> {
    this.#server = createServer((req, res) => {
      const url = new URL(req.url ?? "/", "http://127.0.0.1");
      this.visited.push(url.pathname);
      const [status, type, body] = this.#answer(url.pathname);
      res.writeHead(status, { "Content-Type": type });
      res.end(body);
    });
    return new Promise((resolve) => this.#server!.listen(0, "127.0.0.1", () => resolve()));
  }

  stop(): void {
    this.#server?.close();
  }

  #answer(pathname: string): [number, string, string] {
    const html = "text/html; charset=utf-8";
    switch (pathname) {
      case "/":
        return [
          200,
          html,
          page(
            "Home",
            `<nav><a href="/about">About</a> <a href="/products/1">One</a> <a href="/products/2">Two</a>
             <a href="/products/3">Three</a> <a href="/products/4">Four</a> <a href="/gone">Gone</a>
             <a href="/private/secret">Secret</a> <a href="/logout">Sign out</a> <a href="https://example.org/">Elsewhere</a></nav>
             <div class="fake-button" style="cursor:pointer" onclick="void 0">Buy now</div>
             <main><h2>Offers</h2><img src="/missing.png" width="120" height="80">
             <form action="/search"><input id="q" name="q" placeholder="Search" value="typed secret"></form></main>
             <script>setTimeout(() => { const a = document.createElement("a"); a.href = "/late"; a.textContent = "Late";
               document.body.append(a); }, 300);</script>`,
          ),
        ];
      case "/about":
        return [
          200,
          html,
          page(
            "About",
            `<a href="/">Home</a> <a href="/team">Team</a> <a href="/moves">Moves</a> <a href="/leaves">Leaves</a> <a href="/slow">Slow</a>
             <a href="/c/ThinkSchool">1</a> <a href="/c/Veritasium">2</a> <a href="/c/Kurzgesagt">3</a> <a href="/c/MarquesBrownlee">4</a>`,
          ),
        ];
      // Like YouTube: a header at once, then the content a while after loading, drawn in an animation frame, and more
      // drawn only when it's scrolled into view.
      case "/slow":
        return [
          200,
          html,
          page(
            "slow",
            `<header><a href="/">Home</a></header>
             <script>setTimeout(() => requestAnimationFrame(() => {
               const main = document.createElement("main");
               main.innerHTML = "<h1>Arrived late</h1><p>Content drawn after loading.</p>";
               document.body.append(main);
             }), 1500);</script>
             <div style="height: 2500px"></div>
             <section id="lazy" style="min-height: 50px"></section>
             <script>new IntersectionObserver((seen, observer) => {
               if (!seen[0].isIntersecting) return;
               observer.disconnect();
               document.getElementById("lazy").innerHTML = "<h2>Drawn when scrolled to</h2>";
             }).observe(document.getElementById("lazy"));</script>`,
          ),
        ];
      // Pages that send the browser on after they've loaded, while the crawl reads them: on this site, and to another.
      case "/moves":
        return [200, html, page("moves", `<script>setTimeout(() => { location.href = "/landed"; }, 300);</script>`)];
      case "/leaves": {
        const elsewhere = `${this.origin.replace("127.0.0.1", "localhost")}/elsewhere`;
        return [
          200,
          html,
          page("leaves", `<script>setTimeout(() => { location.href = "${elsewhere}"; }, 300);</script>`),
        ];
      }
      case "/c/ThinkSchool":
      case "/c/Veritasium":
      case "/c/Kurzgesagt":
      case "/c/MarquesBrownlee":
      case "/landed":
      case "/elsewhere":
      case "/team":
      case "/late":
        return [200, html, page(pathname.slice(1), `<a href="/">Home</a>`)];
      case "/products/1":
      case "/products/2":
      case "/products/3":
      case "/products/4":
        return [200, html, page(`Product ${pathname.at(-1)}`, `<a href="/">Home</a>`)];
      // A site hosted in a folder of this one, like Pinmeld's hosted sites.
      case "/sites/proto/":
        return [
          200,
          html,
          page(
            "Proto",
            `<a href="/sites/proto/about">About</a> <a href="/">Host</a> <a href="/sites/other/">Other</a>`,
          ),
        ];
      case "/sites/proto/about":
        return [200, html, page("Proto about", `<a href="/sites/proto/">Proto</a>`)];
      case "/robots.txt":
        return [200, "text/plain", "User-agent: *\nDisallow: /private\n"];
      case "/sitemap.xml":
        return [
          200,
          "application/xml",
          `<urlset><url><loc>${this.origin}/</loc></url><url><loc>${this.origin}/orphan</loc></url></urlset>`,
        ];
      default:
        return [404, html, page("Not found", "Nothing here")];
    }
  }
}

const site = new MappedSite();
const pinmeld = new FakeServer();
const sentPages: {
  url: string;
  route: string;
  finalUrl: string | null;
  title: string;
  error: string | null;
  status: number | null;
  depth: number;
  clickables: unknown[];
  links: unknown[];
}[] = [];
let finished: {
  status: string;
  capped: boolean;
  sitemapUrls: string[];
  note: string | null;
  groups: string[];
} | null = null;
let started: { startUrl: string; maxPages: number } | null = null;
let created = 0;
let context: BrowserContext;
let profile: string;
let extension = "";
let extensionId: string;

before(async () => {
  await site.start();
  await pinmeld.start();
  const run = { id: "r1", status: "running", pageCount: 0, maxPages: 50 };
  pinmeld.handle = (method, pathname, body) => {
    if (pathname === "/api/me") {
      return {
        id: "u1",
        email: "e2e@pinmeld.test",
        displayName: "E2E",
        isSystemAdmin: false,
        organizations: [{ id: "o1", name: "Acme", role: "Commenter" }],
        features: { docs: true, siteMaps: true },
      };
    }
    if (pathname === "/api/orgs/o1/docs" && method === "GET") {
      return {
        docs: [],
        folders: [],
        tags: [],
        canEdit: true,
        spaces: [{ projectId: null, name: "General", canEdit: true, folders: [] }],
      };
    }
    if (pathname === "/api/orgs/o1/docs" && method === "POST") created++;
    if (pathname === "/api/orgs/o1/docs" && method === "POST") return { id: "m1", folder: "", title: "Map", tags: [] };
    if (pathname === "/api/sitemaps") return [];
    if (pathname === "/api/docs/m1/sitemap") return { startUrl: "", canRun: true, runs: [], routeRules: [] };
    if (pathname === "/api/docs/m1/sitemap/runs" && method === "POST") {
      started = body as typeof started;
      return run;
    }
    if (pathname === "/api/docs/m1/sitemap/runs/r1/pages") {
      sentPages.push(...(body as { pages: typeof sentPages }).pages);
      return { ...run, pageCount: sentPages.length };
    }
    if (pathname === "/api/docs/m1/sitemap/runs/r1/finish") {
      finished = body as typeof finished;
      return { ...run, status: finished?.status, pageCount: sentPages.length };
    }
    return undefined;
  };

  extension = await withSiteAccess(path.resolve(import.meta.dirname, "../dist"));
  profile = await workDir("sitemap-");
  context = await chromium.launchPersistentContext(profile, {
    channel: "chromium",
    headless: process.env.E2E_HEADED !== "1",
    args: [`--disable-extensions-except=${extension}`, `--load-extension=${extension}`],
  });
  const worker = context.serviceWorkers()[0] ?? (await context.waitForEvent("serviceworker"));
  extensionId = new URL(worker.url()).host;
  const tokens = { accessToken: "e2e", refreshToken: null, expiresAt: Date.now() + 3_600_000 };
  await worker.evaluate(`chrome.storage.local.set(${JSON.stringify({ serverUrl: pinmeld.url, tokens })})`);
});

after(async () => {
  await context?.close();
  await rm(profile, { recursive: true, force: true }).catch(() => undefined);
  if (extension) await rm(extension, { recursive: true, force: true }).catch(() => undefined);
  site.stop();
  pinmeld.stop();
});

test("Map this site follows the site's links and sends what it finds", { timeout: 120_000 }, async () => {
  const mapper = await context.newPage();
  await mapper.goto(`chrome-extension://${extensionId}/sitemap.html?url=${encodeURIComponent(`${site.origin}/`)}`);
  await mapper.getByLabel("How many pages").selectOption("50");
  const start = mapper.getByRole("button", { name: "Start mapping" });
  await start.waitFor();
  await mapper.waitForFunction(() => !document.querySelector("button[disabled]"));
  await start.click();
  await mapper.getByText(/^Mapped \d+ pages/).waitFor({ timeout: 90_000 });

  assert.deepEqual(started, { startUrl: `${site.origin}/`, maxPages: 50 });
  const urls = sentPages.map((p) => new URL(p.url).pathname).sort();
  // Three products of the four (a few pages per route), the page added after loading, the broken page.
  assert.deepEqual(urls, [
    "/",
    "/about",
    "/c/Kurzgesagt",
    "/c/ThinkSchool",
    "/c/Veritasium",
    "/gone",
    "/late",
    "/leaves",
    "/moves",
    "/products/1",
    "/products/2",
    "/products/3",
    "/slow",
    "/team",
  ]);
  // Four channels linked together: /c is learned to be followed by a slug, so three of them are opened, as one route.
  assert.deepEqual(finished?.groups, ["/c"]);
  assert.ok(sentPages.filter((p) => p.url.includes("/c/")).every((p) => p.route === "/c/:slug"));
  assert.ok(!site.visited.includes("/logout"), "never follows Sign out");
  assert.ok(!site.visited.some((v) => v.startsWith("/private")), "keeps to robots.txt");

  const byPath = new Map(sentPages.map((p) => [new URL(p.url).pathname, p]));
  assert.equal(byPath.get("/gone")?.status, 404);
  assert.equal(byPath.get("/team")?.depth, 2);
  // Content drawn a while after loading, in an animation frame, is in the skeleton.
  const slow = byPath.get("/slow") as unknown as { skeleton: { blocks: { k: string; t?: string }[] } | null };
  assert.ok(
    slow.skeleton?.blocks.some((b) => b.k === "heading" && b.t === "Arrived late"),
    JSON.stringify(slow.skeleton?.blocks.map((b) => b.k)),
  );
  assert.ok(
    slow.skeleton?.blocks.some((b) => b.k === "heading" && b.t === "Drawn when scrolled to"),
    "content drawn only when scrolled to is in the skeleton",
  );
  // Read where it landed, not left waiting on.
  assert.equal(byPath.get("/moves")?.finalUrl, `${site.origin}/landed`);
  assert.equal(byPath.get("/moves")?.title, "landed");
  const leaves = byPath.get("/leaves");
  assert.ok(
    /another site/.test(String(leaves?.error)) || String(leaves?.finalUrl).includes("localhost"),
    JSON.stringify(leaves),
  );
  assert.deepEqual(byPath.get("/")?.clickables, [{ text: "Buy now", element: "div.fake-button" }]);
  // The home page's links: every product (opened or not), and nothing off the site or that signs out.
  const homeLinks = (byPath.get("/")?.links ?? []) as { url: string; route: string }[];
  assert.equal(homeLinks.filter((l) => l.route === "/products/:id").length, 4);
  assert.ok(!homeLinks.some((l) => new URL(l.url).hostname === "example.org" || l.url.endsWith("/logout")));

  // The home page's skeleton: boxes and problems, never what was typed.
  const home = byPath.get("/") as {
    skeleton?: { blocks: { k: string; i?: string[]; t?: string; s?: string }[]; issues: string[] };
    timing?: { load: number | null; requests: number };
    axe?: { id: string; nodes: { s: string }[] }[];
    axeError?: string | null;
  };
  const field = home.skeleton?.blocks.find((b) => b.k === "field");
  assert.deepEqual(field?.i, ["placeholder-label"]);
  assert.equal(field?.s, "input#q");
  assert.ok(!JSON.stringify(home).includes("typed secret"), "never records form values");
  assert.ok(home.skeleton?.blocks.some((b) => b.k === "image" && b.i?.includes("no-alt")));
  assert.ok(home.skeleton?.issues.includes("no-h1"));
  assert.ok(!home.axeError, home.axeError ?? "");
  assert.ok(
    home.axe?.some((v) => v.id === "image-alt" && v.nodes.length > 0),
    "axe-core runs on the page",
  );
  assert.ok((home.timing?.requests ?? 0) >= 1);

  assert.equal(finished?.status, "done");
  assert.equal(finished?.capped, false);
  assert.deepEqual(finished?.sitemapUrls, [`${site.origin}/`, `${site.origin}/orphan`]);
  assert.match(finished?.note ?? "", /robots\.txt/);

  // The tab the pages were opened in is closed again.
  assert.equal(context.pages().filter((p) => p.url().startsWith(site.origin)).length, 0);
});

test("A hosted site's Map this site link opens the mapper, which keeps to the site's folder", {
  timeout: 60_000,
}, async () => {
  sentPages.length = 0;
  site.visited.length = 0;
  const proto = `${site.origin}/sites/proto/`;
  const query = new URLSearchParams({ url: proto, scope: proto, title: "Proto map", org: "o1" });

  // Pinmeld's page links to the extension's mapper, which any page may open (in its own tab, not a frame).
  const host = await context.newPage();
  await host.goto(`${site.origin}/about`);
  await host.evaluate((href) => {
    const a = document.createElement("a");
    a.href = href;
    a.target = "_blank";
    a.textContent = "Map this site";
    document.body.append(a);
  }, `chrome-extension://${extensionId}/sitemap.html?${query}`);
  const [mapper] = await Promise.all([context.waitForEvent("page"), host.getByText("Map this site").click()]);
  await mapper.waitForLoadState();
  await mapper.getByLabel("Title").waitFor();
  assert.equal(await mapper.getByLabel("Title").inputValue(), "Proto map");
  await mapper.getByText(/Only pages in .*\/sites\/proto\/ are visited/).waitFor();
  await mapper.getByLabel("How many pages").selectOption("50");
  await mapper.waitForFunction(() => !document.querySelector("button[disabled]"));
  await mapper.getByRole("button", { name: "Start mapping" }).click();
  await mapper.getByText(/^Mapped \d+ pages/).waitFor({ timeout: 45_000 });

  assert.deepEqual(sentPages.map((p) => new URL(p.url).pathname).sort(), ["/sites/proto/", "/sites/proto/about"]);
  assert.ok(!site.visited.includes("/robots.txt"), "the host's robots.txt isn't the hosted site's");
  assert.ok(!site.visited.includes("/sites/other/") && !site.visited.includes("/"), "keeps to the folder");
  const links = sentPages.flatMap((p) => p.links as { url: string }[]).map((l) => new URL(l.url).pathname);
  assert.ok(
    links.every((l) => l.startsWith("/sites/proto/")),
    JSON.stringify(links),
  );
  await host.close();
  await mapper.close();
});

test("Run again opens the mapper on that map, and ends with what changed", { timeout: 60_000 }, async () => {
  sentPages.length = 0;
  created = 0;
  const query = new URLSearchParams({ url: `${site.origin}/sites/proto/`, org: "o1", map: "m1", mapTitle: "Proto" });
  const mapper = await context.newPage();
  await mapper.goto(`chrome-extension://${extensionId}/sitemap.html?${query}`);
  const target = mapper.getByLabel("Keep the map in");
  await mapper.waitForFunction(() => !document.querySelector("button[disabled]"));
  assert.equal(await target.inputValue(), "map:m1");
  assert.equal(await mapper.getByLabel("Title").count(), 0, "no new map to name");
  await mapper.getByLabel("How many pages").selectOption("50");
  await mapper.getByRole("button", { name: "Start mapping" }).click();
  await mapper.getByRole("button", { name: "See what changed in Pinmeld" }).waitFor({ timeout: 45_000 });
  assert.equal(created, 0, "runs the map again rather than making another");
  assert.ok(sentPages.length > 0);
  await mapper.close();
});

test("Go to opens a page scrolled to an element drawn late, outlined, and says when it isn't there", {
  timeout: 60_000,
}, async () => {
  const tab = await context.newPage();
  // As the map's "Go to" links: the page's address (its query kept) with the hidden directive naming the element.
  await tab.goto(`${site.origin}/slow?v=1#:~:pinmeld=element:${encodeURIComponent("main > h1")}`);
  await tab.locator("pinmeld-go-to").waitFor({ state: "attached", timeout: 10_000 });
  await tab.waitForFunction(() => window.scrollY > 1000, undefined, { timeout: 5_000 });
  const address = await tab.evaluate(() => location.href);
  assert.ok(!address.includes("pinmeld="), "the directive is kept from the site");
  assert.ok(address.includes("?v=1"));

  await tab.goto(`${site.origin}/about#:~:pinmeld=element:${encodeURIComponent("#not-here")}`);
  await tab.locator("pinmeld-go-to").waitFor({ state: "attached", timeout: 25_000 });
  assert.equal(await tab.evaluate(() => window.scrollY), 0, "nothing to scroll to");
  await tab.close();
});

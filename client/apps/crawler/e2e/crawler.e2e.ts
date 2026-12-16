import http from "node:http";
import { createRequire } from "node:module";
import { afterAll, beforeAll, describe, expect, it } from "vitest";
import type { CrawlerJob, FinishRequest, PinmeldApi } from "../src/api";
import { runJob } from "../src/run";

const axePath = createRequire(import.meta.url).resolve("axe-core/axe.min.js");
const TOKEN = "0123456789abcdef0123456789abcdef";

function listen(handler: http.RequestListener): Promise<{ server: http.Server; port: number }> {
  const server = http.createServer(handler);
  return new Promise((resolve) =>
    server.listen(0, "127.0.0.1", () => resolve({ server, port: (server.address() as { port: number }).port })),
  );
}

const page = (title: string, body: string) =>
  `<!doctype html><html lang="en"><head><title>${title}</title></head><body><main><h1>${title}</h1>${body}</main></body></html>`;

/** The pages of the test site's signed-in area. */
const APP_PAGES = ["billing", "dashboard", "projects", "reports", "settings", "team"];

describe("the crawler service, in headless Chromium", () => {
  let site: http.Server;
  let sitePort = 0;
  let internal: http.Server;
  let internalPort = 0;
  const internalHits: string[] = [];
  /** Requests for /pixel from the site's other name (localhost), and whether they carried the sign-in header. */
  const pixelHeaders: (string | undefined)[] = [];
  /** /app's sign-ins: each lasts a few pages. Pages served with the consent pop-up still showing, and sign-ins made. */
  const appSessions = new Map<string, number>();
  let appSignIns = 0;
  let popupsServed = 0;

  beforeAll(async () => {
    ({ server: internal, port: internalPort } = await listen((request, response) => {
      internalHits.push(request.url ?? "");
      response.end("internal secret");
    }));
    ({ server: site, port: sitePort } = await listen((request, response) => {
      const url = new URL(request.url ?? "/", `http://${request.headers.host}`);
      const signedIn = /session=ok/.test(request.headers.cookie ?? "");
      const html = (body: string, status = 200, headers: http.OutgoingHttpHeaders = {}) => {
        response.writeHead(status, { "content-type": "text/html", ...headers });
        response.end(body);
      };
      if (url.pathname.startsWith("/app/") && url.pathname !== "/app/login") {
        // Signed in for a few pages only, as if the site's session ran out partway through a long crawl.
        const id = /app=(s\d+)/.exec(request.headers.cookie ?? "")?.[1];
        const left = id ? (appSessions.get(id) ?? 0) : 0;
        if (left <= 0) {
          response.writeHead(302, { location: "/app/login" });
          response.end();
          return;
        }
        appSessions.set(id!, left - 1);
        const consented = /consent=yes/.test(request.headers.cookie ?? "");
        if (!consented) popupsServed++;
        const popup = consented
          ? ""
          : `<div id="consent" role="dialog" aria-modal="true" style="position:fixed;inset:0;background:#0008">
                 <p>We use cookies</p><span id="accept" style="background:#eee;color:#ddd" onclick="document.cookie='consent=yes; path=/';this.parentNode.remove()">Accept</span>
               </div>`;
        const links = APP_PAGES.map((n) => `<a href="/app/${n}">${n}</a>`).join(" ");
        return html(page(`App ${url.pathname}`, `${links}${popup}`));
      }
      switch (url.pathname) {
        case "/.well-known/pinmeld.txt":
          response.end(`# Pinmeld\npinmeld-site-map: ${TOKEN}\n`);
          return;
        case "/robots.txt":
          response.end("User-agent: *\nDisallow: /private\n");
          return;
        case "/":
          return html(
            page(
              "Home",
              `<a href="/about">About</a> <a href="/account">Account</a> <a href="/leak">Leak</a> <a href="/header-only">Header</a> <a href="/private/x">Private</a>`,
            ),
          );
        case "/about":
          return html(page("About", `<a href="/">Home</a>`));
        case "/popup":
          return html(
            page(
              "Popup",
              `<a href="/visible">Visible link</a>
               <dialog open><a href="/overlay-link">Overlay link</a><button>Overlay button</button></dialog>`,
            ),
          );
        case "/visible":
        case "/overlay-link":
          return html(page("Linked page", ""));
        case "/leak":
          // A page that tries to reach the machine's own services, by every route a page has.
          return html(
            page(
              "Leak",
              `<img src="http://127.0.0.1:${internalPort}/img"><img src="http://localhost:${internalPort}/img2">
               <iframe src="http://127.0.0.1:${internalPort}/frame"></iframe>
               <script>fetch("http://127.0.0.1:${internalPort}/fetch").catch(() => {});
                 try { new WebSocket("ws://127.0.0.1:${internalPort}/ws"); } catch {}
                 fetch("http://169.254.169.254/latest/meta-data/").catch(() => {});</script>`,
            ),
          );
        case "/login":
          if (request.method === "POST") {
            let body = "";
            request.on("data", (c) => (body += c));
            request.on("end", () => {
              const form = new URLSearchParams(body);
              const ok = form.get("email") === "qa@example.test" && form.get("password") === "correct horse";
              if (ok) {
                response.writeHead(302, { location: "/account", "set-cookie": "session=ok; Path=/; HttpOnly" });
                response.end();
              } else
                html(
                  page(
                    "Sign in",
                    `<p>Wrong password</p><form method="post"><input type="email" name="email"><input type="password" name="password"></form>`,
                  ),
                );
            });
            return;
          }
          return html(
            page(
              "Sign in",
              `<form method="post"><input type="email" name="email"><input type="password" name="password"><button>Sign in</button></form>`,
            ),
          );
        case "/account":
          if (!signedIn) {
            response.writeHead(302, { location: "/login" });
            response.end();
            return;
          }
          return html(page("Your account", `<a href="/">Home</a> <a href="/logout">Sign out</a>`));
        case "/app/login": {
          if (request.method === "POST") {
            request.resume();
            request.on("end", () => {
              const id = `s${++appSignIns}`;
              appSessions.set(id, 4);
              response.writeHead(302, { location: "/app/", "set-cookie": `app=${id}; Path=/app; HttpOnly` });
              response.end();
            });
            return;
          }
          return html(
            page(
              "Sign in",
              `<form method="post"><input type="email" name="email"><input type="password" name="password"><button>Sign in</button></form>`,
            ),
          );
        }
        case "/header-only":
          if (request.headers["x-test-login"] !== "let-me-in") return html(page("Denied", ""), 403);
          // An image from the site's other name: a different origin, which mustn't get the header.
          return html(page("Header area", `<img src="http://localhost:${sitePort}/pixel">`));
        case "/pixel":
          pixelHeaders.push(request.headers["x-test-login"] as string | undefined);
          response.writeHead(200, { "content-type": "image/gif" });
          response.end();
          return;
      }
      return html(page("Not found", ""), 404);
    }));
  });

  afterAll(async () => {
    await new Promise((resolve) => site.close(resolve));
    await new Promise((resolve) => internal.close(resolve));
  });

  /** A fake Pinmeld: keeps what the crawler sends. */
  function fakeApi() {
    const sent: { url: string; title: string; error: string | null; status: number | null; skeleton: unknown }[] = [];
    let finished: FinishRequest | null = null;
    const api = {
      claim: async () => null,
      pages: async (
        _runId: string,
        pages: { url: string; title: string; error: string | null; status: number | null; skeleton: unknown }[],
      ) => {
        sent.push(...pages);
        return false;
      },
      screenshot: async () => {},
      finish: async (_runId: string, finish: FinishRequest) => {
        finished = finish;
      },
    } as unknown as PinmeldApi;
    return { api, sent, finished: () => finished };
  }

  const job = (over: Partial<CrawlerJob> = {}): CrawlerJob => ({
    runId: "run-1",
    docId: "doc-1",
    startUrl: `http://127.0.0.1:${sitePort}/`,
    maxPages: 20,
    scope: null,
    rules: [],
    verifyToken: TOKEN,
    login: null,
    cookies: [],
    ...over,
  });

  const options = () => ({ axePath, allow: [`127.0.0.1:${sitePort}`, `localhost:${sitePort}`], delayMs: 0 });

  it("signs in with a form, maps the site, and never reaches the machine's own services", async () => {
    const pinmeld = fakeApi();
    const result = await runJob(
      job({
        login: {
          kind: "form",
          url: `http://127.0.0.1:${sitePort}/login`,
          username: "qa@example.test",
          password: "correct horse",
          totp: null,
          headerName: null,
          headerValue: null,
        },
      }),
      pinmeld.api,
      options(),
    );
    expect(result.status, result.note ?? "").toBe("done");
    const byPath = new Map(pinmeld.sent.map((p) => [new URL(p.url).pathname, p]));
    expect([...byPath.keys()].sort()).toEqual(["/", "/about", "/account", "/header-only", "/leak"]);
    // Signed in: the account page itself, not the sign-in page it sends strangers to.
    expect(byPath.get("/account")?.title).toBe("Your account");
    expect(byPath.get("/about")?.skeleton).toBeTruthy();
    expect(byPath.get("/header-only")?.status).toBe(403);
    // Images, frames, fetches, WebSockets and the metadata address: nothing got through.
    expect(internalHits).toEqual([]);
  });

  it("clicks a pop-up away and signs in again when the site signs it out partway", async () => {
    const pinmeld = fakeApi();
    const result = await runJob(
      job({
        startUrl: `http://127.0.0.1:${sitePort}/app/`,
        dismiss: ["#accept"],
        login: {
          kind: "form",
          url: `http://127.0.0.1:${sitePort}/app/login`,
          username: "qa@example.test",
          password: "correct horse",
          totp: null,
          headerName: null,
          headerValue: null,
        },
      }),
      pinmeld.api,
      options(),
    );
    expect(result.status, result.note ?? "").toBe("done");
    expect(result.note).toMatch(/signed in again/);
    expect(appSignIns).toBeGreaterThan(1);
    const titles = pinmeld.sent.map((p) => p.title);
    // Every page read as itself: none kept as the sign-in page it was sent to.
    expect(titles).not.toContain("Sign in");
    expect(pinmeld.sent.map((p) => new URL(p.url).pathname).sort()).toEqual([
      "/app/",
      ...APP_PAGES.map((n) => `/app/${n}`).sort(),
    ]);
    // Shown where signing in lands and on the first page read, where it was clicked away; the site remembered, so the
    // other pages (and the sign-ins after) came without it.
    expect(popupsServed).toBe(2);
  });

  it("doesn't include automatically hidden pop-ups in the page map", async () => {
    const pinmeld = fakeApi();
    const result = await runJob(
      job({ startUrl: `http://127.0.0.1:${sitePort}/popup`, screenshots: true, maxPages: 3 }),
      pinmeld.api,
      options(),
    );
    expect(result.status, result.note ?? "").toBe("done");
    const mapped = pinmeld.sent.find((p) => new URL(p.url).pathname === "/popup");
    expect(mapped?.skeleton).toBeTruthy();
    expect(JSON.stringify(mapped?.skeleton)).not.toContain("Overlay");
    expect(pinmeld.sent.map((p) => new URL(p.url).pathname)).not.toContain("/overlay-link");
    expect(pinmeld.sent.map((p) => new URL(p.url).pathname)).toContain("/visible");
  });

  it("refuses a site that doesn't publish the map's line", async () => {
    const pinmeld = fakeApi();
    const result = await runJob(job({ verifyToken: "ffffffffffffffffffffffffffffffff" }), pinmeld.api, options());
    expect(result.status).toBe("failed");
    expect(result.note).toMatch(/pinmeld\.txt/);
    expect(pinmeld.sent).toEqual([]);
  });

  it("says why when signing in doesn't work", async () => {
    const pinmeld = fakeApi();
    const result = await runJob(
      job({
        login: {
          kind: "form",
          url: `http://127.0.0.1:${sitePort}/login`,
          username: "qa@example.test",
          password: "wrong",
          totp: null,
          headerName: null,
          headerValue: null,
        },
      }),
      pinmeld.api,
      options(),
    );
    expect(result.status).toBe("failed");
    expect(result.note).toMatch(/Signing in didn't work/);
  });

  it("sends a sign-in header to the site only", async () => {
    const pinmeld = fakeApi();
    const result = await runJob(
      job({
        login: {
          kind: "header",
          url: null,
          username: null,
          password: null,
          totp: null,
          headerName: "X-Test-Login",
          headerValue: "let-me-in",
        },
      }),
      pinmeld.api,
      options(),
    );
    expect(result.status, result.note ?? "").toBe("done");
    const area = pinmeld.sent.find((p) => p.url.endsWith("/header-only"));
    expect(area?.status).toBe(200);
    expect(area?.title).toBe("Header area");
    expect(pixelHeaders.length).toBeGreaterThan(0);
    expect(pixelHeaders.every((h) => h === undefined)).toBe(true);
  });
});

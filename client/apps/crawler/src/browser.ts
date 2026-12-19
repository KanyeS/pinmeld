import { readFile } from "node:fs/promises";
import {
  type CollectedPage,
  CRAWLER_NAME,
  collectPage,
  dismissPopups,
  hidePopups,
  type PageShot,
  runAxe,
} from "@pinmeld/sitemap";
import { type Browser, type BrowserContext, chromium, type Page } from "playwright-core";

/** How long a page gets to load before it counts as not loading. */
const LOAD_TIMEOUT_MS = 20_000;
/** After loading: the page must stop changing for this long (and at least twice this long passes)… */
const SETTLE_MS = 1_000;
/** …or this long passes. */
const MAX_SETTLE_MS = 10_000;
/** Reading a loaded page: settling, scrolling through it (6 seconds at most), settling again, then reading it. */
const READ_TIMEOUT_MS = 2 * MAX_SETTLE_MS + 20_000;
const AXE_TIMEOUT_MS = 30_000;
/** A page that sends the browser on after it has loaded is followed this many times. */
const MAX_HOPS = 3;
/** The tab is replaced after this many pages, so what pages leave behind in it doesn't build up. */
const PAGES_PER_TAB = 50;
/** The size pages are drawn at: a laptop's, as in the extension's window. */
const VIEWPORT = { width: 1280, height: 900 };
/** A full-page screenshot stops this far down: longer pages are cut off (and a taller image would strain the crawler's memory). */
const MAX_SHOT_HEIGHT = 12_000;
const SHOT_TIMEOUT_MS = 30_000;

export interface BrowserOptions {
  /** The filtering proxy's port: the browser's only way out. */
  proxyPort: number;
  /** axe-core's script. */
  axePath: string;
  /** Chromium to use instead of Playwright's (tests). */
  executablePath?: string;
}

/**
 * Headless Chromium for one run, closed afterwards, so nothing (cookies, a sign-in) carries from one map's run to the
 * next. Every request it makes goes through the filtering proxy, loopback included (Playwright adds `<-loopback>` to
 * Chromium's bypass list, so localhost isn't let through either).
 */
export async function launchBrowser(options: BrowserOptions): Promise<Browser> {
  return chromium.launch({
    headless: true,
    ...(options.executablePath ? { executablePath: options.executablePath } : {}),
    proxy: { server: `http://127.0.0.1:${options.proxyPort}` },
    args: [
      // The container's /dev/shm is small.
      "--disable-dev-shm-usage",
      // WebRTC mustn't go round the proxy with UDP.
      "--force-webrtc-ip-handling-policy=disable_non_proxied_udp",
      "--webrtc-ip-handling-policy=disable_non_proxied_udp",
      "--disable-quic",
      // Memory: one page at a time, each with a bounded JavaScript heap.
      "--renderer-process-limit=2",
      "--js-flags=--max-old-space-size=384",
      "--disable-gpu",
      "--mute-audio",
    ],
  });
}

/** A cookie to set before crawling (a hosted site's pass). */
export interface StartCookie {
  name: string;
  value: string;
  url: string;
}

/** One run's browsing: a fresh context (no cookies of anyone's), a tab, and the reading of pages. */
export class CrawlSession {
  private page: Page;
  private pagesInTab = 0;
  private axeSource: string | null = null;
  /** Whether pages are screenshotted after they're read (the map takes screenshots). */
  screenshots = false;
  /** The map's own selectors to hide from screenshots, besides the pop-ups found by {@link hidePopups}. */
  hide: string[] = [];
  /** The map's pop-up buttons, clicked before each page is read (see {@link dismissPopups}). */
  dismiss: string[] = [];
  /** Pages visited, and whether a pop-up button has been clicked yet: after a few, pop-ups aren't waited for long. */
  private visits = 0;
  private dismissedOnce = false;

  private constructor(
    readonly context: BrowserContext,
    page: Page,
    private readonly axePath: string,
    private readonly proxyPort: number,
  ) {
    this.page = page;
  }

  static async open(
    browser: Browser,
    options: {
      axePath: string;
      proxyPort: number;
      cookies: StartCookie[];
      header?: { origin: string; name: string; value: string };
    },
  ): Promise<CrawlSession> {
    const userAgent = `${(await browser.newBrowserCDPSession().then(async (cdp) => (await cdp.send("Browser.getVersion")).userAgent)).replace("HeadlessChrome", "Chrome")} ${CRAWLER_NAME}/1.0`;
    const context = await browser.newContext({
      viewport: VIEWPORT,
      userAgent,
      acceptDownloads: false,
      serviceWorkers: "block",
      proxy: { server: `http://127.0.0.1:${options.proxyPort}` },
    });
    if (options.cookies.length > 0) {
      await context.addCookies(
        options.cookies.map((c) => {
          const url = new URL(c.url);
          return {
            name: c.name,
            value: c.value,
            domain: url.hostname,
            path: url.pathname,
            httpOnly: true,
            secure: url.protocol === "https:",
            sameSite: "Lax" as const,
          };
        }),
      );
    }
    // A sign-in header goes to the site only, never to anything else its pages load.
    const header = options.header;
    if (header) {
      await context.route(
        (url) => url.origin === header.origin,
        (route) =>
          route.continue({ headers: { ...route.request().headers(), [header.name.toLowerCase()]: header.value } }),
      );
    }
    return new CrawlSession(context, await context.newPage(), options.axePath, options.proxyPort);
  }

  /** The tab, for signing in. */
  get tab(): Page {
    return this.page;
  }

  /** A file on the site (robots.txt, sitemap.xml, pinmeld.txt) through the same proxy; null when there isn't one. */
  async fetchText(url: string): Promise<string | null> {
    try {
      const response = await this.context.request.get(url, {
        timeout: 15_000,
        maxRedirects: 3,
        failOnStatusCode: false,
      });
      if (!response.ok()) return null;
      const text = await response.text();
      return text.length > 5_000_000 ? text.slice(0, 5_000_000) : text;
    } catch {
      return null;
    }
  }

  /**
   * Opens `url` and reads it; a sentence saying what went wrong when it can't. A page that sends the browser on after it
   * has loaded is read where it lands, after at most {@link MAX_HOPS} moves.
   */
  async visit(url: string): Promise<(CollectedPage & { shot?: PageShot | null }) | string> {
    await this.freshTab();
    try {
      await this.page.goto(url, { waitUntil: "load", timeout: LOAD_TIMEOUT_MS });
    } catch (error) {
      return this.failed(error);
    }
    await this.dismissPopups();
    if (this.screenshots) await this.hideDetectedPopups();
    for (let hop = 0; ; hop++) {
      try {
        const page = (await within(
          this.page.evaluate(`(${collectPage.toString()})(${SETTLE_MS}, ${MAX_SETTLE_MS})`),
          READ_TIMEOUT_MS,
          "The page took more than 40 seconds to read after it loaded.",
        )) as CollectedPage;
        const axe = await this.audit();
        if (axe !== undefined) page.axe = axe;
        return this.screenshots ? { ...page, shot: await this.shot() } : page;
      } catch (error) {
        if (!moved(error)) return this.failed(error);
        if (hop >= MAX_HOPS) return "The page kept sending the browser to other addresses, so Pinmeld didn't read it.";
        try {
          await this.page.waitForLoadState("load", { timeout: LOAD_TIMEOUT_MS });
        } catch (loadError) {
          return this.failed(loadError);
        }
      }
    }
  }

  /**
   * Clicks the map's pop-up buttons, so the pop-up isn't read as part of every page. Waits a while for a pop-up that comes
   * up late on the first pages; once one has been clicked (the site remembers), or after a few pages, hardly at all. A
   * click that sends the browser on is caught when the page is read.
   */
  private async dismissPopups(): Promise<void> {
    this.visits++;
    if (this.dismiss.length === 0) return;
    const waitMs = this.dismissedOnce || this.visits > 3 ? 300 : 1500;
    const clicked = await within(
      this.page.evaluate(
        `(${dismissPopups.toString()})(${JSON.stringify(this.dismiss)}, ${waitMs})`,
      ) as Promise<number>,
      waitMs + 5_000,
      "",
    ).catch(() => 0);
    if (clicked > 0) this.dismissedOnce = true;
  }

  /** Hides automatically detected pop-ups before reading, so the map outline matches its screenshot. */
  private async hideDetectedPopups(): Promise<void> {
    await this.page.evaluate(`(${hidePopups.toString()})([])`).catch(() => undefined); // a page that moved on is read (or not) as usual
  }

  /** The whole page as a JPEG (Playwright makes no WebP), from the top, at most {@link MAX_SHOT_HEIGHT} tall; null when it can't. */
  private async shot(): Promise<PageShot | null> {
    try {
      // The page has been read already: what's hidden now only leaves the screenshot.
      await this.page.evaluate(`(${hidePopups.toString()})(${JSON.stringify(this.hide)})`).catch(() => undefined);
      const full = (await this.page.evaluate(
        "Math.max(document.documentElement.scrollHeight, document.body ? document.body.scrollHeight : 0)",
      )) as number;
      const height = Math.max(1, Math.min(MAX_SHOT_HEIGHT, Math.round(full)));
      const image = await within(
        this.page.screenshot({
          type: "jpeg",
          quality: 70,
          fullPage: true,
          clip: { x: 0, y: 0, width: VIEWPORT.width, height },
          animations: "disabled",
          timeout: SHOT_TIMEOUT_MS,
        }),
        SHOT_TIMEOUT_MS + 5_000,
        "The screenshot took too long.",
      );
      return { image: new Blob([new Uint8Array(image)], { type: "image/jpeg" }), width: VIEWPORT.width, height };
    } catch {
      return null; // the page is still mapped, without one
    }
  }

  /** Checks the page with axe-core; a sentence when it can't. Evaluated through the DevTools protocol, so a page's CSP doesn't stop it. */
  private async audit(): Promise<CollectedPage["axe"]> {
    try {
      this.axeSource ??= await readFile(this.axePath, "utf8");
      const result = await within(
        (async () => {
          await this.page.evaluate(this.axeSource!);
          return this.page.evaluate(`(${runAxe.toString()})()`);
        })(),
        AXE_TIMEOUT_MS,
        "axe-core took more than 30 seconds on this page, so it wasn't checked.",
      );
      return (result as CollectedPage["axe"]) ?? "axe-core didn't answer.";
    } catch (error) {
      if (moved(error)) return "The page went to another address while axe-core checked it.";
      return error instanceof Error ? error.message.split("\n")[0]! : String(error);
    }
  }

  /** What a failed visit is sent as; a crashed tab is replaced before the next. */
  private failed(error: unknown): string {
    const message = failure(error);
    if (message.startsWith("The page crashed")) this.pagesInTab = PAGES_PER_TAB;
    return message;
  }

  /** A new tab every so often, and after a page crashed. */
  private async freshTab(): Promise<void> {
    if (this.pagesInTab++ < PAGES_PER_TAB && !this.page.isClosed()) return;
    const old = this.page;
    this.page = await this.context.newPage();
    this.pagesInTab = 1;
    await old.close().catch(() => undefined);
  }

  async close(): Promise<void> {
    await this.context.close().catch(() => undefined);
  }

  /** The proxy's port, for the log. */
  get proxy(): number {
    return this.proxyPort;
  }
}

function moved(error: unknown): boolean {
  const message = error instanceof Error ? error.message : String(error);
  return /Execution context was destroyed|navigat|Cannot find context|frame was detached/i.test(message);
}

/** What a failed visit is sent as. */
function failure(error: unknown): string {
  const message = error instanceof Error ? error.message : String(error);
  if (/Target crashed|Page crashed/i.test(message)) return "The page crashed (it may have used too much memory).";
  if (/Timeout .* exceeded/i.test(message)) return "The page took more than 20 seconds to load.";
  if (/ERR_TUNNEL_CONNECTION_FAILED|ERR_PROXY|ERR_ACCESS_DENIED/i.test(message))
    return "The page is at an address Pinmeld's crawler doesn't visit (a private network).";
  const net = /net::(ERR_[A-Z_]+)/.exec(message);
  if (net) return `The page didn't load (${net[1]}).`;
  return message.split("\n")[0]!;
}

/** `promise`, or an error saying `message` when it takes longer than `ms`. */
function within<T>(promise: Promise<T>, ms: number, message: string): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const late = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new Error(message)), ms);
  });
  promise.catch(() => undefined);
  return Promise.race([promise, late]).finally(() => clearTimeout(timer));
}

import {
  type CollectedPage,
  collectPage,
  dismissPopups,
  hidePopups,
  LEFT_SITE,
  type PageShot,
  runAxe,
} from "@pinmeld/sitemap";
import { fullPageShot } from "./shot";

/** axe-core's script, copied into the build by vite.config.ts. */
export const AXE_SCRIPT = "axe.js";

/** How long a page gets to load before it counts as not loading. */
const LOAD_TIMEOUT_MS = 20_000;
/** After loading: the page must stop changing for this long (and at least twice this long passes)… */
const SETTLE_MS = 1_000;
/** …or this long passes. */
const MAX_SETTLE_MS = 10_000;
/** Reading a loaded page: settling, scrolling through it (6 seconds at most), settling again, then reading it. */
const READ_TIMEOUT_MS = 2 * MAX_SETTLE_MS + 20_000;
/** Checking it with axe-core, which can take long on a page with thousands of elements. */
const AXE_TIMEOUT_MS = 30_000;

/** The size of the window pages are opened in: a laptop's, so skeletons show the desktop layout. */
const WINDOW = { width: 1280, height: 900 };

/**
 * The tab a site map's crawl opens pages in, one after another, in the person's own browser (so pages that need them see
 * their usual cookies and sign-ins). Needs host access to the site, asked for before the crawl starts.
 *
 * It's the only tab of a window of its own, not a background tab: browsers hardly draw background tabs (no animation
 * frames, lazy content never in view), so apps that draw their content after loading showed only their header.
 */
export class CrawlTab {
  /** Whether pages are screenshotted after they're read (the map takes screenshots, and the browser allows them). */
  screenshots = false;
  /** The map's own selectors to hide from screenshots, besides the pop-ups found by hidePopups. */
  hide: string[] = [];
  /** The map's pop-up buttons, clicked before each page is read (see dismissPopups). */
  dismiss: string[] = [];
  /** Pages visited, and whether a pop-up button has been clicked yet: after a few, pop-ups aren't waited for long. */
  private visits = 0;
  private dismissedOnce = false;

  private constructor(
    private readonly tabId: number,
    private readonly windowId: number | undefined,
  ) {}

  static async open(): Promise<CrawlTab> {
    const window = await chrome.windows.create({ url: "about:blank", focused: false, type: "normal", ...WINDOW });
    const tab = window?.tabs?.[0];
    if (tab?.id === undefined) throw new Error("Couldn't open a window to visit the pages in.");
    return new CrawlTab(tab.id, window?.id);
  }

  /**
   * Opens `url` and reads it; a sentence saying what went wrong when it can't. A page that sends the browser on after it
   * has loaded (a meta refresh, a script) is read where it lands, after at most {@link MAX_HOPS} such moves.
   */
  async visit(url: string): Promise<(CollectedPage & { shot?: PageShot | null }) | string> {
    try {
      const current = await chrome.tabs.get(this.tabId);
      // A change of fragment alone doesn't load anything: go through a blank page so the app starts on the new route.
      if (current.url && sameDocument(current.url, url)) await this.navigate("about:blank");
      await this.navigate(url);
    } catch (error) {
      return this.failure(error);
    }
    await this.dismissPopups();
    if (this.screenshots) await this.hideDetectedPopups();
    for (let hop = 0; ; hop++) {
      const moved = this.whenLoading();
      try {
        // The crawl mustn't wait forever on one page: a script still running is ended by the next page loading.
        const [result] = await within(
          Promise.race([
            chrome.scripting.executeScript({
              target: { tabId: this.tabId },
              func: collectPage,
              args: [SETTLE_MS, MAX_SETTLE_MS],
            }),
            moved.promise,
          ]),
          READ_TIMEOUT_MS,
          "The page took more than 40 seconds to read after it loaded.",
        );
        const page = result?.result as CollectedPage | undefined;
        if (!page) {
          // Chrome ends a read with nothing when the page leaves mid-read, sometimes before saying it's loading.
          if ((await chrome.tabs.get(this.tabId)).status === "loading") throw new MovedError();
          return "The page couldn't be read.";
        }
        const axe = await this.audit();
        if (axe !== undefined) page.axe = axe;
        if (this.screenshots && this.windowId !== undefined)
          return { ...page, shot: await fullPageShot(this.tabId, this.windowId, this.hide) };
        return page;
      } catch (error) {
        if (!(error instanceof MovedError)) return this.failure(error);
        if (hop >= MAX_HOPS) return "The page kept sending the browser to other addresses, so Pinmeld didn't read it.";
        try {
          await this.loaded();
        } catch (loadError) {
          return this.failure(loadError);
        }
      } finally {
        moved.cancel();
      }
    }
  }

  /** What a failed visit is sent as; the crawl stops when the tab was closed. */
  private failure(error: unknown): string {
    if (error instanceof TabClosedError) throw error;
    const message = error instanceof Error ? error.message : String(error);
    if (/No tab with id/i.test(message)) throw new TabClosedError();
    if (/error page/i.test(message)) return "The page didn't load (the browser showed an error page).";
    if (/Cannot access|permission|must request permission/i.test(message)) return LEFT_SITE;
    return message;
  }

  /** Rejects with {@link MovedError} when the tab starts loading another page (until cancelled). */
  private whenLoading(): { promise: Promise<never>; cancel: () => void } {
    let cancel = () => {};
    const promise = new Promise<never>((_, reject) => {
      const onUpdated = (tabId: number, change: chrome.tabs.OnUpdatedInfo) => {
        if (tabId !== this.tabId || change.status !== "loading") return;
        cancel();
        reject(new MovedError());
      };
      cancel = () => chrome.tabs.onUpdated.removeListener(onUpdated);
      chrome.tabs.onUpdated.addListener(onUpdated);
    });
    promise.catch(() => undefined);
    return { promise, cancel };
  }

  /** Checks the page with axe-core: its script first, then a run. A sentence when it can't. */
  private async audit(): Promise<CollectedPage["axe"]> {
    try {
      const run = async () => {
        await chrome.scripting.executeScript({ target: { tabId: this.tabId }, files: [AXE_SCRIPT] });
        return chrome.scripting.executeScript({ target: { tabId: this.tabId }, func: runAxe });
      };
      const moved = this.whenLoading();
      const [result] = await within(
        Promise.race([run(), moved.promise]).finally(moved.cancel),
        AXE_TIMEOUT_MS,
        "axe-core took more than 30 seconds on this page, so it wasn't checked.",
      );
      return (result?.result as CollectedPage["axe"]) ?? "axe-core didn't answer.";
    } catch (error) {
      if (error instanceof MovedError) return "The page went to another address while axe-core checked it.";
      return error instanceof Error ? error.message : String(error);
    }
  }

  /**
   * Clicks the map's pop-up buttons, so the pop-up isn't read as part of every page. Waits a while for a pop-up that comes
   * up late on the first pages; once one has been clicked (the site remembers), or after a few pages, hardly at all. A
   * page it can't run in (another site's) is left alone; a click that sends the tab on is caught when the page is read.
   */
  private async dismissPopups(): Promise<void> {
    this.visits++;
    if (this.dismiss.length === 0) return;
    const waitMs = this.dismissedOnce || this.visits > 3 ? 300 : 1500;
    try {
      const [result] = await chrome.scripting.executeScript({
        target: { tabId: this.tabId },
        func: dismissPopups,
        args: [this.dismiss, waitMs],
      });
      if (typeof result?.result === "number" && result.result > 0) this.dismissedOnce = true;
    } catch {
      // not a page Pinmeld can run in, or it moved on: it's read (or not) as usual
    }
  }

  /** Hides automatically detected pop-ups before reading, so the map outline matches its screenshot. */
  private async hideDetectedPopups(): Promise<void> {
    try {
      await chrome.scripting.executeScript({
        target: { tabId: this.tabId },
        func: hidePopups,
        args: [[]],
      });
    } catch {
      // not a page Pinmeld can run in, or it moved on: read it as usual
    }
  }

  /** Brings the crawl's window forward, for the person to sign in to the site in it. */
  async bringForward(): Promise<void> {
    if (this.windowId !== undefined)
      await chrome.windows.update(this.windowId, { focused: true }).catch(() => undefined);
    else await chrome.tabs.update(this.tabId, { active: true }).catch(() => undefined);
  }

  async close(): Promise<void> {
    if (this.windowId !== undefined) await chrome.windows.remove(this.windowId).catch(() => undefined);
    else await chrome.tabs.remove(this.tabId).catch(() => undefined);
  }

  /** Points the tab at `url` and waits for it to finish loading. */
  private navigate(url: string): Promise<void> {
    const loaded = this.loaded();
    loaded.catch(() => undefined);
    const updated = chrome.tabs.update(this.tabId, { url }).then(() => loaded);
    return Promise.race([loaded, updated]);
  }

  /** Waits for the tab to finish loading the page it's on its way to. */
  private loaded(): Promise<void> {
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        done();
        reject(new Error("The page took more than 20 seconds to load."));
      }, LOAD_TIMEOUT_MS);
      const onUpdated = (tabId: number, change: chrome.tabs.OnUpdatedInfo) => {
        if (tabId !== this.tabId || change.status !== "complete") return;
        done();
        resolve();
      };
      const onRemoved = (tabId: number) => {
        if (tabId !== this.tabId) return;
        done();
        reject(new TabClosedError());
      };
      const done = () => {
        clearTimeout(timer);
        chrome.tabs.onUpdated.removeListener(onUpdated);
        chrome.tabs.onRemoved.removeListener(onRemoved);
      };
      chrome.tabs.onUpdated.addListener(onUpdated);
      chrome.tabs.onRemoved.addListener(onRemoved);
    });
  }
}

/** A page that leads on to another (a meta refresh, a script) is followed this many times. */
const MAX_HOPS = 3;

/** The tab started loading another page while one was being read. */
class MovedError extends Error {}

/** Thrown when the person closes the crawl's tab: the crawl stops. */
export class TabClosedError extends Error {
  constructor() {
    super("The tab the pages were opened in was closed.");
  }
}

/** `promise`, or an error saying `message` when it takes longer than `ms`. */
function within<T>(promise: Promise<T>, ms: number, message: string): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const late = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new Error(message)), ms);
  });
  return Promise.race([promise, late]).finally(() => clearTimeout(timer));
}

function sameDocument(a: string, b: string): boolean {
  try {
    const x = new URL(a);
    const y = new URL(b);
    return x.origin === y.origin && x.pathname === y.pathname && x.search === y.search && x.hash !== y.hash;
  } catch {
    return false;
  }
}

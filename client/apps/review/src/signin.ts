import type { Browser, BrowserContext, Cookie, Page } from "playwright-core";
import {
  BANNER_SCRIPT,
  cookieKey,
  cookiesChangedOn,
  knownOrigins,
  loginReason,
  type OriginState,
  readPage,
  requestShowsSignedIn,
  SIGNED_IN_FLAG,
  type StorageState,
  siteOf,
  snapshot,
} from "./logins";

/**
 * The visible window the person signs in to a site in (sign_in_to_site). It watches, once a second, without opening
 * anything: the cookies, and the tabs the person has open. Every change is handed to `save` as it happens, so nothing is
 * lost if the call is cancelled or the helper stops. It counts as signed in when a tab has settled on the site, isn't a
 * login page, and either `checkUrl` (a page that needs a login) now loads in the window's session, or, without one, the
 * site has set new cookies since the window opened. It then says so in the window; the person closes it when they like.
 */

export type SignInStatus = "signed-in" | "closed" | "timed-out";

export interface SignInOutcome {
  status: SignInStatus;
  /** Where the window's tab was. */
  url: string;
  state: StorageState;
}

export interface SignInWindowOptions {
  url: string;
  /** A page that needs a login, fetched in the window's session to tell when the person is signed in. */
  checkUrl?: string | undefined;
  /** The sign-ins to start from. */
  state: StorageState | null;
  timeoutMs: number;
  /** Each new state of the window's sign-ins, as it changes and when the window goes. */
  save(state: StorageState, status: SignInStatus | "changed"): Promise<void>;
}

const TICK_MS = 1000;

export class SignInWindow {
  readonly #browser: Browser;
  readonly #context: BrowserContext;
  readonly #options: SignInWindowOptions;
  readonly #sites: Set<string>;
  readonly #known: Map<string, OriginState>;
  readonly #before: Set<string>;
  readonly #lastUrls = new WeakMap<Page, string>();
  #lastSaved = "";
  #last: StorageState;
  #lastUrl: string;
  #signedIn = false;
  #closing = false;
  #resolveFirst!: (outcome: SignInOutcome) => void;
  /** The first of: signed in, the window closed, or the time limit. */
  readonly firstOutcome: Promise<SignInOutcome>;
  /** When the window has gone, after the last save. */
  readonly finished: Promise<SignInOutcome>;

  private constructor(browser: Browser, context: BrowserContext, options: SignInWindowOptions, cookies: Cookie[]) {
    this.#browser = browser;
    this.#context = context;
    this.#options = options;
    this.#sites = new Set(
      [options.url, options.checkUrl].filter(Boolean).map((u) => siteOf(new URL(u as string).hostname)),
    );
    this.#known = knownOrigins(options.state);
    this.#before = new Set(cookies.map(cookieKey));
    this.#last = options.state ?? { cookies, origins: [] };
    this.#lastUrl = options.url;
    this.firstOutcome = new Promise((resolve) => {
      this.#resolveFirst = resolve;
    });
    this.finished = this.#watch();
  }

  static async open(browser: Browser, options: SignInWindowOptions): Promise<SignInWindow> {
    const context = await browser.newContext({
      viewport: null,
      ...(options.state ? { storageState: options.state } : {}),
    });
    await context.addInitScript(BANNER_SCRIPT);
    const page = await context.newPage();
    const window = new SignInWindow(browser, context, options, await context.cookies());
    // Not awaited to the end: the address may send the browser through a sign-in provider and back for a while.
    await page.goto(options.url, { waitUntil: "domcontentloaded" }).catch(() => undefined);
    return window;
  }

  /** Which sites the window is for. */
  isFor(url: string): boolean {
    return this.#sites.has(siteOf(new URL(url).hostname));
  }

  get signedIn(): boolean {
    return this.#signedIn;
  }

  /** Brings the window's tab to the front, for when the person is asked again. */
  async show(): Promise<void> {
    await this.#context
      .pages()[0]
      ?.bringToFront()
      .catch(() => undefined);
  }

  /** The window's sign-ins now, saved. */
  async saveNow(): Promise<StorageState> {
    await this.#take("changed");
    return this.#last;
  }

  /** Closes the window, keeping its sign-ins (`keep`) or not. */
  async close(keep = true): Promise<void> {
    if (keep) await this.saveNow().catch(() => undefined);
    this.#closing = true;
    await this.#browser.close().catch(() => undefined);
    await this.finished.catch(() => undefined);
  }

  async #watch(): Promise<SignInOutcome> {
    const deadline = Date.now() + this.#options.timeoutMs;
    let disconnected = false;
    this.#browser.once("disconnected", () => {
      disconnected = true;
    });
    let status: SignInStatus = "timed-out";
    for (;;) {
      await new Promise((resolve) => setTimeout(resolve, TICK_MS));
      if (disconnected || this.#closing || this.#context.pages().length === 0) {
        status = "closed";
        break;
      }
      if (Date.now() > deadline) break;
      try {
        await this.#take("changed");
        if (!this.#signedIn && (await this.#isSignedIn())) {
          this.#signedIn = true;
          await this.#take("signed-in", true);
          this.#resolveFirst({ status: "signed-in", url: this.#lastUrl, state: this.#last });
          await this.#context.addInitScript(`globalThis[${JSON.stringify(SIGNED_IN_FLAG)}] = true;`);
          for (const page of this.#context.pages())
            await page
              .evaluate((flag) => {
                (globalThis as Record<string, unknown>)[flag] = true;
                (globalThis as { __pinmeldSignInBanner?: () => void }).__pinmeldSignInBanner?.();
              }, SIGNED_IN_FLAG)
              .catch(() => undefined);
        }
      } catch {
        // The window was closing as it was read: the next turn sees it.
      }
    }
    // The cookies can still be read while the browser runs (the person closed the last tab, or time's up).
    // close() has saved already (or was told not to); a browser that went away leaves the last turn's reading.
    if (!this.#closing) {
      const final = disconnected ? Promise.reject(new Error("gone")) : this.#take(status, true);
      await final.catch(() => this.#options.save(this.#last, status).catch(() => undefined));
    }
    await this.#browser.close().catch(() => undefined);
    const outcome = { status, url: this.#lastUrl, state: this.#last };
    this.#resolveFirst(outcome);
    return outcome;
  }

  /** Reads the window's sign-ins and saves them if they changed (or always, with `force`). */
  async #take(status: SignInStatus | "changed", force = false): Promise<void> {
    if (this.#closing) return;
    const state = await snapshot(this.#context, this.#known);
    this.#last = state;
    const page = this.#context.pages().find((p) => p.url().startsWith("http"));
    if (page) this.#lastUrl = page.url();
    const key = JSON.stringify(state);
    if (!force && key === this.#lastSaved) return;
    this.#lastSaved = key;
    await this.#options.save(state, status);
  }

  /** A tab settled on the site, not on a login page, and proof of a session. */
  async #isSignedIn(): Promise<boolean> {
    for (const page of this.#context.pages()) {
      const url = page.url();
      const settled = this.#lastUrls.get(page) === url;
      this.#lastUrls.set(page, url);
      if (!settled || !url.startsWith("http")) continue;
      const site = siteOf(new URL(url).hostname);
      if (!this.#sites.has(site)) continue;
      const read = await readPage(page);
      if (!read?.ready || read.url !== url || loginReason(url, read.password)) continue;
      const proof = this.#options.checkUrl
        ? await requestShowsSignedIn(this.#context, this.#options.checkUrl)
        : cookiesChangedOn(this.#before, this.#last.cookies, site);
      if (proof) {
        this.#lastUrl = url;
        return true;
      }
    }
    return false;
  }
}

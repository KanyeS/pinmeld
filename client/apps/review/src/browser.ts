import { execFile } from "node:child_process";
import { constants } from "node:fs";
import { chmod, copyFile, mkdir, mkdtemp, readFile, rename, rm, stat, writeFile } from "node:fs/promises";
import { createRequire } from "node:module";
import { homedir, tmpdir } from "node:os";
import { dirname, extname, isAbsolute, join } from "node:path";
import { parseJson } from "@pinmeld/json";
import { type Browser, type BrowserContext, chromium, type Disposable, type Page } from "playwright-core";
import { type Caption, captionHtml, webVtt } from "./captions";
import { isStorageState, knownOrigins, type OriginState, type StorageState, snapshot } from "./logins";
import { CLICKS_FLAG } from "./page/clicks";
import type { Step } from "./review";
import { type SignInStatus, SignInWindow } from "./signin";

/**
 * The browser Claude reviews pages in: Playwright's Chromium, one tab. Keeps the page's recent console errors and
 * failed requests for comments' details, and records the tab on request (Playwright's screencast of the open page, so
 * nothing reloads; clicks show as rings in the video, and captions and chapters can be drawn into it).
 * Sign-ins to the sites being reviewed (cookies and local storage) are kept in a file only the person can read, so
 * they sign in once, in a window of its own (signInToSite), and later sessions start signed in.
 */

/**
 * The address, if it's a web page (http or https). Anything else (file://, chrome://, data:…) is refused: Claude reads
 * what it opens, and a page it's reviewing could try to talk it into opening the person's own files.
 */
export function webAddress(url: string): string {
  let parsed: URL;
  try {
    parsed = new URL(url);
  } catch {
    throw new Error(`Not a web address: ${url}`);
  }
  if (parsed.protocol !== "https:" && parsed.protocol !== "http:")
    throw new Error(`Only web pages (http or https) can be opened, not ${parsed.protocol} addresses.`);
  return parsed.href;
}

export interface LogEntry {
  level: string;
  message: string;
  at: string;
}

export interface NetworkEntry {
  method: string;
  url: string;
  status: number;
  ms: number;
  at: string;
}

export interface Recording {
  /** The WebM file. */
  path: string;
  seconds: number;
  /** A still from the start, for places the video can't play. */
  poster: Buffer | null;
  width: number;
  height: number;
  /** Captions and chapters added while recording. */
  captions: Caption[];
  /** What was done while recording: clicks, pages opened… */
  steps: Step[];
}

export interface BrowserOptions {
  /** page.js, put into every page. */
  pageScript: string;
  headless: boolean;
  /** Where sign-ins to the reviewed sites are kept (Playwright storage state); none kept if null. */
  siteLogins: string | null;
  /** Starts Chromium; tests start the sign-in window headless. */
  launch?: (headless: boolean) => Promise<Browser>;
}

export interface SignInRequest {
  url: string;
  /** A page that needs a login, to tell when the person is signed in. */
  checkUrl?: string | undefined;
  /** Cancelling stops the wait; the window stays open for the person, and keeps saving their sign-in. */
  signal?: AbortSignal;
  /** Told what it's waiting for, every few seconds. */
  progress?: (message: string) => void;
}

/** Recordings stop by themselves after this long unless asked for longer, like the extension's. */
export const MAX_RECORDING_MS = 60_000;
/** The longest recording that can be asked for. */
export const LONGEST_RECORDING_MS = 10 * 60_000;
/** How long the sign-in window waits for the person. */
export const SIGN_IN_WINDOW_MS = 10 * 60_000;
const PROGRESS_MS = 5000;
/** How to install the Chromium that this playwright-core needs. */
export const INSTALL_BROWSER = `npx -y playwright-core@${createRequire(import.meta.url)("playwright-core/package.json").version} install chromium`;

const DEFAULT_VIEWPORT = { width: 1280, height: 800 };
/** Most console and network entries kept (the server keeps 20). */
const MAX_ENTRIES = 20;
const MAX_MESSAGE = 500;
/** A caption put up just before its page was left stays this long, so it can be read. */
const CAPTION_MIN_MS = 1500;

interface Recorder {
  page: Page;
  started: number;
  dir: string;
  path: string;
  limitMs: number;
  poster: Buffer | null;
  timer: NodeJS.Timeout;
  clicks: Disposable | null;
  captions: Caption[];
  steps: Step[];
  /** The page being shown, to tell when it's another. */
  pageUrl: string;
  /** The caption on screen now, if it stays until the next one. */
  overlay: Disposable | null;
}

export class ReviewBrowser {
  readonly #options: BrowserOptions;
  #browser: Browser | null = null;
  #context: BrowserContext | null = null;
  #page: Page | null = null;
  #viewport = DEFAULT_VIEWPORT;
  #console: LogEntry[] = [];
  #network: NetworkEntry[] = [];
  /** Local storage of the sites the review tab has been to, by origin. */
  #known = new Map<string, OriginState>();
  #recording: Recorder | null = null;
  #stopping: Promise<Recording> | null = null;
  /** The time limit a recording stopped at by itself (ms), until someone asks for it; 0 if it didn't. */
  #autoStopped = 0;
  /** The last recording, until a comment takes it, it's saved or a new one starts. */
  #finished: Recording | null = null;
  /** The sign-in window, while it's open. */
  #signIn: SignInWindow | null = null;
  /** Whether the review tab has the sign-in window's sign-ins (signed in, or the wait was cancelled). */
  #handedOver = false;

  constructor(options: BrowserOptions) {
    this.#options = options;
  }

  /** Recording, or finishing a recording. */
  get recording(): boolean {
    return this.#recording !== null || this.#stopping !== null;
  }

  /** The finished recording waiting for a comment, if any. */
  get finishedRecording(): Recording | null {
    return this.#finished;
  }

  get console(): LogEntry[] {
    return [...this.#console];
  }

  get network(): NetworkEntry[] {
    return [...this.#network];
  }

  /** The open page; fails if none is open yet. */
  page(): Page {
    if (!this.#page) throw new Error("No page is open: use open_page first.");
    return this.#page;
  }

  async open(url: string, viewport?: { width: number; height: number }): Promise<Page> {
    const address = webAddress(url);
    if (viewport && (viewport.width !== this.#viewport.width || viewport.height !== this.#viewport.height)) {
      this.#viewport = viewport;
      await this.#page?.setViewportSize(viewport);
    }
    const page = this.#page ?? (await this.#newContext({ state: await this.#savedLogins() }));
    await page.goto(address, { waitUntil: "load" });
    await page.waitForLoadState("networkidle", { timeout: 5000 }).catch(() => undefined);
    await this.#saveLogins();
    return page;
  }

  /**
   * Opens a visible window at the address for the person to sign in to the site, and returns as soon as they're
   * signed in (or close the window, or after 10 minutes). Their sign-in is saved as it changes, kept for later
   * sessions, and the review tab starts using it at once. Asked again while the window is open, it waits on the same
   * window. Cancelled, it saves what there is and leaves the window open: the sign-in still reaches the review tab.
   */
  async signInToSite(request: SignInRequest): Promise<{ status: SignInStatus; url: string }> {
    const address = webAddress(request.url);
    const checkUrl = request.checkUrl ? webAddress(request.checkUrl) : undefined;
    if (this.recording) throw new Error("Stop recording first.");
    let window = this.#signIn;
    if (window && !window.isFor(checkUrl ?? address)) {
      await window.close(true);
      window = null;
    }
    if (window) await window.show();
    else window = await this.#openSignInWindow(address, checkUrl);

    const started = Date.now();
    const minutes = SIGN_IN_WINDOW_MS / 60_000;
    const tell = () =>
      request.progress?.(
        `Waiting for you to sign in in the browser window that opened (${clock(Date.now() - started)} so far; it gives up after ${minutes} minutes). Claude carries on as soon as you're signed in.`,
      );
    tell();
    const ticker = setInterval(tell, PROGRESS_MS);
    try {
      const outcome = await Promise.race([window.firstOutcome, cancelled(request.signal)]);
      if (outcome === "cancelled") {
        // The person may still be signing in: the window stays, and whatever it has is the review tab's now.
        this.#handedOver = true;
        await window.saveNow().catch(() => undefined);
        throw new Error("Cancelled. The sign-in window stays open; once the person signs in there, it's kept.");
      }
      // A window asked again may have moved on since it saw the sign-in: read it afresh while it's open.
      const state = outcome.status === "signed-in" ? await window.saveNow().catch(() => outcome.state) : outcome.state;
      this.#handedOver = true;
      await this.#switchLogins(state, outcome.url);
      return { status: outcome.status, url: outcome.url };
    } finally {
      clearInterval(ticker);
    }
  }

  async #openSignInWindow(url: string, checkUrl: string | undefined): Promise<SignInWindow> {
    const browser = await (this.#options.launch ?? launch)(false);
    this.#handedOver = false;
    let window: SignInWindow | null = null;
    const opened = await SignInWindow.open(browser, {
      url,
      checkUrl,
      state: await this.#currentState(),
      timeoutMs: SIGN_IN_WINDOW_MS,
      save: async (state) => {
        // Before the review tab has it, the window's sign-in is the newest there is; after, it's added to the tab's.
        if (window && this.#signIn === window && this.#handedOver) await this.#adopt(state);
        else await this.#saveLogins(state);
      },
    }).catch(async (error) => {
      await browser.close().catch(() => undefined);
      throw error;
    });
    window = opened;
    this.#signIn = opened;
    void opened.finished.finally(() => {
      if (this.#signIn === opened) this.#signIn = null;
    });
    return opened;
  }

  /** Adds sign-ins to the review tab without reloading it, and keeps the result. */
  async #adopt(state: StorageState): Promise<void> {
    for (const origin of state.origins) this.#known.set(origin.origin, origin);
    if (!this.#context) {
      await this.#saveLogins(state);
      return;
    }
    await this.#context.addCookies(state.cookies).catch(() => undefined);
    await this.#saveLogins();
  }

  /** Forgets every sign-in to reviewed sites, here and on disk. */
  async forgetLogins(): Promise<void> {
    if (this.recording) throw new Error("Stop recording first.");
    await this.#signIn?.close(false);
    this.#signIn = null;
    this.#known = new Map();
    if (this.#options.siteLogins) await rm(this.#options.siteLogins, { force: true });
    await this.#switchLogins(null, this.#page?.url() ?? null);
  }

  /**
   * Starts recording the open page as it is (no reload: what's open, typed or scrolled stays). It stops by itself
   * after `maxSeconds` (60 by default, 600 at most).
   */
  async startRecording(options: { maxSeconds?: number } = {}): Promise<void> {
    if (this.recording) throw new Error("Already recording: use stop_recording first.");
    const page = this.page();
    const limitMs = recordingLimit(options.maxSeconds);
    await this.discardRecording();
    const dir = await mkdtemp(join(tmpdir(), "pinmeld-review-"));
    const path = join(dir, "page.webm");
    try {
      await page.screencast.start({ path, size: this.#viewport });
    } catch (error) {
      await rm(dir, { recursive: true, force: true });
      throw error;
    }
    const timer = setTimeout(() => {
      this.#autoStopped = limitMs;
      void this.stopRecording().catch(() => undefined);
    }, limitMs);
    timer.unref();
    const recorder: Recorder = {
      page,
      started: Date.now(),
      dir,
      path,
      limitMs,
      poster: null,
      timer,
      clicks: null,
      captions: [],
      steps: [],
      pageUrl: pageOf(page.url()),
      overlay: null,
    };
    this.#recording = recorder;
    this.#autoStopped = 0;
    // Clicks show as rings: in pages loaded from now on, and in the one open now.
    recorder.clicks = await page.context().addInitScript(`globalThis[${JSON.stringify(CLICKS_FLAG)}] = true;`);
    await setFlag(page, CLICKS_FLAG, true);
    recorder.poster = await page.screenshot({ type: "jpeg", quality: 70 }).catch(() => null);
  }

  /**
   * Draws a caption into the recording (a bar along the bottom, until the next caption or page, or for `seconds`), or a
   * chapter title (centred, for `seconds`, 2 by default). Both are kept with their times, for a captions file.
   */
  async caption(text: string, options: { chapter?: boolean; seconds?: number | undefined } = {}): Promise<number> {
    const recorder = this.#recording;
    if (!recorder || this.#stopping)
      throw new Error("Not recording: captions go in a recording (start_recording first).");
    const words = text.trim();
    if (!words) throw new Error("Write the caption's text.");
    const at = (Date.now() - recorder.started) / 1000;
    const seconds = options.seconds && options.seconds > 0 ? Math.min(options.seconds, 60) : undefined;
    const screencast = recorder.page.screencast;
    if (options.chapter) {
      const shown = seconds ?? 2;
      await screencast.showChapter(words, { duration: shown * 1000 });
      recorder.captions.push({ at, text: words, chapter: true, until: at + shown });
      return at;
    }
    // A new caption replaces the one on screen.
    await this.#clearCaption(recorder);
    const overlay = await screencast.showOverlay(
      captionHtml(words),
      seconds ? { duration: seconds * 1000 } : undefined,
    );
    if (!seconds) recorder.overlay = overlay;
    recorder.captions.push({ at, text: words, chapter: false, ...(seconds ? { until: at + seconds } : {}) });
    return at;
  }

  /** Takes the caption off the recording now. */
  async #clearCaption(recorder: Recorder): Promise<void> {
    const at = (Date.now() - recorder.started) / 1000;
    for (const c of recorder.captions) if (!c.chapter && (c.until === undefined || c.until > at)) c.until = at;
    const overlay = recorder.overlay;
    recorder.overlay = null;
    await overlay?.dispose().catch(() => undefined);
  }

  /** Notes something done while recording, for its timeline. Never what was typed: it could be private. */
  note(what: string): void {
    const recorder = this.#recording;
    if (recorder && !this.#stopping) recorder.steps.push({ at: (Date.now() - recorder.started) / 1000, what });
  }

  /** Does something, and notes it, also when it doesn't work. Listed before a page it opens. */
  async step(what: string, work: () => Promise<unknown>): Promise<void> {
    this.note(what);
    const recorder = this.#recording;
    const noted = recorder?.steps.at(-1);
    try {
      await work();
    } catch (error) {
      if (noted) noted.what = `${what}: didn't work`;
      throw error;
    } finally {
      // It may have waited for the element first; what happened was at the end, unless a page has opened since.
      if (recorder && noted && recorder.steps.at(-1) === noted) noted.at = (Date.now() - recorder.started) / 1000;
    }
  }

  /** The recorded tab shows another page: the caption was about the one before. */
  #pageChanged(url: string): void {
    const recorder = this.#recording;
    const now = pageOf(url);
    if (!recorder || this.#stopping || now === recorder.pageUrl) return;
    recorder.pageUrl = now;
    this.note(`now on ${now}`);
    const overlay = recorder.overlay;
    const caption = recorder.captions.findLast((c) => !c.chapter);
    if (!overlay || !caption) return;
    const left = CAPTION_MIN_MS - (Date.now() - recorder.started - caption.at * 1000);
    setTimeout(
      () => {
        // Unless another caption has replaced it by then.
        if (recorder.overlay === overlay) void this.#clearCaption(recorder);
      },
      Math.max(0, left),
    ).unref();
  }

  /** The time limit (ms) the last recording stopped by itself at, or 0 if it didn't (asked once). */
  takeAutoStopped(): number {
    const stopped = this.#autoStopped;
    this.#autoStopped = 0;
    return stopped;
  }

  /**
   * Stops recording; the video waits for the next comment, or to be saved. The page carries on as it is. Writing the
   * video takes a moment: a second call meanwhile waits for the same one.
   */
  stopRecording(): Promise<Recording> {
    if (this.#stopping) return this.#stopping;
    if (!this.#recording) return Promise.reject(new Error("Not recording: use start_recording first."));
    this.#stopping = this.#stop().finally(() => {
      this.#stopping = null;
    });
    return this.#stopping;
  }

  async #stop(): Promise<Recording> {
    const recorder = this.#recording;
    if (!recorder) throw new Error("Not recording: use start_recording first.");
    clearTimeout(recorder.timer);
    const seconds = Math.round((Date.now() - recorder.started) / 1000);
    try {
      await recorder.overlay?.dispose().catch(() => undefined);
      await recorder.clicks?.dispose().catch(() => undefined);
      await setFlag(recorder.page, CLICKS_FLAG, false);
      await recorder.page.screencast.stop();
    } finally {
      this.#recording = null;
    }
    if ((await fileSize(recorder.path).catch(() => 0)) === 0) {
      await rm(recorder.dir, { recursive: true, force: true });
      throw new Error("The browser didn't record a video.");
    }
    for (const c of recorder.captions) if (c.until === undefined || c.until > seconds) c.until = seconds;
    this.#finished = {
      path: await compressRecording(recorder.path),
      seconds,
      poster: recorder.poster,
      ...this.#viewport,
      captions: recorder.captions,
      steps: recorder.steps,
    };
    return this.#finished;
  }

  /** Hands the finished recording to a comment (the caller deletes it when done). */
  takeRecording(): Recording | null {
    const taken = this.#finished;
    this.#finished = null;
    return taken;
  }

  async discardRecording(): Promise<void> {
    const old = this.takeRecording();
    if (old) await deleteRecording(old);
  }

  async close(): Promise<void> {
    if (this.#recording) await this.stopRecording().catch(() => undefined);
    await this.discardRecording();
    // The sign-in window's state is saved as it closes; the review tab's after, unless the window's is newer.
    const window = this.#signIn;
    await window?.close(true);
    if (!window || this.#handedOver) await this.#saveLogins().catch(() => undefined);
    this.#signIn = null;
    await this.#browser?.close();
    this.#browser = null;
    this.#context = null;
    this.#page = null;
  }

  async #newContext(o: { state?: StorageState | null }): Promise<Page> {
    this.#browser ??= await (this.#options.launch ?? launch)(this.#options.headless);
    this.#context = await this.#browser.newContext({
      viewport: this.#viewport,
      ...(o.state ? { storageState: o.state } : {}),
    });
    this.#known = knownOrigins(o.state ?? null);
    await this.#context.addInitScript({ path: this.#options.pageScript });
    this.#page = await this.#context.newPage();
    this.#watch(this.#page);
    return this.#page;
  }

  /** The review tab's cookies and storage, else the saved sign-ins. */
  async #currentState(): Promise<StorageState | null> {
    const context = this.#context;
    if (context) {
      const state = await snapshot(context, this.#known).catch(() => null);
      if (state) return state;
    }
    return this.#savedLogins();
  }

  /** Starts the review tab afresh with these sign-ins (null for none), back at `url`. Kept as they are while recording. */
  async #switchLogins(state: StorageState | null, url: string | null): Promise<void> {
    if (this.recording && state) {
      await this.#adopt(state);
      return;
    }
    await this.#saveLogins(state);
    if (!this.#page) return;
    await this.#context?.close();
    const page = await this.#newContext({ state });
    if (url && url !== "about:blank") await page.goto(url, { waitUntil: "load" }).catch(() => undefined);
  }

  async #savedLogins(): Promise<StorageState | null> {
    if (!this.#options.siteLogins) return null;
    const saved = parseJson(await readFile(this.#options.siteLogins, "utf8").catch(() => null));
    return isStorageState(saved) ? saved : null;
  }

  /**
   * Keeps the sign-ins: `state`, or the review tab's if not given; null forgets them. Only the person can read the
   * file. While a sign-in window hasn't handed its sign-in over yet, the review tab's (older) one isn't written over it.
   */
  async #saveLogins(state?: StorageState | null): Promise<void> {
    const file = this.#options.siteLogins;
    if (!file) return;
    let current = state;
    if (current === undefined) {
      if (this.#signIn && !this.#handedOver) return;
      if (!this.#context) return;
      current = await snapshot(this.#context, this.#known).catch(() => undefined);
      if (current === undefined) return;
    }
    if (current === null) {
      await rm(file, { force: true });
      return;
    }
    await mkdir(dirname(file), { recursive: true, mode: 0o700 });
    await writeFile(file, JSON.stringify(current), { mode: 0o600 });
    await chmod(file, 0o600);
  }

  /** Keeps the page's recent console errors and warnings, and failed requests, since it last loaded. */
  #watch(page: Page): void {
    const now = () => new Date().toISOString();
    const keep = <T>(list: T[], entry: T) => {
      list.push(entry);
      if (list.length > MAX_ENTRIES) list.shift();
    };
    page.on("framenavigated", (frame) => {
      if (frame !== page.mainFrame()) return;
      this.#pageChanged(frame.url());
      this.#console = [];
      this.#network = [];
    });
    page.on("console", (message) => {
      const level = message.type();
      if (level !== "error" && level !== "warning") return;
      keep(this.#console, {
        level: level === "warning" ? "warn" : level,
        message: message.text().slice(0, MAX_MESSAGE),
        at: now(),
      });
    });
    page.on("pageerror", (error) =>
      keep(this.#console, { level: "error", message: error.message.slice(0, MAX_MESSAGE), at: now() }),
    );
    page.on("response", (response) => {
      if (response.status() < 400) return;
      const timing = response.request().timing();
      keep(this.#network, {
        method: response.request().method(),
        url: response.url().slice(0, 2000),
        status: response.status(),
        ms: Math.max(0, Math.round(timing.responseEnd)),
        at: now(),
      });
    });
    page.on("requestfailed", (request) =>
      keep(this.#network, { method: request.method(), url: request.url().slice(0, 2000), status: 0, ms: 0, at: now() }),
    );
  }
}

/** The time limit asked for, in ms: 60 seconds by default, between 5 seconds and 10 minutes. */
export function recordingLimit(maxSeconds?: number): number {
  if (!maxSeconds || !Number.isFinite(maxSeconds)) return MAX_RECORDING_MS;
  return Math.round(Math.min(LONGEST_RECORDING_MS, Math.max(5_000, maxSeconds * 1000)));
}

/**
 * Where to save a recording on this computer: an absolute path (or ~/…), ending .webm (added if it has no extension).
 * Refuses to write over a file that's there.
 */
export async function savePath(to: string): Promise<string> {
  const given = to.trim();
  const expanded = given === "~" || given.startsWith("~/") ? join(homedir(), given.slice(1)) : given;
  if (!isAbsolute(expanded))
    throw new Error(`Give save_to as a full path, such as ${join(homedir(), "Videos", "walkthrough.webm")}.`);
  const ext = extname(expanded).toLowerCase();
  if (ext && ext !== ".webm") throw new Error("The video is WebM: give save_to a name ending .webm.");
  const path = ext ? expanded : `${expanded}.webm`;
  if (
    await fileSize(path).then(
      () => true,
      () => false,
    )
  )
    throw new Error(`${path} is already there: pick another name.`);
  return path;
}

/** Copies the recording to `to` (see savePath), with its captions beside it as WebVTT (.vtt), if it has any. */
export async function saveRecording(
  recording: Recording,
  to: string,
): Promise<{ video: string; captions: string | null }> {
  const video = await savePath(to);
  await mkdir(dirname(video), { recursive: true });
  await copyFile(recording.path, video, constants.COPYFILE_EXCL);
  if (recording.captions.length === 0) return { video, captions: null };
  const captions = video.replace(/\.webm$/i, ".vtt");
  await writeFile(captions, webVtt(recording.captions), { flag: "wx" }).catch(async () => {
    throw new Error(`Saved the video to ${video}, but not its captions: ${captions} is already there.`);
  });
  return { video, captions };
}

export async function deleteRecording(recording: Recording): Promise<void> {
  await rm(join(recording.path, ".."), { recursive: true, force: true }).catch(() => undefined);
}

/**
 * Playwright writes its video at a high bitrate and can't be told otherwise. If ffmpeg is installed (on PATH, or
 * PINMELD_FFMPEG), the video is re-encoded as the extension records: VP9 at 15 frames a second, at most 1080 pixels
 * tall, constant quality. A page that mostly sits still comes out about a tenth of the size, text still sharp. The
 * smaller file is kept; without ffmpeg, or if it fails, the original is. Returns the path of the video to use.
 */
export async function compressRecording(
  path: string,
  ffmpeg = process.env.PINMELD_FFMPEG || "ffmpeg",
): Promise<string> {
  const out = join(dirname(path), "compressed.webm");
  const args = ["-v", "error", "-y", "-i", path, "-an", "-r", "15", "-vf", "scale=-2:'min(1080,ih)'"];
  args.push(
    "-c:v",
    "libvpx-vp9",
    "-b:v",
    "0",
    "-crf",
    "40",
    "-row-mt",
    "1",
    "-deadline",
    "good",
    "-cpu-used",
    "4",
    out,
  );
  try {
    await new Promise<void>((resolve, reject) =>
      execFile(ffmpeg, args, { timeout: 300_000 }, (error) => (error ? reject(error) : resolve())),
    );
    if ((await fileSize(out)) >= (await fileSize(path))) throw new Error("not smaller");
    await rename(out, path);
  } catch {
    await rm(out, { force: true }).catch(() => undefined);
  }
  return path;
}

export async function fileSize(path: string): Promise<number> {
  return (await stat(path)).size;
}

/** Sets a flag the page script reads, in each frame of the page as it is now. */
async function setFlag(page: Page, flag: string, value: boolean): Promise<void> {
  for (const frame of page.frames())
    await frame
      .evaluate(
        ({ name, on }) => {
          (globalThis as Record<string, unknown>)[name] = on;
        },
        { name: flag, on: value },
      )
      .catch(() => undefined);
}

/** Resolves "cancelled" when the signal fires; never otherwise. */
function cancelled(signal?: AbortSignal): Promise<"cancelled"> {
  return new Promise((resolve) => {
    if (!signal) return;
    if (signal.aborted) resolve("cancelled");
    else signal.addEventListener("abort", () => resolve("cancelled"), { once: true });
  });
}

/** A page's address without its ?query and #hash, which change while it's the same page (and can hold secrets). */
const pageOf = (url: string): string => url.replace(/[?#].*$/, "");

/** 75000 → "1:15". */
export function clock(ms: number): string {
  const total = Math.floor(ms / 1000);
  return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, "0")}`;
}

/** Starts Playwright's Chromium, or says how to install it. */
export async function launch(headless: boolean): Promise<Browser> {
  try {
    return await chromium.launch({ headless });
  } catch (error) {
    const first = error instanceof Error ? (error.message.split("\n")[0] ?? "") : String(error);
    if (!headless && /display|XServer|headed/i.test(first)) {
      throw new Error(
        "There's no screen to show a window on here, so you can't sign in to the site from this session.",
      );
    }
    throw new Error(`Couldn't start Chromium (${first}). Install it with: ${INSTALL_BROWSER}`);
  }
}

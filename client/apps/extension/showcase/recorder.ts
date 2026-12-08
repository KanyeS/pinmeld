import { mkdir, writeFile } from "node:fs/promises";
import path from "node:path";
import type { CDPSession, Page } from "playwright-core";

/**
 * Records one page as a clip: the frames Chromium's screencast sends (sharper than Playwright's own video), each with
 * the time it was drawn, plus the captions shown along the way. assemble.ts turns the clip into video.
 */

export interface Caption {
  text: string;
  /** Seconds from the clip's start. */
  start: number;
  end?: number;
}

export interface Clip {
  name: string;
  dir: string;
  /** Each frame's file and its time in seconds from the clip's start. */
  frames: { file: string; time: number }[];
  /** Seconds from the start to the end. */
  duration: number;
  captions: Caption[];
  /** Stretches played faster in the video (a crawl, say), in seconds from the clip's start. */
  fast?: { start: number; end: number; factor: number }[];
  /** What the frame's address bar shows. */
  address: string;
}

export class Recorder {
  readonly #page: Page;
  readonly #clip: Clip;
  #session: CDPSession | null = null;
  #startedAt = 0;
  #writes: Promise<void>[] = [];

  constructor(page: Page, root: string, name: string, address: string) {
    this.#page = page;
    this.#clip = { name, dir: path.join(root, name), frames: [], duration: 0, captions: [], address };
  }

  /** Seconds since recording started. */
  now(): number {
    return (Date.now() - this.#startedAt) / 1000;
  }

  async start(): Promise<void> {
    await mkdir(this.#clip.dir, { recursive: true });
    this.#session = await this.#page.context().newCDPSession(this.#page);
    this.#startedAt = Date.now();
    this.#session.on("Page.screencastFrame", ({ data, sessionId }) => {
      const index = this.#clip.frames.length;
      const file = path.join(this.#clip.dir, `${String(index).padStart(6, "0")}.jpg`);
      this.#clip.frames.push({ file, time: this.now() });
      this.#writes.push(writeFile(file, Buffer.from(data, "base64")));
      void this.#session?.send("Page.screencastFrameAck", { sessionId }).catch(() => undefined);
    });
    await this.#session.send("Page.startScreencast", { format: "jpeg", quality: 92, everyNthFrame: 1 });
  }

  /** Shows a caption from now until the next one (or `seconds`, if given). */
  caption(text: string, seconds?: number): void {
    const last = this.#clip.captions.at(-1);
    if (last && last.end === undefined) last.end = this.now();
    const start = this.now();
    this.#clip.captions.push({ text, start, end: seconds === undefined ? undefined : start + seconds });
  }

  /** Plays what follows `factor` times faster, until normal(). */
  fast(factor: number): void {
    this.#clip.fast ??= [];
    this.#clip.fast.push({ start: this.now(), end: Number.POSITIVE_INFINITY, factor });
  }

  normal(): void {
    const last = this.#clip.fast?.at(-1);
    if (last && last.end === Number.POSITIVE_INFINITY) last.end = this.now();
  }

  /** The address bar's text from now on (for a clip that moves to another page, the last one wins). */
  address(text: string): void {
    this.#clip.address = text;
  }

  async stop(): Promise<Clip> {
    await this.#session?.send("Page.stopScreencast").catch(() => undefined);
    await this.#session?.detach().catch(() => undefined);
    await Promise.all(this.#writes);
    this.#clip.duration = this.now();
    this.normal();
    const last = this.#clip.captions.at(-1);
    if (last && last.end === undefined) last.end = this.#clip.duration;
    await writeFile(path.join(this.#clip.dir, "clip.json"), JSON.stringify(this.#clip, null, 2));
    return this.#clip;
  }
}

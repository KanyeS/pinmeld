import { mkdtemp, rm, writeFile } from "node:fs/promises";
import { homedir, tmpdir } from "node:os";
import { extname, join } from "node:path";
import type { Api } from "./api";
import type { Caption } from "./captions";
import type { Video } from "./video";

/**
 * Looking over a video for few tokens, so Claude can check a recording before people see it. Three levels, each only when
 * asked for: the timeline (text: what was done and when), a contact sheet (up to six small frames in one picture, taken
 * after each step and where the screen changed, near-duplicates left out), and one frame, or part of it, full size.
 * The frames come from video.ts. Unit-tested: test/review.test.ts.
 */

/** Something done while recording. */
export interface Step {
  /** Seconds from the start of the recording. */
  at: number;
  what: string;
}

/** What's known about a recording besides its picture. */
export interface Timeline {
  seconds: number;
  steps: Step[];
  captions: Caption[];
}

/** A frame for the sheet, and why it was picked. */
export interface Picked {
  at: number;
  why: string;
}

export interface Region {
  x: number;
  y: number;
  width: number;
  height: number;
}

/** Frames looked at, per second, besides those after steps. */
const RATE = 4;
/** The most of those in one video: each takes up to 50 ms. */
const MOST_LOOKS = 400;
/** A pixel this much lighter or darker has changed; less is compression. */
const PIXEL_CHANGED = 24;
/** Fewer changed pixels than this is the same picture. */
const SAME = 4;
/** This share of the picture changed is worth a frame by itself, without a step. */
const BIG_CHANGE = 0.03;
/** How long after a step its frame is taken, so the page has reacted. */
const REACT = 0.5;
/** Steps closer together than this share a frame. */
const TOGETHER = 0.75;
/** A frame without a step (the start, a change) isn't worth its place if a step's frame follows this soon. */
const SOON = 1;
/** The longest to wait for a change to settle (a video or animation on the page never does). */
const SETTLE = 2;
export const PER_SHEET = 6;
/** The most frames without a step: a page that never stops moving would otherwise fill sheet after sheet. */
const MOST_CHANGES = 24;

/** 83.46 → "1:23.5". */
export function stamp(seconds: number): string {
  const tenths = Math.max(0, Math.round(seconds * 10));
  const s = Math.floor(tenths / 10);
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}.${tenths % 10}`;
}

/** What happened, one line each in order: steps as they are, captions with how long they showed. */
export function timelineText(t: Timeline): string {
  const lines = [
    ...t.steps.map((s) => ({ at: s.at, line: s.what })),
    ...t.captions.map((c) => ({
      at: c.at,
      line: `${c.chapter ? "chapter" : "caption"} "${c.text}"${c.until === undefined ? "" : ` (until ${stamp(c.until)})`}`,
    })),
  ].sort((a, b) => a.at - b.at);
  return lines.map((l) => `${stamp(l.at)} ${l.line}`).join("\n") || "Nothing was done while recording.";
}

/** When to take a frame for the steps: a moment after each, with ones close together sharing the last one's. */
export function moments(t: Timeline): Picked[] {
  const all = [
    ...t.steps.map((s) => ({ at: s.at, why: s.what })),
    ...t.captions.map((c) => ({ at: c.at, why: `"${c.text}"` })),
  ].sort((a, b) => a.at - b.at);
  const result: (Picked & { last: number })[] = [];
  for (const m of all) {
    const before = result.at(-1);
    if (before && m.at - before.last < TOGETHER) {
      before.last = m.at;
      before.at = m.at + REACT;
      before.why += `; ${m.why}`;
    } else result.push({ at: m.at + REACT, why: m.why, last: m.at });
  }
  return result.map(({ at, why }) => ({ at, why }));
}

/** How many pixels differ between two small grey pictures. */
function changed(a: Uint8Array, b: Uint8Array): number {
  let n = 0;
  for (let i = 0; i < a.length; i++) if (Math.abs(a[i]! - b[i]!) > PIXEL_CHANGED) n++;
  return n;
}

/**
 * Picks the frames worth seeing from small grey pictures of it, in order: the first, one after each moment, big
 * changes once they've settled, and the last. One that looks the same as the frame before it is left out; a moment that
 * changed nothing is listed in `same`, since a click that does nothing is worth knowing about.
 */
export class FramePicker {
  readonly picked: Picked[] = [];
  readonly same: Picked[] = [];
  readonly #due: Picked[];
  #at = 0;
  #kept: Uint8Array | null = null;
  #previous: Uint8Array | null = null;
  #movingSince: number | null = null;
  #changes = 0;
  /** Whether the last frame picked was for a step. */
  #forStep = false;

  constructor(due: Picked[]) {
    this.#due = [...due];
  }

  add(picture: Uint8Array, at: number): void {
    this.#at = at;
    const { kept: before, previous } = { kept: this.#kept, previous: this.#previous };
    this.#previous = picture;
    if (!before || !previous) {
      this.#keep(picture, at, "start");
      return;
    }
    const due: string[] = [];
    while (this.#due[0] && this.#due[0].at <= at) due.push(this.#due.shift()!.why);
    const difference = changed(picture, before);
    if (due.length > 0) {
      if (difference >= SAME) this.#keep(picture, at, due.join("; "), true);
      else this.same.push({ at, why: due.join("; ") });
      return;
    }
    const big = picture.length * BIG_CHANGE;
    if (difference < big) {
      this.#movingSince = null;
      return;
    }
    this.#movingSince ??= at;
    // A step's own frame is about to be taken: it says more than this one would.
    if (this.#due[0] && this.#due[0].at - at <= REACT) return;
    if (this.#changes < MOST_CHANGES && (changed(picture, previous) < big / 4 || at - this.#movingSince >= SETTLE)) {
      this.#changes++;
      this.#keep(picture, at, "the screen changed");
    }
  }

  /** The video has ended. Moments past its end get the last picture. */
  end(): void {
    const last = this.#previous;
    if (!last || !this.#kept) return;
    const at = this.#at;
    const why = this.#due.map((d) => d.why).join("; ");
    if (changed(last, this.#kept) >= SAME) this.#keep(last, at, why || "end", why !== "");
    else if (why) this.same.push({ at, why });
  }

  #keep(picture: Uint8Array, at: number, why: string, forStep = false): void {
    const before = this.picked.at(-1);
    if (forStep && before && !this.#forStep && at - before.at <= SOON) this.picked.pop();
    this.#forStep = forStep;
    this.#kept = picture;
    this.#movingSince = null;
    this.picked.push({ at, why });
  }
}

/**
 * When to look at a video: after each moment, and all along in between, but less often in a long video so it doesn't
 * take long.
 */
export function lookTimes(seconds: number, due: Picked[]): number[] {
  const apart = Math.max(1 / RATE, seconds / MOST_LOOKS);
  const times = new Set(due.map((d) => d.at).filter((at) => at < seconds));
  for (let i = 0; i * apart < seconds; i++) times.add(i * apart);
  return [...times.add(seconds)].sort((a, b) => a - b);
}

/** Goes through the video and picks its frames. */
export async function pickFrames(video: Video, timeline: Timeline | null): Promise<FramePicker> {
  const due = timeline ? moments(timeline) : [];
  const picker = new FramePicker(due);
  for (const at of lookTimes(video.seconds, due)) picker.add(await video.look(at), at);
  picker.end();
  return picker;
}

const DOC_VIDEO = /^\/api\/docs\/[0-9a-f-]{36}\/videos\/[0-9a-f-]{36}\.(webm|mp4)$/i;

/** A video in a doc, as its text has it (`/api/docs/…`, with the server's address before it or ![[video:…]] around it). */
export function docVideoPath(video: string, serverUrl: string): string | null {
  const address = /^!?\[\[video:([^|\]]+)(?:\|[^\]]*)?\]\]$/.exec(video.trim())?.[1] ?? video.trim();
  const path = address.startsWith(`${serverUrl}/`) ? address.slice(serverUrl.length) : address;
  return DOC_VIDEO.test(path) ? path : null;
}

/** Runs `work` on the video as a file here: the file itself, or a doc's, downloaded for as long as it takes. */
export async function withVideo<T>(api: Api, video: string, work: (path: string) => Promise<T>): Promise<T> {
  const inDoc = docVideoPath(video, api.serverUrl);
  if (!inDoc) {
    if (/^(!?\[\[|https?:)/i.test(video.trim()))
      throw new Error(
        "Only files on this computer and videos kept in a Pinmeld doc can be reviewed, not other sites'.",
      );
    return work(homePath(video));
  }
  const dir = await mkdtemp(join(tmpdir(), "pinmeld-video-"));
  try {
    const path = join(dir, `video${extname(inDoc).toLowerCase()}`);
    await writeFile(path, await api.bytes(inDoc));
    return await work(path);
  } finally {
    await rm(dir, { recursive: true, force: true });
  }
}

/** ~/ for the home folder. */
export const homePath = (path: string): string =>
  path.trim().startsWith("~/") ? join(homedir(), path.trim().slice(2)) : path.trim();

import { extname } from "node:path";
import type { Page } from "playwright-core";
import { launch } from "./browser";
import type { Picked, Region } from "./review";

/**
 * Seeing a video's frames in the same Chromium that records them, so nothing else needs installing: a hidden browser of
 * its own (no sign-ins, offline) opens the file, jumps to a time and draws the frame. Tested in a real Chromium:
 * test/video.test.ts.
 */

/** The small grey pictures frames are compared by: big enough that a changed number in a page's header shows. */
const LOOK = { width: 320, height: 180 };
const CELL = { width: 640, height: 360 };
const GAP = 6;
/** The longest side of a single frame: past this, Claude's view of it is scaled down anyway. */
const FRAME_SIDE = 1280;

/** What the hidden page offers; set up by `prepare`, in the page. */
interface Player {
  seconds: number;
  look(at: number, width: number, height: number): Promise<string>;
  sheet(times: number[], cell: { width: number; height: number }, gap: number): Promise<string>;
  frame(at: number, region: Region, longest: number): Promise<string>;
}
type PlayerPage = { player: Player };

export class Video {
  readonly #page: Page;
  readonly seconds: number;

  constructor(page: Page, seconds: number) {
    this.#page = page;
    this.seconds = seconds;
  }

  /** The frame at a time, small and grey, one byte a pixel. */
  async look(at: number): Promise<Uint8Array> {
    const grey = await this.#page.evaluate(
      ({ at, width, height }) => (globalThis as unknown as PlayerPage).player.look(at, width, height),
      { at, ...LOOK },
    );
    return new Uint8Array(Buffer.from(grey, "base64"));
  }

  /** The frames in one picture (JPEG), two across, in reading order. */
  async sheet(frames: Picked[]): Promise<Buffer> {
    const jpeg = await this.#page.evaluate(
      ({ times, cell, gap }) => (globalThis as unknown as PlayerPage).player.sheet(times, cell, gap),
      { times: frames.map((f) => f.at), cell: CELL, gap: GAP },
    );
    return Buffer.from(jpeg, "base64");
  }

  /** One frame (JPEG), or the part of it in `region` (fractions of the picture, 0 to 1). */
  async frame(at: number, region: Region = { x: 0, y: 0, width: 1, height: 1 }): Promise<Buffer> {
    const { x, y, width, height } = region;
    const ok = [x, y, width, height].every((n) => Number.isFinite(n) && n >= 0 && n <= 1);
    if (!ok || width < 0.02 || height < 0.02 || x + width > 1.001 || y + height > 1.001)
      throw new Error("Give region as fractions of the picture from 0 to 1: x, y, width and height, inside it.");
    if (at < 0 || at > this.seconds)
      throw new Error(`There's no frame at that time: the video is ${this.seconds.toFixed(1)} seconds long.`);
    const jpeg = await this.#page.evaluate(
      ({ at, region, longest }) => (globalThis as unknown as PlayerPage).player.frame(at, region, longest),
      { at, region: { x, y, width, height }, longest: FRAME_SIDE },
    );
    return Buffer.from(jpeg, "base64");
  }
}

/** Opens the video for as long as `work` takes. */
export async function openVideo<T>(path: string, work: (video: Video) => Promise<T>): Promise<T> {
  if (![".webm", ".mp4"].includes(extname(path).toLowerCase()))
    throw new Error("Only .webm and .mp4 videos can be reviewed.");
  const browser = await launch(true);
  try {
    const page = await (await browser.newContext({ offline: true })).newPage();
    await page.setContent("<input type=file><video muted preload=auto></video>");
    await page.setInputFiles("input", path);
    const opened = await page.evaluate(prepare);
    if ("problem" in opened) throw new Error(`The review browser can't play this video (${opened.problem}).`);
    return await work(new Video(page, opened.seconds));
  } finally {
    await browser.close().catch(() => undefined);
  }
}

/** Runs in the hidden page: loads the chosen file and sets up `player`. Uses nothing from outside itself. */
async function prepare(): Promise<{ seconds: number } | { problem: string }> {
  const video = document.querySelector("video")!;
  const file = document.querySelector("input")!.files![0]!;

  const until = (event: string, start: () => void) =>
    new Promise<void>((resolve, reject) => {
      const timer = setTimeout(() => finish(new Error("it stopped responding")), 20_000);
      const onEvent = () => finish();
      const onError = () => finish(new Error(video.error?.message || "unknown format"));
      const finish = (error?: Error) => {
        clearTimeout(timer);
        video.removeEventListener(event, onEvent);
        video.removeEventListener("error", onError);
        if (error) reject(error);
        else resolve();
      };
      video.addEventListener(event, onEvent);
      video.addEventListener("error", onError);
      start();
    });
  const seek = (to: number) =>
    until("seeked", () => {
      video.currentTime = to;
    });

  try {
    await until("loadeddata", () => {
      video.src = URL.createObjectURL(file);
    });
    // A recording cut off before it was finished doesn't say how long it is: its end does.
    if (!Number.isFinite(video.duration)) await seek(1e6);
  } catch (error) {
    return { problem: (error as Error).message };
  }
  if (!video.videoWidth) return { problem: "there's no picture in it" };
  const seconds = Number.isFinite(video.duration) ? video.duration : video.currentTime;

  const canvas = (width: number, height: number) => {
    const element = document.createElement("canvas");
    element.width = width;
    element.height = height;
    const context = element.getContext("2d", { willReadFrequently: true })!;
    context.imageSmoothingQuality = "high";
    return { element, context };
  };
  const jpeg = (element: HTMLCanvasElement) => element.toDataURL("image/jpeg", 0.85).split(",")[1]!;
  let small: ReturnType<typeof canvas> | null = null;

  (globalThis as unknown as PlayerPage).player = {
    seconds,
    async look(at, width, height) {
      await seek(Math.min(at, seconds));
      small ??= canvas(width, height);
      small.context.drawImage(video, 0, 0, width, height);
      const { data } = small.context.getImageData(0, 0, width, height);
      let grey = "";
      for (let i = 0; i < data.length; i += 4)
        grey += String.fromCharCode(Math.round(0.299 * data[i]! + 0.587 * data[i + 1]! + 0.114 * data[i + 2]!));
      return btoa(grey);
    },
    async sheet(times, cell, gap) {
      const across = Math.min(2, times.length);
      const down = Math.ceil(times.length / across);
      const { element, context } = canvas(across * (cell.width + gap) - gap, down * (cell.height + gap) - gap);
      context.fillRect(0, 0, element.width, element.height);
      const scale = Math.min(cell.width / video.videoWidth, cell.height / video.videoHeight);
      const [width, height] = [video.videoWidth * scale, video.videoHeight * scale];
      for (const [i, at] of times.entries()) {
        await seek(Math.min(at, seconds));
        const x = (i % across) * (cell.width + gap) + (cell.width - width) / 2;
        const y = Math.floor(i / across) * (cell.height + gap) + (cell.height - height) / 2;
        context.drawImage(video, x, y, width, height);
      }
      return jpeg(element);
    },
    async frame(at, region, longest) {
      await seek(at);
      const [width, height] = [region.width * video.videoWidth, region.height * video.videoHeight];
      const scale = Math.min(1, longest / Math.max(width, height));
      const { element, context } = canvas(Math.round(width * scale), Math.round(height * scale));
      const [x, y] = [region.x * video.videoWidth, region.y * video.videoHeight];
      context.drawImage(video, x, y, width, height, 0, 0, element.width, element.height);
      return jpeg(element);
    },
  };
  return { seconds };
}

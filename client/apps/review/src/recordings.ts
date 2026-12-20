import { execFile } from "node:child_process";
import { constants } from "node:fs";
import { copyFile, mkdir, rename, rm, stat, writeFile } from "node:fs/promises";
import { homedir } from "node:os";
import { dirname, extname, isAbsolute, join } from "node:path";
import { type Caption, webVtt } from "./captions";
import type { Step } from "./review";

/** Recordings once they're made: how long one may be, and making its file smaller, saving and deleting it. */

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

/** Recordings stop by themselves after this long unless asked for longer, like the extension's. */
export const MAX_RECORDING_MS = 60_000;

/** The longest recording that can be asked for. */
export const LONGEST_RECORDING_MS = 10 * 60_000;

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

/** Resolves "cancelled" when the signal fires; never otherwise. */
export function cancelled(signal?: AbortSignal): Promise<"cancelled"> {
  return new Promise((resolve) => {
    if (!signal) return;
    if (signal.aborted) resolve("cancelled");
    else signal.addEventListener("abort", () => resolve("cancelled"), { once: true });
  });
}

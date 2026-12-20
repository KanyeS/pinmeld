import { readFile } from "node:fs/promises";
import { extname } from "node:path";
import { asObject, asString } from "@pinmeld/json";
import type { Api } from "./api";
import { fileSize } from "./recordings";
import { homePath } from "./review";

/** Adding a video to a doc: uploaded to the doc, then embedded in its text. Unit-tested: test/docVideo.test.ts. */

const TYPES: Record<string, string> = { ".webm": "video/webm", ".mp4": "video/mp4" };
/** As the server allows (it checks too). */
const MAX_BYTES = 100 * 1024 * 1024;

/** Uploads the video. Returns what to put in the doc's text to play it there. */
export async function addVideoToDoc(api: Api, docId: string, file: string, title?: string): Promise<string> {
  const path = homePath(file);
  const type = TYPES[extname(path).toLowerCase()];
  if (!type) throw new Error("Docs take .webm and .mp4 videos. Convert others first, for example with ffmpeg.");
  if ((await fileSize(path)) > MAX_BYTES) throw new Error("It's over 100 MB: record a shorter one, or compress it.");
  const answer = await api.post(`/api/docs/${encodeURIComponent(docId)}/videos`, await readFile(path), type);
  const url = asString(asObject(answer).url);
  if (!url) throw new Error("Pinmeld's answer didn't say where the video is.");
  const name = title?.replace(/[[\]|\n]/g, " ").trim();
  return `![[video:${url}${name ? `|${name}` : ""}]]`;
}

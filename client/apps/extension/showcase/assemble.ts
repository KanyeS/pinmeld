import { execFile } from "node:child_process";
import { readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { promisify } from "node:util";
import { chromium, type Page } from "playwright-core";
import type { Clip } from "./recorder.ts";

/**
 * Turns the recorded clips into the finished video: each clip in a browser window on a backdrop with its captions, a
 * title card first and an end card last, joined with crossfades. The backdrop, window, captions and cards are drawn as
 * HTML and screenshotted, so they use Pinmeld's own font and colours; ffmpeg does the rest.
 */

const run = promisify(execFile);
const W = 1920;
const H = 1080;
const FPS = 30;
/** Where the page sits in the window: below a 50px toolbar, 16:9 like the 1280×720 viewport. */
const WINDOW = { x: 120, y: 42, width: 1680, toolbar: 50 };
const CONTENT = { x: WINDOW.x, y: WINDOW.y + WINDOW.toolbar, width: WINDOW.width, height: (WINDOW.width * 9) / 16 };
const FADE = 0.5;

const FONT = path.resolve(
  import.meta.dirname,
  "../node_modules/@fontsource-variable/outfit/files/outfit-latin-wght-normal.woff2",
);
const ICON = path.resolve(import.meta.dirname, "../public/icons/icon.svg");

const FONT_DATA = (await readFile(FONT)).toString("base64");
const BASE_CSS = `
  @font-face { font-family: Outfit; src: url("data:font/woff2;base64,${FONT_DATA}") format("woff2"); font-weight: 100 900; }
  * { box-sizing: border-box; margin: 0; }
  html, body { background: transparent; font-family: Outfit, sans-serif; color: #fff; }
`;
const BACKDROP =
  "radial-gradient(1200px 700px at 20% 10%, #3b1d8f 0%, transparent 60%), radial-gradient(1000px 700px at 90% 100%, #5b21b6 0%, transparent 55%), #0d0a1a";

async function shoot(
  page: Page,
  html: string,
  file: string,
  size: { width: number; height: number },
  transparent = false,
) {
  await page.setViewportSize(size);
  await page.setContent(`<!doctype html><style>${BASE_CSS}</style>${html}`);
  await page.evaluate(() => document.fonts.ready);
  await page.screenshot({ path: file, omitBackground: transparent });
}

/** The backdrop with an empty browser window whose address bar shows `address`. */
function windowHtml(address: string, icon: string): string {
  return `
  <div style="position:fixed;inset:0;background:${BACKDROP}"></div>
  <div style="position:fixed;left:${WINDOW.x}px;top:${WINDOW.y}px;width:${WINDOW.width}px;height:${WINDOW.toolbar + CONTENT.height}px;
       border-radius:14px;background:#1c1a22;box-shadow:0 30px 80px rgb(0 0 0/.55),0 0 0 1px rgb(255 255 255/.08)"></div>
  <div style="position:fixed;left:${WINDOW.x}px;top:${WINDOW.y}px;width:${WINDOW.width}px;height:${WINDOW.toolbar}px;
       display:flex;align-items:center;gap:14px;padding:0 18px">
    <div style="display:flex;gap:8px">${["#ff5f57", "#febc2e", "#28c840"].map((c) => `<span style="width:13px;height:13px;border-radius:50%;background:${c}"></span>`).join("")}</div>
    <div style="margin-left:18px;flex:1;height:32px;border-radius:16px;background:#2a2733;display:flex;align-items:center;gap:10px;padding:0 16px;color:#d6d3de;font-size:16px;letter-spacing:.2px">
      <svg width="13" height="15" viewBox="0 0 24 24" fill="none" stroke="#a7a3b3" stroke-width="2.4"><rect x="4" y="11" width="16" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/></svg>
      ${address}
    </div>
    <img src="data:image/svg+xml;base64,${icon}" style="width:26px;height:26px;border-radius:6px;padding:3px;background:rgb(124 58 237/.25)">
  </div>`;
}

/** White where the page shows (its bottom corners rounded like the window's), black elsewhere. */
const MASK_HTML = `<div style="position:fixed;inset:0;background:#000"></div>
  <div style="position:fixed;inset:0;background:#fff;border-radius:0 0 14px 14px"></div>`;

function captionHtml(text: string): string {
  return `<div id="c" style="display:inline-flex;align-items:center;gap:14px;padding:16px 30px;border-radius:999px;
      background:rgb(17 12 32/.92);border:1px solid rgb(167 139 250/.4);
      font-size:34px;font-weight:600;letter-spacing:-.2px;white-space:nowrap">
      <span style="width:12px;height:12px;border-radius:50%;background:#8b5cf6;box-shadow:0 0 0 5px rgb(139 92 246/.25)"></span>${text}</div>`;
}

function cardHtml(icon: string, title: string, subtitle: string, footer = ""): string {
  return `<div style="position:fixed;inset:0;background:${BACKDROP};display:flex;flex-direction:column;align-items:center;justify-content:center;gap:26px;text-align:center">
    <div style="display:flex;align-items:center;gap:22px">
      <img src="data:image/svg+xml;base64,${icon}" style="width:96px;height:96px">
      <span style="font-size:96px;font-weight:700;letter-spacing:-2px">Pinmeld</span>
    </div>
    <div style="font-size:46px;font-weight:600;letter-spacing:-.5px;max-width:1300px">${title}</div>
    <div style="font-size:30px;color:#c4b5fd">${subtitle}</div>
    ${footer ? `<div style="margin-top:30px;font-size:26px;color:#a7a3b3">${footer}</div>` : ""}
  </div>`;
}

/** What Pinmeld connects to, listed rather than shown (README.md, "Issue trackers" and "Notifications"). */
const INTEGRATIONS: { title: string; note: string; items: string[] }[] = [
  {
    title: "Issue trackers",
    note: "Turn comments into issues, link existing ones, sync kanbans",
    items: ["GitHub", "GitLab", "Jira Cloud", "Linear", "Azure DevOps", "Codeberg · Forgejo · Gitea"],
  },
  {
    title: "Notifications",
    note: "The events you choose, where your team already is",
    items: ["Email", "Slack", "Webhooks", "Teams · Discord"],
  },
  {
    title: "AI assistants",
    note: "Read, reply to and resolve comments over MCP",
    items: ["Claude Code", "VS Code", "Cursor"],
  },
  {
    title: "Sign-in",
    note: "No passwords stored: your own provider",
    items: ["Google", "Okta", "Entra ID", "JumpCloud", "Any OpenID Connect"],
  },
];

function integrationsHtml(): string {
  const groups = INTEGRATIONS.map(
    (
      g,
    ) => `<div style="background:rgb(255 255 255/.05);border:1px solid rgb(167 139 250/.25);border-radius:22px;padding:30px 34px">
      <div style="font-size:34px;font-weight:700;letter-spacing:-.3px">${g.title}</div>
      <div style="font-size:21px;color:#a7a3b3;margin:6px 0 20px">${g.note}</div>
      <div style="display:flex;flex-wrap:wrap;gap:10px">${g.items
        .map(
          (i) =>
            `<span style="padding:8px 16px;border-radius:999px;background:rgb(139 92 246/.18);color:#ede9fe;font-size:22px;font-weight:500">${i}</span>`,
        )
        .join("")}</div></div>`,
  ).join("");
  return `<div style="position:fixed;inset:0;background:${BACKDROP};display:flex;flex-direction:column;justify-content:center;padding:0 150px;gap:40px">
    <div style="font-size:56px;font-weight:700;letter-spacing:-1px">Works with the tools you already use</div>
    <div style="display:grid;grid-template-columns:1fr 1fr;gap:26px">${groups}</div></div>`;
}

/** An ffconcat list that shows each frame until the next one, so the clip keeps the timing it was recorded with. */
function frameList(clip: Clip, timeOf: (t: number) => number): string {
  const lines = ["ffconcat version 1.0"];
  clip.frames.forEach((frame, i) => {
    const next = clip.frames[i + 1]?.time ?? clip.duration;
    const duration = Math.max(0.001, timeOf(next) - timeOf(frame.time));
    lines.push(`file '${frame.file}'`, `duration ${duration.toFixed(4)}`);
  });
  const last = clip.frames.at(-1);
  if (last) lines.push(`file '${last.file}'`);
  return lines.join("\n");
}

/** Maps recorded time to video time, for clips with sped-up stretches. */
function timeMap(clip: Clip): (t: number) => number {
  const fast = [...(clip.fast ?? [])].sort((a, b) => a.start - b.start);
  return (t) => {
    let shift = 0;
    for (const f of fast) {
      if (t <= f.start) break;
      const inside = Math.min(t, f.end) - f.start;
      shift += inside - inside / f.factor;
    }
    return t - shift;
  };
}

async function ffmpeg(args: string[]): Promise<void> {
  try {
    await run("ffmpeg", ["-hide_banner", "-loglevel", "error", "-y", ...args], { maxBuffer: 64 * 1024 * 1024 });
  } catch (error) {
    throw new Error(`ffmpeg failed: ${(error as { stderr?: string }).stderr ?? error}`);
  }
}

async function renderClip(page: Page, clip: Clip, icon: string, out: string): Promise<number> {
  const dir = clip.dir;
  const timeOf = timeMap(clip);
  const duration = timeOf(clip.duration);
  await shoot(page, windowHtml(clip.address, icon), path.join(dir, "window.png"), { width: W, height: H });
  await shoot(page, MASK_HTML, path.join(dir, "mask.png"), {
    width: CONTENT.width,
    height: Math.round(CONTENT.height),
  });
  await writeFile(path.join(dir, "frames.ffconcat"), frameList(clip, timeOf));

  const inputs = ["-loop", "1", "-t", String(duration), "-i", path.join(dir, "window.png")];
  inputs.push("-f", "concat", "-safe", "0", "-i", path.join(dir, "frames.ffconcat"));
  inputs.push("-loop", "1", "-t", String(duration), "-i", path.join(dir, "mask.png"));
  const filters = [
    `[1:v]fps=${FPS},scale=${CONTENT.width}:${Math.round(CONTENT.height)}:flags=lanczos,format=rgba[page]`,
    `[2:v]format=gray[mask]`,
    `[page][mask]alphamerge[framed]`,
    `[0:v][framed]overlay=${CONTENT.x}:${CONTENT.y}:shortest=1[v0]`,
  ];
  let last = "v0";
  for (const [i, caption] of clip.captions.entries()) {
    const file = path.join(dir, `caption-${i}.png`);
    await page.setViewportSize({ width: W, height: 200 });
    await page.setContent(`<!doctype html><style>${BASE_CSS}</style>${captionHtml(caption.text)}`);
    await page.evaluate(() => document.fonts.ready);
    await page.locator("#c").screenshot({ path: file, omitBackground: true });
    const start = timeOf(caption.start);
    const end = Math.min(duration, timeOf(caption.end ?? clip.duration));
    const input = 3 + i;
    inputs.push("-loop", "1", "-t", String(duration), "-i", file);
    filters.push(
      `[${input}:v]format=rgba,fade=in:st=${start.toFixed(3)}:d=0.3:alpha=1,fade=out:st=${Math.max(start, end - 0.3).toFixed(3)}:d=0.3:alpha=1[cap${i}]`,
      `[${last}][cap${i}]overlay=x=(W-w)/2:y=H-h-64[v${i + 1}]`,
    );
    last = `v${i + 1}`;
  }
  await ffmpeg([
    ...inputs,
    "-filter_complex",
    filters.join(";"),
    "-map",
    `[${last}]`,
    "-r",
    String(FPS),
    "-c:v",
    "libx264",
    "-preset",
    "medium",
    "-crf",
    "16",
    "-pix_fmt",
    "yuv420p",
    "-t",
    String(duration),
    out,
  ]);
  return duration;
}

async function renderCard(page: Page, html: string, seconds: number, file: string): Promise<number> {
  const png = file.replace(/\.mp4$/, ".png");
  await shoot(page, html, png, { width: W, height: H });
  await ffmpeg([
    "-loop",
    "1",
    "-t",
    String(seconds),
    "-i",
    png,
    "-vf",
    `fps=${FPS},format=yuv420p`,
    "-c:v",
    "libx264",
    "-crf",
    "16",
    "-pix_fmt",
    "yuv420p",
    file,
  ]);
  return seconds;
}

export async function assemble(clips: Clip[], workDir: string, output: string): Promise<void> {
  const browser = await chromium.launch({ channel: "chromium" });
  const page = await browser.newPage({ deviceScaleFactor: 1 });
  const icon = (await readFile(ICON)).toString("base64");
  const parts: { file: string; seconds: number }[] = [];
  try {
    const title = path.join(workDir, "part-title.mp4");
    parts.push({
      file: title,
      seconds: await renderCard(
        page,
        cardHtml(
          icon,
          "Feedback that lands on the page itself",
          "Comments, docs, boards and kanbans, together with the site they're about",
        ),
        3.2,
        title,
      ),
    });
    for (const clip of clips) {
      const file = path.join(workDir, `part-${clip.name}.mp4`);
      parts.push({ file, seconds: await renderClip(page, clip, icon, file) });
    }
    const integrations = path.join(workDir, "part-integrations.mp4");
    parts.push({ file: integrations, seconds: await renderCard(page, integrationsHtml(), 6, integrations) });
    const end = path.join(workDir, "part-end.mp4");
    parts.push({
      file: end,
      seconds: await renderCard(
        page,
        cardHtml(icon, "Try it yourself", "demo.pinmeld.online", "Chrome and Firefox · self-hosted · open source"),
        4,
        end,
      ),
    });
  } finally {
    await browser.close();
  }

  // Crossfade each part into the next.
  const inputs = parts.flatMap((p) => ["-i", p.file]);
  const filters: string[] = [];
  let last = "0:v";
  let offset = 0;
  for (let i = 1; i < parts.length; i++) {
    offset += parts[i - 1]!.seconds - FADE;
    const out = i === parts.length - 1 ? "out" : `x${i}`;
    filters.push(`[${last}][${i}:v]xfade=transition=fade:duration=${FADE}:offset=${offset.toFixed(3)}[${out}]`);
    last = out;
  }
  await ffmpeg([
    ...inputs,
    "-filter_complex",
    filters.join(";"),
    "-map",
    "[out]",
    "-c:v",
    "libx264",
    "-preset",
    "slow",
    "-crf",
    "18",
    "-pix_fmt",
    "yuv420p",
    "-movflags",
    "+faststart",
    output,
  ]);
}

/**
 * Lays a music track under a finished video: trimmed to its length, levelled to a background loudness (-18 LUFS),
 * faded in briefly and out over the last 2.5 seconds. The video stream is copied as it is.
 */
export async function addMusic(video: string, music: string, output: string): Promise<void> {
  const { stdout } = await run("ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", video]);
  const seconds = Number.parseFloat(stdout);
  const fadeOut = Math.max(0, seconds - 2.5);
  await ffmpeg([
    "-i",
    video,
    "-i",
    music,
    "-filter_complex",
    `[1:a]atrim=0:${seconds.toFixed(3)},loudnorm=I=-18:TP=-1.5:LRA=11,afade=t=in:d=0.4,afade=t=out:st=${fadeOut.toFixed(3)}:d=2.5[a]`,
    "-map",
    "0:v",
    "-map",
    "[a]",
    "-c:v",
    "copy",
    "-c:a",
    "aac",
    "-b:a",
    "192k",
    "-ar",
    "48000",
    "-shortest",
    "-movflags",
    "+faststart",
    output,
  ]);
}

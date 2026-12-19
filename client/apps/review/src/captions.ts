/**
 * Captions and chapter titles in recordings: drawn into the video as it's recorded (Playwright's screencast overlays),
 * and kept with their times so a saved video gets a WebVTT file beside it. Unit-tested: test/captions.test.ts.
 */

export interface Caption {
  /** Seconds from the start of the recording. */
  at: number;
  /** Until when, once known. */
  until?: number;
  text: string;
  /** A chapter title (centred, briefly) rather than a caption along the bottom. */
  chapter: boolean;
}

const escapeHtml = (text: string) =>
  text.replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c] ?? c);

/** Text for a WebVTT cue, where &, < and > mean something: escaped, "-->" can't be taken for a cue's times. */
const escapeCue = (text: string) => text.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;");

/** A caption bar along the bottom of the page, as the video shows it. */
export function captionHtml(text: string): string {
  return `<div style="position:fixed;left:50%;bottom:32px;transform:translateX(-50%);max-width:80%;padding:10px 18px;border-radius:8px;background:rgba(17,24,39,.85);color:#fff;font:600 22px/1.35 system-ui,sans-serif;text-align:center;white-space:pre-wrap;pointer-events:none">${escapeHtml(text)}</div>`;
}

/** 83.5 → "00:01:23.500". */
export function vttTime(seconds: number): string {
  const ms = Math.max(0, Math.round(seconds * 1000));
  const h = Math.floor(ms / 3_600_000);
  const m = Math.floor((ms % 3_600_000) / 60_000);
  const s = Math.floor((ms % 60_000) / 1000);
  const pad = (n: number, width = 2) => String(n).padStart(width, "0");
  return `${pad(h)}:${pad(m)}:${pad(s)}.${pad(ms % 1000, 3)}`;
}

/** The captions as WebVTT, in time order; chapters marked "Chapter:". */
export function webVtt(captions: Caption[]): string {
  const cues = [...captions]
    .sort((a, b) => a.at - b.at)
    .map((c) => {
      const until = Math.max(c.until ?? c.at + 2, c.at + 0.5);
      // A blank line would end the cue.
      const text = escapeCue(c.chapter ? `Chapter: ${c.text}` : c.text).replace(/\n\s*\n/g, "\n");
      return `${vttTime(c.at)} --> ${vttTime(until)}\n${text}`;
    });
  return `WEBVTT\n\n${cues.join("\n\n")}\n`;
}

/** The chapters, one per line: "0:12 Settings page". */
export function chapterList(captions: Caption[]): string[] {
  return captions
    .filter((c) => c.chapter)
    .map((c) => `${Math.floor(c.at / 60)}:${String(Math.floor(c.at % 60)).padStart(2, "0")} ${c.text}`);
}

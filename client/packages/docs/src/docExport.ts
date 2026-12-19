/**
 * Docs as files to take elsewhere: Markdown any tool reads (diagrams stay as ```mermaid, which GitHub, GitLab, Notion and
 * Obsidian draw), one self-contained HTML page (diagrams as SVG, maths as MathML, styles inside), the same page printed
 * to PDF, and a .zip of Markdown with a PNG for each diagram (for tools that can't draw mermaid).
 *
 * Exports are always in the light theme, whatever the reader's, and Pinmeld's own syntax is made portable first:
 * [[links]] become ordinary links into the app, <@mentions> become @names, comment and task links become links.
 */

import { diagramPng } from "./diagramExport";
import { lightTokens, renderDiagram } from "./diagrams";
import { codeRanges, figmaUrl, LINK_PATTERN, parseLink, type WikiLink } from "./docMarkdown";
/// <reference types="vite/client" />
import exportPageCss from "./export.css?raw";
import { hostPrinter, publicOrigin } from "./host";
import { PICTURE_URL } from "./pictures";
import { renderMarkdown } from "./reading";
import readingCss from "./reading.css?raw";
import { videoName } from "./videoLinks";

/** What links and mentions in a doc point to, for the export. URLs are absolute, so they work outside the app. */
export interface ExportContext {
  /** A linked doc's title and address, or null if it doesn't exist (the link becomes plain text). */
  doc(link: WikiLink): { title: string; url: string } | null;
  /** A linked page comment: what to call it, and its address. */
  comment(id: string): { label: string; url: string };
  /** A linked task: its title (if known) and address; null if it can't be found (the key stays as text). */
  task(key: string): { title?: string; url: string } | null;
  /** A mentioned person's name. */
  person(id: string): string | undefined;
  /** A chart (![[metric:…]] or ![[snapshot:…]]) as Markdown, looked up beforehand; null to leave its name. */
  chart?(link: WikiLink): string | null;
}

const MENTION = /<@([0-9a-fA-F-]{36})>/g;

/** Text for inside a Markdown link's [brackets]. */
const linkText = (text: string) => text.replace(/([[\]\\])/g, "\\$1");
const linkUrl = (url: string) => url.replace(/[()\s]/g, (c) => encodeURIComponent(c));

/** A Figma frame, a feed or a video: a link to it, said to be one when it was shown in the doc. Null for any other link. */
function outsideLink(link: WikiLink): string | null {
  if (link.figma) {
    const url = figmaUrl(link.figma);
    return `${link.embed ? "Figma frame: " : ""}[${linkText(link.alias ?? "Figma frame")}](${linkUrl(url)})`;
  }
  if (link.feed) {
    return `${link.embed ? "Feed: " : ""}[${linkText(link.alias ?? link.feed.url)}](${linkUrl(link.feed.url)})`;
  }
  if (link.video) {
    // A doc's own by its full address, for whoever can read the doc.
    const url = link.video.own ? publicOrigin() + link.video.url : link.video.url;
    return `${link.embed ? "Video: " : ""}[${linkText(link.alias ?? videoName(link.video))}](${linkUrl(url)})`;
  }
  return null;
}

/** One [[link]] as portable Markdown: a link if what it points to is known, else its text. */
function portableLink(link: WikiLink, context: ExportContext): string {
  if (link.countdown) {
    return linkText(link.alias ? `${link.alias}: ${link.countdown.shown}` : `Countdown to ${link.countdown.shown}`);
  }
  if (link.metric || link.snapshotId) {
    const chart = context.chart?.(link);
    // A block of its own, so its table is a table even when the link sat inside a line.
    return chart ? `\n\n${chart}\n\n` : linkText(link.alias ?? link.metric ?? "Chart");
  }
  if (link.schemaRef) {
    const ref = link.schemaRef;
    return linkText(link.alias ?? (ref.table ? `${ref.source} ${ref.table}` : ref.source));
  }
  if (link.commentId) {
    const comment = context.comment(link.commentId);
    return `[${linkText(link.alias ?? comment.label)}](${linkUrl(comment.url)})`;
  }
  const outside = outsideLink(link);
  if (outside) return outside;
  if (link.taskKey) {
    const task = context.task(link.taskKey);
    const shown = link.alias ?? (task?.title ? `${link.taskKey}: ${task.title}` : link.taskKey);
    return task ? `[${linkText(shown)}](${linkUrl(task.url)})` : shown;
  }
  const doc = context.doc(link);
  const title = doc?.title ?? link.target!;
  const shown = link.alias ?? (link.heading ? `${title} › ${link.heading}` : title);
  return doc ? `[${linkText(shown)}](${linkUrl(doc.url)})` : shown;
}

/**
 * The doc's Markdown with Pinmeld's own syntax made portable: [[Doc]] → [Doc](url), [[comment:id]] → [label](url),
 * [[task:WEB-12]] → [WEB-12: title](url), <@id> → @Name. Code (fenced and inline) is left exactly as it is.
 */
export function portableMarkdown(text: string, context: ExportContext): string {
  const code = codeRanges(text);
  const inCode = (at: number) => code.some(([a, b]) => at >= a && at < b);
  const changes: { from: number; to: number; text: string }[] = [];

  for (const m of text.matchAll(new RegExp(LINK_PATTERN.source, "g"))) {
    if (inCode(m.index)) continue;
    const from = m.index;
    const to = from + m[0].length;
    const link = parseLink(m[2] ?? "", Boolean(m[1]), from, to);
    if (!link) continue;
    changes.push({ from, to, text: portableLink(link, context) });
  }
  for (const m of text.matchAll(MENTION)) {
    if (inCode(m.index)) continue;
    const name = context.person(m[1]!.toLowerCase()) ?? "someone";
    changes.push({ from: m.index, to: m.index + m[0].length, text: `@${name}` });
  }
  // The doc's pictures by their full address, so they work from outside the app (for whoever can read the doc).
  for (const m of text.matchAll(new RegExp(`\\]\\((${PICTURE_URL.source})`, "gi"))) {
    if (inCode(m.index)) continue;
    changes.push({ from: m.index, to: m.index + m[0].length, text: `](${publicOrigin()}${m[1]}` });
  }

  let out = "";
  let at = 0;
  for (const change of changes.sort((a, b) => a.from - b.from)) {
    if (change.from < at) continue;
    out += text.slice(at, change.from) + change.text;
    at = change.to;
  }
  return out + text.slice(at);
}

/** The doc as a Markdown file: its title as a heading, then its portable text. */
export function docMarkdownFile(title: string, text: string, context: ExportContext): string {
  const body = portableMarkdown(text, context).replace(/^\s+/, "");
  return `# ${title}\n\n${body}${body.endsWith("\n") ? "" : "\n"}`;
}

/** A name for the file: the title without characters file systems refuse. */
export function exportFileName(title: string, extension: string): string {
  const base =
    title
      .replace(/[\\/:*?"<>|#^[\]]+/g, " ")
      .replace(/\s+/g, " ")
      .trim() || "Doc";
  return `${base.slice(0, 120)}.${extension}`;
}

/* ------------------------------------------------------------------ mermaid blocks in Markdown */

const FENCE_OPEN = /^ {0,3}(`{3,}|~{3,})\s*mermaid\s*$/i;

/** The ```mermaid blocks in Markdown: where each is (lines from…to, inclusive) and its text. */
export function mermaidBlocks(markdown: string): { first: number; last: number; source: string }[] {
  const lines = markdown.split("\n");
  const blocks: { first: number; last: number; source: string }[] = [];
  let open: { fence: string; line: number } | null = null;
  let other: string | null = null;
  lines.forEach((line, i) => {
    const close = /^ {0,3}(`{3,}|~{3,})\s*$/.exec(line);
    if (open) {
      if (close && close[1]![0] === open.fence[0] && close[1]!.length >= open.fence.length) {
        blocks.push({ first: open.line, last: i, source: `${lines.slice(open.line + 1, i).join("\n")}\n` });
        open = null;
      }
      return;
    }
    if (other) {
      if (close && close[1]![0] === other[0] && close[1]!.length >= other.length) other = null;
      return;
    }
    const m = FENCE_OPEN.exec(line);
    if (m) open = { fence: m[1]!, line: i };
    else other = /^ {0,3}(`{3,}|~{3,})/.exec(line)?.[1] ?? null;
  });
  return blocks;
}

/* ------------------------------------------------------------------ HTML */

export const escapeHtml = (s: string) =>
  s.replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]!);

/** The page's styles: the light theme's colours, the reading view's styles, and the page around them (export.css). */
function exportCss(): string {
  const tokens = Object.entries(lightTokens())
    .map(([name, value]) => `${name}:${value};`)
    .join("");
  return `:root{${tokens}}\n${readingCss}\n${exportPageCss}`;
}

/**
 * Portable Markdown as finished HTML for a file, in the light theme: diagrams as inline SVG, maths as MathML (no fonts
 * needed), code coloured, checkboxes read-only. Returns the reading view's element, ready to put in a page.
 */
export async function renderForExport(portable: string): Promise<HTMLElement> {
  const root = document.createElement("div");
  root.className = "doc-reading";
  // Everything app-only is already plain Markdown; guest mode shows anything left (#tags) as text.
  root.innerHTML = renderMarkdown(portable, {
    doc: () => null,
    guest: true,
    tickable: false,
    noSources: "Pinmeld data (docs, tasks, boards) isn't included in exports.",
  });

  for (const el of root.querySelectorAll<HTMLElement>(".mermaid-diagram[data-source]")) {
    const source = el.dataset.source ?? "";
    try {
      const figure = document.createElement("figure");
      figure.className = "doc-export-diagram";
      figure.innerHTML = await renderDiagram(source, { exportable: true, theme: "light" });
      el.replaceWith(figure);
    } catch {
      // Left as its text, as in the app.
      el.removeAttribute("data-source");
    }
  }

  const maths = root.querySelectorAll<HTMLElement>(".math[data-tex]");
  if (maths.length > 0) {
    const { default: katex } = await import("katex");
    for (const el of maths) {
      el.innerHTML = katex.renderToString(el.dataset.tex ?? "", {
        displayMode: el.classList.contains("math-block"),
        output: "mathml",
        throwOnError: false,
        trust: false,
        strict: "ignore",
      });
      el.removeAttribute("data-tex");
    }
  }

  const code = root.querySelectorAll<HTMLElement>("pre code[class*='language-']");
  if (code.length > 0) {
    const { default: hljs } = await import("highlight.js/lib/common");
    for (const el of code) {
      const language = /language-([\w+#-]+)/.exec(el.className)?.[1];
      if (language && hljs.getLanguage(language)) hljs.highlightElement(el);
    }
  }
  for (const box of root.querySelectorAll("input[type=checkbox]")) box.setAttribute("disabled", "");

  // The doc's pictures go in the file itself: it's opened away from the app, and by people who can't read the doc.
  await Promise.all(
    [...root.querySelectorAll<HTMLImageElement>("img")]
      .filter((img) => PICTURE_URL.test(img.getAttribute("src") ?? ""))
      .map(async (img) => {
        try {
          const response = await fetch(img.getAttribute("src")!, { credentials: "include" });
          if (!response.ok) return;
          const blob = await response.blob();
          img.src = await new Promise<string>((resolve, reject) => {
            const reader = new FileReader();
            reader.onload = () => resolve(String(reader.result));
            reader.onerror = () => reject(reader.error);
            reader.readAsDataURL(blob);
          });
        } catch {
          // left as its address
        }
      }),
  );
  return root;
}

/**
 * A self-contained HTML page around `body` (already-escaped HTML): the title, the light theme and the reading view's
 * styles (plus `css`, a stylesheet's text), and a footer saying when it was exported. `wide` drops the reading width (for
 * a kanban's columns) and prints landscape.
 */
export function exportPage(title: string, body: string, { css = "", wide = false } = {}): string {
  const exported = new Date().toLocaleDateString(undefined, { year: "numeric", month: "long", day: "numeric" });
  return `<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="generator" content="Pinmeld">
<title>${escapeHtml(title)}</title>
<style>${exportCss()}\n${css}</style>
</head>
<body>
<main${wide ? ' class="export-wide"' : ""}>
<h1 class="doc-export-title">${escapeHtml(title)}</h1>
${body}
<p class="doc-export-footer">Exported from Pinmeld on ${escapeHtml(exported)}.</p>
</main>
</body>
</html>
`;
}

/**
 * The doc as one self-contained HTML page, in the light theme: diagrams as inline SVG, maths as MathML (no fonts
 * needed), code coloured, styles included. Nothing loads from anywhere when it's opened.
 */
export async function docHtml(title: string, text: string, context: ExportContext): Promise<string> {
  const root = await renderForExport(portableMarkdown(text, context));
  return exportPage(title, root.outerHTML);
}

/**
 * Prints an exported page in a hidden frame, so the browser's print dialog can save it as a PDF (offered as `title`).
 * The page around it (the app, its theme) doesn't come into it.
 */
export async function printHtml(title: string, html: string): Promise<void> {
  const print = hostPrinter();
  if (print) return print(title, html);
  const frame = document.createElement("iframe");
  frame.setAttribute("aria-hidden", "true");
  frame.style.cssText = "position:fixed;right:0;bottom:0;width:0;height:0;border:0;visibility:hidden";
  document.body.append(frame);
  await new Promise<void>((resolve) => {
    frame.onload = () => resolve();
    frame.srcdoc = html;
  });
  const win = frame.contentWindow;
  if (!win) {
    frame.remove();
    throw new Error("the browser wouldn't print");
  }
  // The file name the PDF is offered under comes from the page's title.
  const before = document.title;
  document.title = title;
  const done = () => {
    document.title = before;
    setTimeout(() => frame.remove(), 1000);
  };
  win.addEventListener("afterprint", done, { once: true });
  win.focus();
  win.print();
  // Some browsers don't fire afterprint for frames; print() blocks until the dialog closes in most of them anyway.
  setTimeout(() => {
    if (frame.isConnected) done();
  }, 60_000);
}

/** Prints the doc (its HTML export), so the browser can save it as a PDF. */
export async function printDoc(title: string, text: string, context: ExportContext): Promise<void> {
  await printHtml(title, await docHtml(title, text, context));
}

/* ------------------------------------------------------------------ Markdown with pictures (.zip) */

/**
 * The doc as a .zip: its Markdown, with each diagram as a PNG (light theme) in diagrams/ shown in its place, for tools
 * that can't draw mermaid. A diagram that can't be drawn stays as its text.
 */
export async function docZip(title: string, text: string, context: ExportContext): Promise<Blob> {
  const markdown = docMarkdownFile(title, text, context);
  const lines = markdown.split("\n");
  const pictures: { name: string; data: Uint8Array }[] = [];
  const blocks = mermaidBlocks(markdown);
  // From the end, so earlier line numbers stay put.
  for (let i = blocks.length - 1; i >= 0; i--) {
    const block = blocks[i]!;
    const name = `diagrams/diagram-${i + 1}.png`;
    try {
      const png = await diagramPng(block.source, { theme: "light" });
      pictures.unshift({ name, data: new Uint8Array(await png.arrayBuffer()) });
      lines.splice(block.first, block.last - block.first + 1, `![Diagram ${i + 1}](${name})`);
    } catch {
      // Stays as its mermaid text.
    }
  }
  const md = { name: exportFileName(title, "md"), data: new TextEncoder().encode(lines.join("\n")) };
  return zip([md, ...pictures]);
}

/* ------------------------------------------------------------------ a small .zip writer */

let crcTable: Uint32Array | null = null;

export function crc32(data: Uint8Array): number {
  if (!crcTable) {
    crcTable = new Uint32Array(256);
    for (let n = 0; n < 256; n++) {
      let c = n;
      for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
      crcTable[n] = c >>> 0;
    }
  }
  let crc = 0xffffffff;
  for (const byte of data) crc = crcTable[(crc ^ byte) & 0xff]! ^ (crc >>> 8);
  return (crc ^ 0xffffffff) >>> 0;
}

/**
 * A .zip of the files, stored uncompressed (PNGs are compressed already; Markdown is small). UTF-8 names, and the
 * current time as each file's date.
 */
export function zip(files: { name: string; data: Uint8Array }[]): Blob {
  const encoder = new TextEncoder();
  const now = new Date();
  const time = (now.getHours() << 11) | (now.getMinutes() << 5) | (now.getSeconds() >> 1);
  const date = ((now.getFullYear() - 1980) << 9) | ((now.getMonth() + 1) << 5) | now.getDate();
  const parts: Uint8Array[] = [];
  const central: Uint8Array[] = [];
  let offset = 0;

  for (const file of files) {
    const name = encoder.encode(file.name);
    const crc = crc32(file.data);
    const local = new DataView(new ArrayBuffer(30));
    local.setUint32(0, 0x04034b50, true);
    local.setUint16(4, 20, true); // version needed
    local.setUint16(6, 0x0800, true); // UTF-8 names
    local.setUint16(8, 0, true); // stored
    local.setUint16(10, time, true);
    local.setUint16(12, date, true);
    local.setUint32(14, crc, true);
    local.setUint32(18, file.data.length, true);
    local.setUint32(22, file.data.length, true);
    local.setUint16(26, name.length, true);
    local.setUint16(28, 0, true);
    parts.push(new Uint8Array(local.buffer), name, file.data);

    const entry = new DataView(new ArrayBuffer(46));
    entry.setUint32(0, 0x02014b50, true);
    entry.setUint16(4, 20, true); // made by
    entry.setUint16(6, 20, true); // needed
    entry.setUint16(8, 0x0800, true);
    entry.setUint16(10, 0, true);
    entry.setUint16(12, time, true);
    entry.setUint16(14, date, true);
    entry.setUint32(16, crc, true);
    entry.setUint32(20, file.data.length, true);
    entry.setUint32(24, file.data.length, true);
    entry.setUint16(28, name.length, true);
    entry.setUint32(42, offset, true);
    central.push(new Uint8Array(entry.buffer), name);
    offset += 30 + name.length + file.data.length;
  }

  const centralSize = central.reduce((n, p) => n + p.length, 0);
  const end = new DataView(new ArrayBuffer(22));
  end.setUint32(0, 0x06054b50, true);
  end.setUint16(8, files.length, true);
  end.setUint16(10, files.length, true);
  end.setUint32(12, centralSize, true);
  end.setUint32(16, offset, true);
  return new Blob([...parts, ...central, new Uint8Array(end.buffer)] as BlobPart[], { type: "application/zip" });
}

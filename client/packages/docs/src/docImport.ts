/**
 * Markdown from elsewhere made into Pinmeld docs: one file, or a whole zip of them (Obsidian vaults, Notion and GitHub
 * wiki exports, our own exports). What it does is the export's portable Markdown in reverse:
 *  - links to this app's docs, comments and tasks become [[Doc]], [[comment:…]] and [[task:…]];
 *  - links between the imported files become [[Folder/Title]] links to the docs they become;
 *  - pictures inside the zip are put in the doc (uploaded as its pictures, by the caller: see `ImportContext.image`);
 *  - @Name becomes a mention when exactly one person in the organisation has that name;
 *  - Notion's ids are taken off file and folder names ("Roadmap 1a2b…32 hex.md" → "Roadmap").
 * Code (fenced and inline) is left exactly as it is.
 */

import { codeRanges } from "./docMarkdown";

/** What the Markdown's links and mentions can become. */
export interface ImportContext {
  /** The app's address (e.g. https://ink.example), to know its links. */
  origin: string;
  /** A doc in this organisation, by id: how to link it ("Folder/Title"), or null if it isn't here. */
  docById(id: string): string | null;
  /** A Markdown file in the import, by its path in the zip: how to link the doc it becomes, or null. */
  file(path: string): string | null;
  /** A picture in the import, by its path in the zip: the address to put in the text (null if it isn't there or can't go in a doc). */
  image(path: string): string | null;
  /** A person's id, if exactly one person in the organisation has this name. */
  person(name: string): string | null;
}

const GUID = "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}";
const MD_LINK = /(!?)\[([^\]\n]*)\]\(\s*<?([^)\s>]+)>?(?:\s+"[^"\n]*")?\s*\)/g;
const EMBED = /!\[\[([^[\]\n|]+)(?:\|[^[\]\n]*)?\]\]/g;
const MENTION = /(^|[\s(])@([\p{L}][\p{L}\p{N}_.'-]*[\p{L}\p{N}])/gu;
const IMAGE_FILE = /\.(png|jpe?g|gif|webp|svg)$/i;

/** Notion's ids off a file or folder name: "Roadmap 1a2b…" (32 hex characters) → "Roadmap". */
export function stripNotionId(name: string): string {
  return name.replace(/\s+[0-9a-f]{32}(?=(\.[^./]+)?$)/i, "");
}

/** A doc title from a name: without the characters titles can't have ([ ] | # / \ ^), tidied, never empty. */
export function cleanTitle(name: string): string {
  const title = name
    .replace(/[[\]|#/\\^]+/g, " ")
    .replace(/\s+/g, " ")
    .trim()
    .slice(0, 200);
  return title || "Untitled";
}

/** The file's own title, if it starts with one (# Title), and the rest of it. */
export function splitTitle(text: string): { title: string | null; body: string } {
  const m = /^\s*#\s+(.+?)\s*#*\s*(?:\r?\n|$)/.exec(text);
  return m ? { title: m[1]!.trim(), body: text.slice(m[0].length).replace(/^\s*\n/, "") } : { title: null, body: text };
}

/** A path relative to a file, as a path in the zip ("a/b/c.md" + "../d.md" → "a/d.md"). */
export function resolvePath(fromFile: string, relative: string): string {
  const parts = fromFile.split("/").slice(0, -1);
  for (const part of relative.split("/")) {
    if (part === "..") parts.pop();
    else if (part && part !== ".") parts.push(part);
  }
  return parts.join("/");
}

const decode = (s: string) => {
  try {
    return decodeURIComponent(s);
  } catch {
    return s;
  }
};

/** [[target]], or [[target|text]] when the text says something else. */
function wikiLink(target: string, text: string, heading?: string): string {
  const full = heading ? `${target}#${heading}` : target;
  const name = target.split("/").pop() ?? target;
  const shown = text.trim();
  return !shown || shown === name || shown === target ? `[[${full}]]` : `[[${full}|${shown.replace(/[[\]|]/g, " ")}]]`;
}

/** One Markdown link or picture, as Pinmeld has it (or as it was, if there's nothing better). */
function convertLink(
  whole: string,
  bang: string,
  text: string,
  href: string,
  from: string,
  ctx: ImportContext,
): string {
  const url = decode(href);
  if (bang) {
    if (/^[a-z]+:/i.test(url)) return whole;
    const data = ctx.image(resolvePath(from, url.split("#")[0]!));
    return data ? `![${text}](${data})` : whole;
  }
  // This app's own addresses (from an export, or pasted).
  const app = url.startsWith(`${ctx.origin}/`) ? url.slice(ctx.origin.length) : url.startsWith("/orgs/") ? url : null;
  if (app) {
    const task = /[?&]task=([A-Z][A-Z0-9]{1,9}-\d{1,9})\b/.exec(app)?.[1];
    if (task) return `[[task:${task}]]`;
    const comment = new RegExp(`^/comments/(${GUID})`).exec(app)?.[1];
    if (comment)
      return `[[comment:${comment.toLowerCase()}${text.trim() ? `|${text.replace(/[[\]|]/g, " ").trim()}` : ""}]]`;
    const doc = new RegExp(`^/orgs/${GUID}/docs/(${GUID})`).exec(app)?.[1];
    const target = doc ? ctx.docById(doc.toLowerCase()) : null;
    return target ? wikiLink(target, text) : whole;
  }
  // Another file in the import.
  if (/^[a-z]+:/i.test(url) || url.startsWith("#")) return whole;
  const [path = "", heading] = url.split("#");
  if (!/\.(md|markdown)$/i.test(path)) return whole;
  const target = ctx.file(resolvePath(from, path));
  return target ? wikiLink(target, text, heading) : whole;
}

/** The file's Markdown as a Pinmeld doc's: links, pictures and mentions made Pinmeld's own. `path` is where it was in the zip. */
export function importableMarkdown(text: string, path: string, ctx: ImportContext): string {
  const code = codeRanges(text);
  const inCode = (at: number) => code.some(([a, b]) => at >= a && at < b);
  const changes: { from: number; to: number; text: string }[] = [];
  const change = (from: number, to: number, replacement: string, original: string) => {
    if (replacement !== original && !inCode(from)) changes.push({ from, to, text: replacement });
  };

  for (const m of text.matchAll(MD_LINK)) {
    change(m.index, m.index + m[0].length, convertLink(m[0], m[1]!, m[2]!, m[3]!, path, ctx), m[0]);
  }
  // Obsidian's ![[picture.png]].
  for (const m of text.matchAll(EMBED)) {
    const name = m[1]!.trim();
    if (!IMAGE_FILE.test(name)) continue;
    const data = ctx.image(resolvePath(path, name)) ?? ctx.image(name);
    if (data) change(m.index, m.index + m[0].length, `![${name.replace(/\.[^.]+$/, "")}](${data})`, m[0]);
  }
  for (const m of text.matchAll(MENTION)) {
    const id = ctx.person(m[2]!);
    const at = m.index + m[1]!.length;
    if (id) change(at, at + 1 + m[2]!.length, `<@${id}>`, `@${m[2]}`);
  }

  let out = "";
  let at = 0;
  for (const c of changes.sort((a, b) => a.from - b.from)) {
    if (c.from < at) continue;
    out += text.slice(at, c.from) + c.text;
    at = c.to;
  }
  return out + text.slice(at);
}

/** The @names in Markdown (outside code), to look people up before converting. */
export function mentionedNames(text: string): string[] {
  const code = codeRanges(text);
  const names = new Set<string>();
  for (const m of text.matchAll(MENTION)) {
    const at = m.index + m[1]!.length;
    if (!code.some(([a, b]) => at >= a && at < b)) names.add(m[2]!);
  }
  return [...names];
}

/* ------------------------------------------------------------------ a zip (or a file) as docs */

export interface PlannedDoc {
  /** Where the file was in the zip. */
  path: string;
  folder: string;
  title: string;
  /** The file's Markdown, its # title taken off when that's the doc's title. */
  text: string;
}

export interface ImportPlan {
  docs: PlannedDoc[];
  /** Folders to make first (parents before children), under the folder imported into. */
  folders: string[];
  /** Pictures in the zip, by path. */
  images: Map<string, Uint8Array>;
}

const MARKDOWN_FILE = /\.(md|markdown|txt)$/i;
const skipped = (path: string) => path.split("/").some((part) => part.startsWith(".") || part === "__MACOSX");

/**
 * Which docs and folders a set of files becomes, in `folder`: subfolders kept, Notion ids dropped, titles made unique
 * (against the docs already there, `taken(folder, title)`, and each other), and a file's own # title used when it has
 * one and it's alone. A single folder everything is in (as zips often have) isn't kept.
 */
export function planDocImport(
  files: { path: string; data: Uint8Array }[],
  folder: string,
  taken: (folder: string, title: string) => boolean,
): ImportPlan {
  const decoder = new TextDecoder();
  const usable = files.filter((f) => !skipped(f.path));
  const markdown = usable.filter((f) => MARKDOWN_FILE.test(f.path));
  const images = new Map(usable.filter((f) => IMAGE_FILE.test(f.path)).map((f) => [f.path, f.data]));

  // A single top folder that holds everything (as zips often have) isn't kept.
  const tops = new Set(markdown.map((f) => (f.path.includes("/") ? f.path.split("/")[0] : "")));
  const strip = tops.size === 1 && !tops.has("") ? `${[...tops][0]}/` : "";

  const used = new Set<string>();
  const key = (f: string, t: string) => `${f.toLowerCase()}\n${t.toLowerCase()}`;
  const folders = new Set<string>();
  const docs = markdown.map((file) => {
    const relative = file.path.slice(strip.length);
    const parts = relative.split("/");
    const name = parts.pop()!;
    const dirs = parts.map((p) => cleanTitle(stripNotionId(p)));
    const docFolder = [folder, ...dirs].filter(Boolean).join("/");
    for (let i = 1; i <= dirs.length; i++) folders.add([folder, ...dirs.slice(0, i)].filter(Boolean).join("/"));

    const raw = decoder.decode(file.data).replace(/^﻿/, "").replace(/\r\n/g, "\n");
    const { title: own, body } = splitTitle(raw);
    const fromName = cleanTitle(stripNotionId(name.replace(MARKDOWN_FILE, "")));
    // One file on its own takes its # title (as our exports have); in a set, names are what links use.
    const base = markdown.length === 1 && own ? cleanTitle(own) : fromName;
    let title = base;
    for (let n = 2; taken(docFolder, title) || used.has(key(docFolder, title)); n++) title = `${base} ${n}`;
    used.add(key(docFolder, title));
    // The # title is dropped when it's the doc's title anyway.
    const text = own && cleanTitle(own) === base ? body : raw;
    return { path: file.path, folder: docFolder, title, text };
  });
  return { docs, folders: [...folders].sort((a, b) => a.split("/").length - b.split("/").length), images };
}

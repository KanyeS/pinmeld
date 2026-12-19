/**
 * Links and tags in docs, with the same rules as the server (DocMarkdown.cs):
 * <ul>
 * <li><code>[[Title]]</code>, <code>[[Folder/Title]]</code>, <code>[[Title#Heading]]</code>, <code>[[Title|shown text]]</code>, <code>![[embed]]</code></li>
 * <li><code>[[comment:&lt;id&gt;]]</code> links a page comment; <code>[[task:WEB-12]]</code> a task on a kanban;
 * <code>![[figma:&lt;file key&gt;/&lt;node id&gt;]]</code> shows a Figma frame (without <code>!</code>, links to it)</li>
 * <li><code>![[metric:Signups]]</code> (or <code>![[metric:Signups@30d]]</code>) shows a live chart; <code>![[snapshot:&lt;id&gt;]]</code> a frozen one</li>
 * <li><code>![[table:Shop DB/public.orders]]</code> shows a table's columns from a data source's schema map;
 * <code>![[schema:Shop DB]]</code> (or <code>![[schema:Shop DB/public.orders~2]]</code>, a table and what's two relations away) its diagram</li>
 * <li><code>![[feed:https://example.com/feed.xml]]</code> (or <code>…feed.xml@10</code>, the number of entries) shows an RSS or
 * Atom feed's newest entries; without <code>!</code>, links to it</li>
 * <li><code>![[countdown:2027-01-31 17:00]]</code> shows a countdown that ticks every second (without <code>!</code>, in the
 * line); a time zone (<code>Z</code>, <code>UTC</code>, <code>+01:00</code>) makes it the same moment for everyone</li>
 * <li><code>![[video:https://youtu.be/…]]</code> plays a video in the doc: YouTube, Vimeo, a video file at an https address,
 * or one kept with a doc (videoLinks.ts); without <code>!</code>, links to it</li>
 * <li><code>#tag</code> at the start of a line or after a space; not headings, not all digits</li>
 * </ul>
 * Nothing in fenced code blocks or inline code counts.
 */

import { publicOrigin } from "./host";
import { type VideoRef, videoAt } from "./videoLinks";

export interface WikiLink {
  /** The doc as written, e.g. "Roadmap" or "Research/Interviews". Null for comment and task links. */
  target: string | null;
  heading: string | null;
  alias: string | null;
  commentId: string | null;
  /** For [[task:WEB-12]]: the task's key, in capitals. */
  taskKey: string | null;
  /** For [[metric:Signups@30d]]: the chart's name, as written. */
  metric?: string | null;
  /** For [[metric:Signups@30d]]: the time range, if one is given. */
  range?: string | null;
  /** For [[snapshot:<id>]]: the frozen chart's id, in lowercase. */
  snapshotId?: string | null;
  /** For [[table:Source/schema.table]] and [[schema:Source/schema.table~2]]: a data source's table, or its diagram. */
  schemaRef?: SchemaRef | null;
  /** For [[figma:KEY/12:34]]: the Figma file and the frame's node id. */
  figma?: FigmaRef | null;
  /** For [[feed:https://…@10]]: the feed's address and how many entries to show. */
  feed?: FeedRef | null;
  /** For [[countdown:2027-01-31 17:00]]: the moment it counts down to. */
  countdown?: CountdownRef | null;
  /** For [[video:https://…]]: what plays it. */
  video?: VideoRef | null;
  embed: boolean;
  /** Where the whole [[…]] is in the text. */
  from: number;
  to: number;
}

/** A data source's table or diagram, as a doc link names it. */
export interface SchemaRef {
  kind: "table" | "schema";
  /** The data source's name, as written. */
  source: string;
  /** schema.table; for a diagram, the table it centres on, if any. */
  table: string | null;
  /** For a diagram centred on a table: how many relations away it goes (1 to 3). */
  hops: number;
}

export const LINK_PATTERN = /(!)?\[\[([^[\]\n]+?)\]\]/g;
const TAG_PATTERN = /(^|\s)#([\p{L}\p{N}_/-]+)/gu;
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
export const COMMENT_PREFIX = "comment:";
export const TASK_PREFIX = "task:";
export const METRIC_PREFIX = "metric:";
export const SNAPSHOT_PREFIX = "snapshot:";
export const TABLE_PREFIX = "table:";
export const SCHEMA_PREFIX = "schema:";
/** A chart's range in a link: a number and a unit (h, d or y), as the server takes them. */
export const METRIC_RANGE = /^[0-9]{1,3}[hdy]$/;

export const FIGMA_PREFIX = "figma:";
export const FEED_PREFIX = "feed:";
/** Entries a feed shows when its link doesn't say, and the most it can. */
export const FEED_DEFAULT_COUNT = 5;
export const FEED_MAX_COUNT = 50;

export const COUNTDOWN_PREFIX = "countdown:";
export const VIDEO_PREFIX = "video:";

/** The moment a countdown counts down to. */
export interface CountdownRef {
  /**
   * For `new Date()`: 2027-01-31T17:00:00, with Z or +01:00 when a zone was given. Without one it's each reader's own
   * local time (a date alone is midnight).
   */
  at: string;
  /** As people write it: 2027-01-31 17:00, or 2027-01-31 17:00 UTC / +01:00. */
  shown: string;
}

/** `2027-01-31`, `2027-01-31 17:00` or `2027-01-31T17:00:30`, and with a time, `Z`, `UTC` or an offset like `+01:00`. */
const COUNTDOWN_AT =
  /^(\d{4})-(\d{2})-(\d{2})(?:[T ](\d{2}):(\d{2})(?::(\d{2}))?\s*(Z|UTC|GMT|[+-]\d{2}(?::?\d{2})?)?)?$/i;

/** The moment in [[countdown:…]], or null if it isn't a real date and time. */
export function countdownAt(text: string): CountdownRef | null {
  const m = COUNTDOWN_AT.exec(text.trim());
  if (!m) return null;
  const [year, month, day, hour, minute, second] = [m[1], m[2], m[3], m[4] ?? "00", m[5] ?? "00", m[6] ?? "00"].map(
    Number,
  ) as [number, number, number, number, number, number];
  const daysInMonth = new Date(Date.UTC(year, month, 0)).getUTCDate();
  if (month < 1 || month > 12 || day < 1 || day > daysInMonth || hour > 23 || minute > 59 || second > 59) return null;
  let zone = "";
  let zoneShown = "";
  const z = m[7]?.toUpperCase();
  if (z === "Z" || z === "UTC" || z === "GMT") {
    zone = "Z";
    zoneShown = " UTC";
  } else if (z) {
    const o = /^([+-])(\d{2}):?(\d{2})?$/.exec(z)!;
    const [oh, om] = [Number(o[2]), Number(o[3] ?? "0")];
    if (oh > 14 || om > 59) return null;
    zone = `${o[1]}${o[2]}:${o[3] ?? "00"}`;
    zoneShown = ` ${zone}`;
  }
  const date = `${m[1]}-${m[2]}-${m[3]}`;
  const time = `${m[4] ?? "00"}:${m[5] ?? "00"}${m[6] ? `:${m[6]}` : ""}`;
  return {
    at: `${date}T${m[4] ?? "00"}:${m[5] ?? "00"}:${m[6] ?? "00"}${zone}`,
    shown: m[4] ? `${date} ${time}${zoneShown}` : date,
  };
}

/** An RSS or Atom feed in a doc. */
export interface FeedRef {
  /** An http or https address, as written. */
  url: string;
  count: number;
}

/** A frame in a Figma file. */
export interface FigmaRef {
  fileKey: string;
  /** As the API writes it, 12:34. */
  nodeId: string;
}

/** `KEY/12:34` (or `KEY/12-34`, as Figma's addresses write node ids). */
const FIGMA_FRAME = /^([A-Za-z0-9]{10,64})\/(I?\d+[:-]\d+(?:;\d+[:-]\d+)*)$/;

/** The frame a Figma address points at (one with node-id in it), or null. */
export function figmaFrameOf(url: string): FigmaRef | null {
  let u: URL;
  try {
    u = new URL(url.trim());
  } catch {
    return null;
  }
  if (u.protocol !== "https:" || !/(^|\.)figma\.com$/i.test(u.hostname)) return null;
  const key = /^\/(?:design|file|proto|board)\/([A-Za-z0-9]{10,64})(?:\/|$)/.exec(u.pathname)?.[1];
  const node = u.searchParams.get("node-id");
  const m = key && node ? FIGMA_FRAME.exec(`${key}/${node}`) : null;
  return m ? { fileKey: m[1]!, nodeId: m[2]!.replaceAll("-", ":") } : null;
}

/** The frame's address in Figma. */
export function figmaUrl(ref: FigmaRef): string {
  return `https://www.figma.com/design/${ref.fileKey}?node-id=${encodeURIComponent(ref.nodeId.replaceAll(":", "-"))}`;
}
/** A task's key: its kanban's prefix (2–10 capitals or digits, starting with a letter), a dash and a number. */
export const TASK_KEY = /^[A-Z][A-Z0-9]{1,9}-[0-9]{1,9}$/;

export function parseLink(raw: string, embed: boolean, from: number, to: number): WikiLink | null {
  let inner = raw;
  let alias: string | null = null;
  const pipe = inner.indexOf("|");
  if (pipe >= 0) {
    alias = inner.slice(pipe + 1).trim() || null;
    inner = inner.slice(0, pipe);
  }
  inner = inner.trim();
  if (inner.toLowerCase().startsWith(COMMENT_PREFIX)) {
    const id = inner.slice(COMMENT_PREFIX.length).trim();
    return GUID.test(id)
      ? { target: null, heading: null, alias, commentId: id.toLowerCase(), taskKey: null, embed, from, to }
      : null;
  }
  if (inner.toLowerCase().startsWith(FIGMA_PREFIX)) {
    const figma = figmaFrame(inner.slice(FIGMA_PREFIX.length));
    return figma && { ...NO_TARGET, alias, figma, embed, from, to };
  }
  if (inner.toLowerCase().startsWith(TASK_PREFIX)) {
    const key = inner.slice(TASK_PREFIX.length).trim().toUpperCase();
    return TASK_KEY.test(key)
      ? { target: null, heading: null, alias, commentId: null, taskKey: key, embed, from, to }
      : null;
  }
  const shown = embedLink(inner, alias, embed, from, to);
  if (shown !== undefined) return shown;
  let heading: string | null = null;
  const hash = inner.indexOf("#");
  if (hash >= 0) {
    heading = inner.slice(hash + 1).trim() || null;
    inner = inner.slice(0, hash).trim();
  }
  if (!inner) return null;
  let target = inner
    .split("/")
    .map((p) => p.trim())
    .filter(Boolean)
    .join("/");
  if (target.toLowerCase().endsWith(".md")) target = target.slice(0, -3);
  return target ? { target, heading, alias, commentId: null, taskKey: null, embed, from, to } : null;
}

const NO_TARGET = { target: null, heading: null, commentId: null, taskKey: null } as const;

/** Countdowns, videos, feeds, charts and data sources' tables: null if the link isn't a good one, undefined if it isn't one of these at all. */
function embedLink(
  inner: string,
  alias: string | null,
  embed: boolean,
  from: number,
  to: number,
): WikiLink | null | undefined {
  const lower = inner.toLowerCase();
  if (lower.startsWith(COUNTDOWN_PREFIX)) {
    const countdown = countdownAt(inner.slice(COUNTDOWN_PREFIX.length));
    return countdown && { ...NO_TARGET, alias, countdown, embed, from, to };
  }
  if (lower.startsWith(VIDEO_PREFIX)) {
    const video = videoAt(inner.slice(VIDEO_PREFIX.length));
    return video && { ...NO_TARGET, alias, video, embed, from, to };
  }
  if (lower.startsWith(FEED_PREFIX)) {
    const feed = feedLink(inner.slice(FEED_PREFIX.length));
    return feed && { ...NO_TARGET, alias, feed, embed, from, to };
  }
  if (lower.startsWith(METRIC_PREFIX)) return metricLink(inner.slice(METRIC_PREFIX.length), alias, embed, from, to);
  if (lower.startsWith(SNAPSHOT_PREFIX)) {
    const id = inner.slice(SNAPSHOT_PREFIX.length).trim();
    return GUID.test(id) ? { ...NO_TARGET, alias, snapshotId: id.toLowerCase(), embed, from, to } : null;
  }
  if (lower.startsWith(TABLE_PREFIX) || lower.startsWith(SCHEMA_PREFIX)) {
    const kind = lower.startsWith(TABLE_PREFIX) ? "table" : "schema";
    const schemaRef = schemaLink(kind, inner.slice(kind.length + 1));
    return schemaRef ? { ...NO_TARGET, alias, schemaRef, embed, from, to } : null;
  }
  return undefined;
}

/** `KEY/12:34` in [[figma:KEY/12:34]] (or `KEY/12-34`): the file and the frame's node id, as the API writes it. */
function figmaFrame(rest: string): FigmaRef | null {
  const m = FIGMA_FRAME.exec(rest.trim());
  return m ? { fileKey: m[1]!, nodeId: m[2]!.replaceAll("-", ":") } : null;
}

/** `https://…/feed.xml` or `https://…/feed.xml@10` in [[feed:…]]: only http and https addresses; a count of 1 to 50. */
function feedLink(rest: string): FeedRef | null {
  let url = rest.trim();
  let count = FEED_DEFAULT_COUNT;
  const at = /@([0-9]{1,2})$/.exec(url);
  if (at) {
    count = Number(at[1]);
    url = url.slice(0, -at[0].length).trim();
    if (count < 1 || count > FEED_MAX_COUNT) return null;
  }
  if (url.length > 2000) return null;
  try {
    const parsed = new URL(url);
    return parsed.protocol === "https:" || parsed.protocol === "http:" ? { url, count } : null;
  } catch {
    return null;
  }
}

/** [[metric:Name]] or [[metric:Name@30d]]. A range that isn't one is part of no link: the whole thing isn't a chart. */
function metricLink(rest: string, alias: string | null, embed: boolean, from: number, to: number): WikiLink | null {
  const at = rest.lastIndexOf("@");
  const name = (at >= 0 ? rest.slice(0, at) : rest).trim();
  const range =
    at >= 0
      ? rest
          .slice(at + 1)
          .trim()
          .toLowerCase()
      : null;
  if (!name || name.length > 100 || (range !== null && !METRIC_RANGE.test(range))) return null;
  return { ...NO_TARGET, alias, metric: name, range, embed, from, to };
}

/** [[table:Source/table]] (a table is required) or [[schema:Source]], [[schema:Source/table]], [[schema:Source/table~2]]. */
function schemaLink(kind: "table" | "schema", rest: string): SchemaRef | null {
  let text = rest.trim();
  let hops = 1;
  const tilde = /~([1-3])$/.exec(text);
  if (tilde && kind === "schema") {
    hops = Number(tilde[1]);
    text = text.slice(0, -2).trim();
  }
  const slash = text.lastIndexOf("/");
  const source = (slash >= 0 ? text.slice(0, slash) : text).trim();
  const table = slash >= 0 ? text.slice(slash + 1).trim() || null : null;
  if (!source || source.length > 100 || (kind === "table" && !table)) return null;
  return { kind, source, table, hops };
}

/** Ranges of the text that are code (fenced blocks and inline code), where links and tags don't count. */
export function codeRanges(text: string): [number, number][] {
  const ranges: [number, number][] = [];
  let fence: { marker: string; start: number } | null = null;
  let offset = 0;
  for (const line of text.split("\n")) {
    const trimmed = line.trimStart();
    if (!fence && (trimmed.startsWith("```") || trimmed.startsWith("~~~"))) {
      fence = { marker: trimmed.slice(0, 3), start: offset };
    } else if (fence && trimmed.startsWith(fence.marker)) {
      ranges.push([fence.start, offset + line.length]);
      fence = null;
    } else if (!fence) {
      for (const m of line.matchAll(/(`+)[^`]*?\1/g)) ranges.push([offset + m.index, offset + m.index + m[0].length]);
    }
    offset += line.length + 1;
  }
  if (fence) ranges.push([fence.start, text.length]);
  return ranges;
}

const inside = (ranges: [number, number][], at: number) => ranges.some(([a, b]) => at >= a && at < b);

export function extractLinks(text: string): WikiLink[] {
  const code = codeRanges(text);
  const links: WikiLink[] = [];
  for (const m of text.matchAll(LINK_PATTERN)) {
    if (inside(code, m.index)) continue;
    const link = parseLink(m[2]!, Boolean(m[1]), m.index, m.index + m[0].length);
    if (link) links.push(link);
  }
  return links;
}

export function extractTags(text: string): string[] {
  const code = codeRanges(text);
  const withoutLinks = text.replace(LINK_PATTERN, (m) => " ".repeat(m.length));
  const tags = new Set<string>();
  for (const m of withoutLinks.matchAll(TAG_PATTERN)) {
    const at = m.index + m[1]!.length;
    const tag = m[2]!.replace(/\/+$/, "");
    if (!inside(code, at) && tag && !/^[\d/_-]+$/.test(tag)) tags.add(tag.toLowerCase());
  }
  return [...tags].sort();
}

/** Headings, for the outline. */
export function headings(text: string): { level: number; text: string; from: number }[] {
  const code = codeRanges(text);
  const result: { level: number; text: string; from: number }[] = [];
  let offset = 0;
  for (const line of text.split("\n")) {
    const m = /^(#{1,6})\s+(.+?)\s*#*\s*$/.exec(line);
    if (m && !inside(code, offset)) result.push({ level: m[1]!.length, text: m[2]!, from: offset });
    offset += line.length + 1;
  }
  return result;
}

/**
 * Rewrites links to a renamed or moved doc. `matches` says whether a link's target (lowercase) referred to the old doc;
 * `replacement` gives the new target text. Headings and aliases are kept. Returns the edits, last first, so they can be
 * applied in order without shifting each other.
 */
export function relinkEdits(
  text: string,
  matches: (key: string) => boolean,
  replacement: (link: WikiLink) => string,
): { from: number; to: number; insert: string }[] {
  const edits: { from: number; to: number; insert: string }[] = [];
  for (const link of extractLinks(text)) {
    if (!link.target || !matches(link.target.toLowerCase())) continue;
    const inner = replacement(link) + (link.heading ? `#${link.heading}` : "") + (link.alias ? `|${link.alias}` : "");
    edits.push({ from: link.from, to: link.to, insert: `${link.embed ? "!" : ""}[[${inner}]]` });
  }
  return edits.reverse();
}

/* ------------------------------------------------------------------ adding and removing #tags */

/** A line made of nothing but #tags, where new tags go. */
const TAG_LINE = /^[ \t]*#[\p{L}\p{N}_/-]+(?:[ \t]+#[\p{L}\p{N}_/-]+)*[ \t]*$/u;

/** The text with `#tag` added: at the end of the doc's last line of tags if it has one, or on a new line at the end. Unchanged if it's already tagged. */
export function addTag(text: string, tag: string): string {
  const name = tag.replace(/^#/, "").toLowerCase();
  if (!name || extractTags(text).includes(name)) return text;
  const code = codeRanges(text);
  const lines = text.split("\n");
  let offset = text.length;
  for (let i = lines.length - 1; i >= 0; i--) {
    offset -= lines[i]!.length;
    if (TAG_LINE.test(lines[i]!) && !inside(code, offset)) {
      lines[i] = `${lines[i]!.trimEnd()} #${name}`;
      return lines.join("\n");
    }
    offset -= 1;
  }
  if (!text.trim()) return `#${name}`;
  return `${text.replace(/\s+$/, "")}\n\n#${name}`;
}

/** The text with every `#tag` (any case) taken out, outside code; a line left empty by it goes too. */
export function removeTag(text: string, tag: string): string {
  const name = tag.replace(/^#/, "").toLowerCase();
  const code = codeRanges(text);
  // Like extractTags: [[Doc#Heading]] isn't a tag, so links are blanked out (same length) before matching.
  const withoutLinks = text.replace(LINK_PATTERN, (m) => " ".repeat(m.length));
  const found = [...withoutLinks.matchAll(TAG_PATTERN)]
    .map((m) => ({
      at: m.index + m[1]!.length,
      length: m[2]!.length + 1,
      tag: m[2]!.replace(/\/+$/, "").toLowerCase(),
    }))
    .filter((m) => m.tag === name && !inside(code, m.at));
  let out = text;
  for (const { at, length } of found.reverse()) {
    let from = at;
    let to = at + length;
    if (out[to] === " ") to++;
    else if (from > 0 && out[from - 1] === " ") from--;
    out = out.slice(0, from) + out.slice(to);
    // The line it was on, now empty: remove it with its line break.
    const lineStart = from > 0 ? out.lastIndexOf("\n", from - 1) + 1 : 0;
    const lineEnd = out.indexOf("\n", from);
    const line = out.slice(lineStart, lineEnd < 0 ? out.length : lineEnd);
    if (!line.trim())
      out =
        out.slice(0, lineStart > 0 ? lineStart - 1 : 0) +
        out.slice(lineEnd < 0 ? out.length : lineStart > 0 ? lineEnd : lineEnd + 1);
  }
  // Don't leave blank lines at the end that the text didn't have.
  return /\s$/.test(text) ? out : out.replace(/\s+$/, "");
}

/** The smallest single edit that turns `before` into `after`, for applying to the live doc without touching the rest. */
export function textEdit(before: string, after: string): { from: number; to: number; insert: string } | null {
  if (before === after) return null;
  let start = 0;
  while (start < before.length && start < after.length && before[start] === after[start]) start++;
  let end = 0;
  while (
    end < before.length - start &&
    end < after.length - start &&
    before[before.length - 1 - end] === after[after.length - 1 - end]
  )
    end++;
  return { from: start, to: before.length - end, insert: after.slice(start, after.length - end) };
}

/** The address of a page comment in the viewer, which is also what "Copy link" in the extension copies. */
export const commentUrlPattern = () => new RegExp(`^${escapeRegExp(publicOrigin())}/comments/([0-9a-f-]{36})/?$`, "i");

function escapeRegExp(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

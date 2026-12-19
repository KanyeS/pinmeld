/// <reference path="./markdown-it-mark.d.ts" />
import MarkdownIt, { type StateBlock, type StateCore, type StateInline } from "markdown-it";
import { full as emoji } from "markdown-it-emoji";
import footnote from "markdown-it-footnote";
import mark from "markdown-it-mark";
import { format, type LogicSources, refOf, type Value } from "./docExpressions";
import { type Applied, applyLogic, hasLogic, MARK_PATTERN, type Mark } from "./docLogic";
import { type CountdownRef, type FeedRef, type FigmaRef, figmaUrl, parseLink, type WikiLink } from "./docMarkdown";
import { PICTURE_URL } from "./pictures";
import { type VideoRef, videoName } from "./videoLinks";

/**
 * Renders a doc for reading, with markdown-it. Safe for text anyone in the organisation wrote:
 * <ul>
 * <li>raw HTML in the markdown is shown as text, never as HTML (<code>html: false</code>);</li>
 * <li>links and images only keep http(s), mailto and same-site addresses (images may also be data: images);</li>
 * <li>[[links]], #tags and [[comment:…]] become links and placeholders that the page wires up; so do ![[Board]], a
 * picture of the board, and ![[figma:…]], a Figma frame (as a link to it until the page draws it).</li>
 * <li>Also: - [ ] checkboxes, ==highlights==, footnotes, :emoji:, &gt; [!note] callouts, $maths$ and mermaid diagrams.
 * Maths, diagrams and code highlighting are placeholders here; enhance.ts fills them in, loading what they need.</li>
 * <li>A doc's logic (docLogic.ts) is worked out first: its header, {% if %} and {% for %} blocks and ```json data
 * blocks. What a {{ }} comes to is always shown as text (escaped), or as a link when it's a doc or a task; never as
 * Markdown or HTML, so data can't change the page around it.</li>
 * </ul>
 */
export interface LinkResolver {
  /**
   * The doc a link points to, or null if it doesn't exist yet. `board` is its id when it's a board, so `![[Board]]` can
   * show a picture of it (the page draws it into the placeholder); `embed` is its id when it's a doc, so `![[Doc]]` can
   * show its text, kept up to date (the page fills the placeholder). `elsewhere` names the organisation it's in when that
   * isn't the reader's (a vault's links to your organisations).
   */
  doc(
    link: WikiLink,
  ): { href: string; board?: string | undefined; embed?: string | undefined; elsewhere?: string | undefined } | null;
  /** The name (and real name) of a mentioned person. */
  person?(id: string): { displayName: string; fullName: string } | undefined;
  /** For guests on a share link: links to docs they can't open, comment embeds and #tags are shown as plain text. */
  guest?: boolean;
  /** Where to load a doc's own picture (`/api/docs/{id}/pictures/{pictureId}`) from, when not there (a share link's guests). */
  picture?(docId: string, pictureId: string): string;
  /** The same for a doc's own video (`/api/docs/{id}/videos/{videoId}`). */
  video?(docId: string, videoId: string): string;
  /** Checkboxes can be ticked (by someone who can edit the doc); otherwise they're shown but disabled. */
  tickable?: boolean;
  /**
   * Marks each block with the lines of the text it came from (data-src-line, data-src-end), so the page can place
   * others' pointers and selections over the reading view.
   */
  sourceLines?: boolean;
  /** Pinmeld data for docs(), tasks() and board(), fetched as the reader. Left out, those say `noSources`. */
  sources?: LogicSources;
  noSources?: string;
}

interface Env {
  sourceLines?: boolean | undefined;
  /** The doc's logic, worked out; null or missing when it has none (and lines are the doc's own). */
  logic?: Applied | null;
  [key: string | symbol]: unknown;
}

let currentResolver: LinkResolver | null = null;
let currentLogic: Applied | null = null;

/** The doc's line a line of the rendered text came from. */
function sourceLine(env: Env, line: number): number {
  return env.logic ? (env.logic.source[line] ?? line) : line;
}

/** The text a mark stood for, as written: in code, maths and diagrams, {{ }} isn't worked out. */
function unmark(text: string): string {
  const logic = currentLogic;
  return logic ? text.replace(MARK_PATTERN, (_, n: string) => logic.marks[Number(n)]?.raw ?? "") : text;
}

// breaks: a line break in the text is one in the doc, as it looks in the editor (not joined into the line above).
const md = new MarkdownIt({ html: false, linkify: true, typographer: false, breaks: true });

md.validateLink = (url: string) => safeUrl(url, /^data:image\//i.test(url.trim())) !== null;

md.use(footnote).use(mark).use(emoji);

/* ------------------------------------------------------------------ checkboxes: "- [ ] task", "- [x] done" */

md.core.ruler.after("inline", "task_lists", (state: StateCore) => {
  const tokens = state.tokens;
  for (let i = 2; i < tokens.length; i++) {
    const inline = tokens[i]!;
    const item = tokens[i - 2]!;
    if (inline.type !== "inline" || tokens[i - 1]!.type !== "paragraph_open" || item.type !== "list_item_open")
      continue;
    const first = inline.children?.[0];
    const m = first?.type === "text" ? /^\[([ xX])\](?:\s+|$)/.exec(first.content) : null;
    if (!first || !m) continue;
    first.content = first.content.slice(m[0].length);
    const box = new state.Token("task_checkbox", "input", 0);
    // The source line, so the reading view can tick it in the doc's text. A loop's copies can't be ticked: they're
    // all the one line.
    const env = state.env as Env;
    const at = item.map?.[0] ?? -1;
    box.meta = {
      checked: m[1] !== " ",
      line: at < 0 ? -1 : sourceLine(env, at),
      looped: at >= 0 && env.logic?.looped[at] === true,
    };
    inline.children!.unshift(box);
    item.attrJoin("class", "task-item");
  }
});

md.renderer.rules.task_checkbox = (tokens, idx) => {
  const { checked, line, looped } = tokens[idx]!.meta as { checked: boolean; line: number; looped: boolean };
  const disabled = currentResolver?.tickable && !looped ? "" : " disabled";
  return `<input type="checkbox" class="task-checkbox" data-line="${line}"${checked ? " checked" : ""}${disabled} aria-label="${checked ? "Done" : "To do"}"> `;
};

/* ------------------------------------------------------------------ source lines, on request */

md.core.ruler.push("source_lines", (state: StateCore) => {
  const env = state.env as Env;
  if (!env.sourceLines) return;
  for (const token of state.tokens) {
    if (!token.block || !token.map || token.nesting === -1) continue;
    if (token.nesting === 0 && token.type !== "fence" && token.type !== "code_block") continue;
    const [start, end] = token.map;
    // The doc's lines this block came from; a loop's block maps back to its lines in the loop.
    const from = sourceLine(env, start);
    const to = Math.max(from + 1, sourceLine(env, Math.max(start, end - 1)) + 1);
    token.attrSet("data-src-line", String(from));
    token.attrSet("data-src-end", String(to));
  }
});

/* ------------------------------------------------------------------ callouts: "> [!warning] Title" */

const CALLOUTS = new Set([
  "note",
  "info",
  "tip",
  "hint",
  "success",
  "check",
  "done",
  "question",
  "help",
  "faq",
  "warning",
  "caution",
  "attention",
  "danger",
  "error",
  "failure",
  "fail",
  "bug",
  "example",
  "quote",
  "cite",
  "abstract",
  "summary",
  "tldr",
  "todo",
  "important",
]);

md.core.ruler.after("task_lists", "callouts", (state: StateCore) => {
  const tokens = state.tokens;
  for (let i = 0; i + 2 < tokens.length; i++) {
    const open = tokens[i]!;
    const inline = tokens[i + 2]!;
    if (open.type !== "blockquote_open" || tokens[i + 1]!.type !== "paragraph_open" || inline.type !== "inline")
      continue;
    const m = /^\[!([a-z]+)\][+-]?[ \t]*([^\n]*)/i.exec(inline.content);
    const kind = m?.[1]?.toLowerCase();
    if (!m || !kind || !CALLOUTS.has(kind)) continue;
    open.attrJoin("class", `callout callout-${kind}`);
    const title = new state.Token("callout_title", "div", 0);
    title.meta = { kind, title: m[2]!.trim() || kind[0]!.toUpperCase() + kind.slice(1) };
    tokens.splice(i + 1, 0, title);
    // Drop the "[!kind] Title" line from the paragraph; hide the paragraph if that was all of it.
    const children = inline.children ?? [];
    const lineEnd = children.findIndex((c) => c.type === "softbreak" || c.type === "hardbreak");
    inline.children = lineEnd < 0 ? [] : children.slice(lineEnd + 1);
    if (inline.children.length === 0) {
      tokens[i + 2]!.hidden = true;
      inline.hidden = true;
      const close = tokens[i + 4];
      if (close?.type === "paragraph_close") close.hidden = true;
    }
  }
});

md.renderer.rules.callout_title = (tokens, idx) => {
  const { kind, title } = tokens[idx]!.meta as { kind: string; title: string };
  return `<div class="callout-title" data-kind="${escapeHtml(kind)}">${md.renderInline(title)}</div>`;
};

/* ------------------------------------------------------------------ maths: $inline$ and $$ blocks */

// $x^2$: not "$ " or " $", and not "$5 and $10" (the closing $ can't be followed by a digit).
md.inline.ruler.after("escape", "math_inline", (state: StateInline, silent: boolean) => {
  if (state.src[state.pos] !== "$" || state.src[state.pos + 1] === "$") return false;
  const m = /^\$([^\s$](?:[^$\n]*?[^\s$\\])?)\$(?!\d)/.exec(state.src.slice(state.pos));
  if (!m) return false;
  if (!silent) state.push("math_inline", "", 0).content = m[1]!;
  state.pos += m[0].length;
  return true;
});

md.block.ruler.before(
  "fence",
  "math_block",
  (state: StateBlock, startLine: number, endLine: number, silent: boolean) => {
    const start = state.bMarks[startLine]! + state.tShift[startLine]!;
    const first = state.src.slice(start, state.eMarks[startLine]);
    if (!first.startsWith("$$")) return false;
    // $$ x $$ on one line, or $$ … $$ over several.
    const oneLine = /^\$\$(.+)\$\$\s*$/.exec(first);
    let last = startLine;
    let body = oneLine?.[1] ?? first.slice(2);
    if (!oneLine) {
      const lines: string[] = body.trim() ? [body] : [];
      for (last = startLine + 1; last < endLine; last++) {
        const line = state.src.slice(state.bMarks[last]! + state.tShift[last]!, state.eMarks[last]);
        if (line.trimEnd().endsWith("$$")) {
          lines.push(line.trimEnd().slice(0, -2));
          break;
        }
        lines.push(line);
      }
      if (last >= endLine) return false;
      body = lines.join("\n");
    }
    if (silent) return true;
    const token = state.push("math_block", "div", 0);
    token.content = body.trim();
    token.map = [startLine, last + 1];
    state.line = last + 1;
    return true;
  },
);

md.renderer.rules.math_inline = (tokens, idx) => {
  const tex = escapeHtml(unmark(tokens[idx]!.content));
  return `<span class="math math-inline" data-tex="${tex}">${tex}</span>`;
};
md.renderer.rules.math_block = (tokens, idx) => {
  const tex = escapeHtml(unmark(tokens[idx]!.content));
  return `<div class="math math-block" data-tex="${tex}">${tex}</div>\n`;
};

/* ------------------------------------------------------------------ code: mermaid diagrams, and languages for highlighting */

const fence = md.renderer.rules.fence!;
md.renderer.rules.fence = (tokens, idx, options, env: Env | undefined, self) => {
  const token = tokens[idx]!;
  const data = /^json\s+data=([A-Za-z_][A-Za-z0-9_]*)\s*$/.exec(token.info.trim());
  if (data) {
    // A data block: folded away, it's for {{ }} and {% for %} to read.
    const name = data[1]!;
    const error = env?.logic?.dataErrors[name];
    const value = env?.logic?.vars[name];
    const size = Array.isArray(value)
      ? `${value.length} item${value.length === 1 ? "" : "s"}`
      : value !== null && typeof value === "object"
        ? `${Object.keys(value).length} field${Object.keys(value).length === 1 ? "" : "s"}`
        : "";
    const src = token.attrGet("data-src-line")
      ? ` data-src-line="${token.attrGet("data-src-line")}" data-src-end="${token.attrGet("data-src-end")}"`
      : "";
    return `<details class="doc-data${error ? " doc-data-error" : ""}"${src}><summary>Data: <code>${escapeHtml(name)}</code>${size ? ` <span class="doc-data-size">${size}</span>` : ""}${error ? ` <span class="doc-logic-error-text">${escapeHtml(error)}</span>` : ""}</summary><pre><code class="language-json">${escapeHtml(token.content)}</code></pre></details>\n`;
  }
  if (token.info.trim().toLowerCase() === "mermaid") {
    // The diagram's text until it's drawn (and if it can't be).
    return `<div class="mermaid-diagram" data-source="${escapeHtml(token.content)}"><pre><code>${escapeHtml(token.content)}</code></pre></div>\n`;
  }
  return fence(tokens, idx, options, env, self);
};

md.renderer.rules.code_inline = (tokens, idx) => {
  const token = tokens[idx]!;
  return `<code${md.renderer.renderAttrs(token)}>${escapeHtml(unmark(token.content))}</code>`;
};

md.renderer.rules.code_block = (tokens, idx) => {
  const token = tokens[idx]!;
  return `<pre${md.renderer.renderAttrs(token)}><code>${escapeHtml(unmark(token.content))}</code></pre>\n`;
};

/* ------------------------------------------------------------------ what {{ }} came to */

const text = md.renderer.rules.text!;
md.renderer.rules.text = (tokens, idx, options, env, self) => {
  const html = text(tokens, idx, options, env, self);
  const logic = currentLogic;
  if (!logic) return html;
  return html.replace(MARK_PATTERN, (_, n: string) => markHtml(logic.marks[Number(n)]));
};

function markHtml(mark: Mark | undefined): string {
  if (!mark) return "";
  if (mark.kind === "pending") return `<span class="doc-logic-pending" title="${escapeHtml(mark.raw)}">Loading…</span>`;
  if (mark.kind === "error")
    return `<span class="doc-logic-error">${mark.raw ? `<code>${escapeHtml(mark.raw)}</code> ` : ""}<span class="doc-logic-error-text">${escapeHtml(mark.message)}</span></span>`;
  return valueHtml(mark.value);
}

/** A value in the doc: as text, or linked when it's a doc or a task (and lists of them, one link each). */
function valueHtml(value: Value): string {
  const ref = refOf(value);
  if (ref && currentResolver) {
    const link = "task" in ref ? parseLink(`task:${ref.task}`, false, 0, 0) : parseLink(ref.doc, false, 0, 0);
    if (link) return linkHtml({ ...link, alias: format(value) }, currentResolver);
  }
  if (Array.isArray(value) && value.some((v) => refOf(v))) return value.map(valueHtml).join(", ");
  return escapeHtml(format(value));
}

/** A link's or picture's address with what its {{ }} came to (markdown-it has percent-encoded the marks by now). */
function addressWithValues(url: string): string {
  const logic = currentLogic;
  if (!logic) return url;
  return url.replace(/(?:\uE000|%EE%80%80)(\d+)(?:\uE000|%EE%80%80)/g, (_, n: string) => {
    const mark = logic.marks[Number(n)];
    return mark?.kind === "value" ? encodeURI(format(mark.value)) : "";
  });
}

/**
 * A [[link]]'s text with what its {{ }} came to. Null while one is still loading or went wrong, so the link shows as
 * text with the mark (loading, or the error) in it, and becomes a link when the doc is drawn again with the value.
 */
function linkWithValues(inner: string): string | null {
  const logic = currentLogic;
  if (!logic) return inner;
  let ok = true;
  const text = inner.replace(MARK_PATTERN, (_, n: string) => {
    const mark = logic.marks[Number(n)];
    if (mark?.kind !== "value") ok = false;
    return mark?.kind === "value" ? format(mark.value).replace(/[[\]\n]/g, " ") : "";
  });
  return ok ? text : null;
}

// [[Doc]], [[Folder/Doc#Heading|text]], ![[embed]], [[comment:id]], [[task:KEY]], ![[metric:Name@7d]],
// ![[snapshot:id]], ![[table:...]] and ![[schema:...]]. Runs before markdown's own links.
md.inline.ruler.before("link", "wikilink", (state: StateInline, silent: boolean) => {
  const src = state.src.slice(state.pos);
  const m = /^(!)?\[\[([^[\]\n]+?)\]\]/.exec(src);
  if (!m) return false;
  // What {{ }} came to inside the link is part of it: ![[countdown:{{ launch }}|{{ name }}]], [[{{ doc }}]].
  const inner = linkWithValues(m[2]!);
  const link = inner === null ? null : parseLink(inner, Boolean(m[1]), 0, m[0].length);
  if (!link) return false;
  if (!silent) state.push("wikilink", "", 0).meta = { link, raw: `${m[1] ?? ""}[[${inner}]]` };
  state.pos += m[0].length;
  return true;
});

// <@id>: an @mention, shown as the person's name. Before autolinks, which would otherwise see "<…>".
md.inline.ruler.before("autolink", "mention", (state: StateInline, silent: boolean) => {
  const m = /^<@([0-9a-fA-F-]{36})>/.exec(state.src.slice(state.pos));
  if (!m) return false;
  if (!silent) state.push("mention", "", 0).meta = { id: m[1]!.toLowerCase() };
  state.pos += m[0].length;
  return true;
});

md.renderer.rules.mention = (tokens, idx) => {
  const { id } = tokens[idx]!.meta as { id: string };
  const person = currentResolver?.person?.(id);
  return `<span class="doc-mention" title="${escapeHtml(person?.fullName ?? "")}">@${escapeHtml(person?.displayName ?? "someone")}</span>`;
};

// #tag at the start of the text or after a space; not all digits (headings are block-level, so never reach here).
md.inline.ruler.push("doctag", (state: StateInline, silent: boolean) => {
  if (state.src[state.pos] !== "#") return false;
  const before = state.pos > 0 ? state.src[state.pos - 1]! : " ";
  if (!/\s/.test(before)) return false;
  const m = /^#([\p{L}\p{N}_/-]*[\p{L}_][\p{L}\p{N}_/-]*)/u.exec(state.src.slice(state.pos));
  if (!m) return false;
  if (!silent) state.push("doctag", "", 0).meta = { tag: m[1]!.toLowerCase(), raw: m[0] };
  state.pos += m[0].length;
  return true;
});

// Links that leave the site open in a new tab.
md.renderer.rules.link_open = (tokens, idx, options, _env, self) => {
  let href = String(tokens[idx]!.attrGet("href") ?? "");
  if (/\uE000|%EE%80%80/.test(href)) {
    // [text]({{ doc.url }}): the address it comes to, if that's a safe one.
    href = safeUrl(addressWithValues(href), false) ?? "#";
    tokens[idx]!.attrSet("href", href);
  }
  if (/^https?:/i.test(href) && !href.startsWith(location.origin)) {
    tokens[idx]!.attrSet("target", "_blank");
    tokens[idx]!.attrSet("rel", "noopener noreferrer");
  }
  return self.renderToken(tokens, idx, options);
};

md.renderer.rules.image = (tokens, idx) => {
  const token = tokens[idx]!;
  let src = safeUrl(addressWithValues(String(token.attrGet("src") ?? "")), true);
  const own = src && currentResolver?.picture ? PICTURE_URL.exec(src) : null;
  if (own && src?.startsWith("/")) src = currentResolver!.picture!(own[1]!, own[2]!);
  const alt = (token.children ? md.renderer.renderInlineAsText(token.children, md.options, {}) : token.content).replace(
    MARK_PATTERN,
    (_, n: string) => {
      const mark = currentLogic?.marks[Number(n)];
      return mark?.kind === "value" ? format(mark.value) : "";
    },
  );
  return src
    ? `<img src="${escapeHtml(src)}" alt="${escapeHtml(alt)}" loading="lazy" referrerpolicy="no-referrer">`
    : escapeHtml(alt);
};

md.renderer.rules.doctag = (tokens, idx) => {
  const { tag, raw } = tokens[idx]!.meta as { tag: string; raw: string };
  if (currentResolver?.guest) return escapeHtml(raw);
  return `<a class="doc-tag" href="#" data-tag="${escapeHtml(tag)}">${escapeHtml(raw)}</a>`;
};

/** A [[link]] as HTML: to a doc, a task, a comment, a chart or a table, or a doc that isn't there yet. */
function linkHtml(link: WikiLink, resolver: LinkResolver, raw = ""): string {
  const special = specialLink(link, raw, resolver);
  if (special !== null) return special;
  const shown = link.alias ?? (link.heading ? `${link.target} › ${link.heading}` : link.target!);
  const target = resolver.doc(link);
  if (!target && resolver.guest) return `<span class="doc-wikilink-text">${escapeHtml(shown)}</span>`;
  if (link.embed && target?.board && !resolver.guest) {
    // The link until the picture is drawn (and if it can't be).
    return `<span class="doc-board-embed" data-board-id="${escapeHtml(target.board)}" data-title="${escapeHtml(shown)}"><a class="doc-wikilink" href="${escapeHtml(target.href)}">${escapeHtml(shown)}</a></span>`;
  }
  if (link.embed && target?.embed && !resolver.guest) {
    // The link until the doc's text is shown (and if it can't be).
    return `<span class="doc-doc-embed" data-embed-id="${escapeHtml(target.embed)}" data-title="${escapeHtml(shown)}"${
      target.elsewhere ? ` data-elsewhere="${escapeHtml(target.elsewhere)}"` : ""
    }><a class="doc-wikilink" href="${escapeHtml(target.href)}">${escapeHtml(shown)}</a></span>`;
  }
  if (target?.elsewhere) {
    return `<a class="doc-wikilink doc-wikilink-elsewhere" href="${escapeHtml(target.href)}" title="${escapeHtml(`In ${target.elsewhere}`)}">${escapeHtml(shown)}</a>`;
  }
  return target
    ? `<a class="doc-wikilink" href="${escapeHtml(target.href)}">${escapeHtml(shown)}</a>`
    : `<a class="doc-wikilink unresolved" href="#" data-create="${escapeHtml(link.target!)}" title="Create this doc">${escapeHtml(shown)}</a>`;
}

md.renderer.rules.wikilink = (tokens, idx) => {
  const { link, raw } = tokens[idx]!.meta as { link: WikiLink; raw: string };
  return currentResolver ? linkHtml(link, currentResolver, raw) : "";
};

export function renderMarkdown(text: string, resolver: LinkResolver): string {
  currentResolver = resolver;
  const logic = hasLogic(text)
    ? applyLogic(text, {
        sources: resolver.guest ? undefined : resolver.sources,
        noSources: resolver.noSources ?? (resolver.guest ? "Pinmeld data isn't shown on shared links." : undefined),
      })
    : null;
  currentLogic = logic;
  try {
    const env: Env = { sourceLines: resolver.sourceLines, logic };
    return md.render(logic ? logic.text : text, env);
  } finally {
    currentLogic = null;
  }
}

/** ![[table:...]] and ![[schema:...]]: a placeholder the viewer draws the table or diagram in; for guests, what it is. */
function schemaEmbed(link: WikiLink, guest: boolean): string {
  const ref = link.schemaRef!;
  const shown = escapeHtml(link.alias ?? (ref.table ? `${ref.source} ${ref.table}` : ref.source));
  // Structure of a data source is for people in the space: guests see what it is.
  if (guest)
    return `<span class="doc-wikilink-text">${shown} (${ref.kind === "table" ? "table" : "schema diagram"})</span>`;
  return `<span class="doc-schema-embed" data-kind="${ref.kind}" data-source="${escapeHtml(ref.source)}" data-table="${escapeHtml(ref.table ?? "")}" data-hops="${ref.hops}">${shown}</span>`;
}

/** Charts, comments, Figma frames, feeds, videos and tasks: links that aren't to docs. Null for a link to a doc. */
function specialLink(link: WikiLink, raw: string, resolver: LinkResolver): string | null {
  const guest = Boolean(resolver.guest);
  if (link.metric) {
    const shown = escapeHtml(link.alias ?? link.metric);
    // Live charts are only for people in the space: guests see what it is.
    if (guest) return `<span class="doc-wikilink-text">${shown} (chart)</span>`;
    return `<span class="doc-metric-embed" data-metric="${escapeHtml(link.metric)}" data-range="${escapeHtml(link.range ?? "")}" data-raw="${escapeHtml(raw)}">${shown}</span>`;
  }
  if (link.schemaRef) return schemaEmbed(link, guest);
  if (link.snapshotId) {
    return `<span class="doc-metric-embed" data-snapshot-id="${escapeHtml(link.snapshotId)}">${escapeHtml(link.alias ?? "Chart")}</span>`;
  }
  if (link.commentId) {
    if (guest) return "";
    return `<span class="doc-comment-embed" data-comment-id="${escapeHtml(link.commentId)}">${escapeHtml(link.alias ?? "Comment")}</span>`;
  }
  if (link.figma) return figmaLink(link, link.figma);
  if (link.feed) return feedLink(link, link.feed, guest);
  if (link.countdown) return countdownHtml(link, link.countdown);
  if (link.video) return videoLink(link, link.video, resolver);
  if (link.taskKey) return taskLink(link.taskKey, link.alias, guest);
  return null;
}

/** [[task:KEY]] as a link the page fills in with the task; plain text for guests. */
function taskLink(key: string, alias: string | null, guest: boolean): string {
  if (guest) return `<span class="doc-wikilink-text">${escapeHtml(alias ?? key)}</span>`;
  return `<a class="doc-task-link" href="#" data-task-key="${escapeHtml(key)}">${escapeHtml(alias ?? key)}</a>`;
}

/** [[figma:…]] as a link to the frame; ![[figma:…]] as a placeholder the page draws the frame into (the link until then). */
function figmaLink(link: WikiLink, ref: FigmaRef): string {
  const shown = link.alias ?? "Figma frame";
  const anchor = `<a class="doc-figma-link" href="${escapeHtml(figmaUrl(ref))}" target="_blank" rel="noopener noreferrer">${escapeHtml(shown)}</a>`;
  if (!link.embed) return anchor;
  return `<span class="doc-figma-embed" data-figma-file="${escapeHtml(ref.fileKey)}" data-figma-node="${escapeHtml(ref.nodeId)}" data-title="${escapeHtml(shown)}">${anchor}</span>`;
}

/**
 * [[feed:…]] as a link to the feed; ![[feed:…]] as a placeholder the page fills with its entries (the link until then).
 * Guests see the link: the server reads feeds only for people in the organisation.
 */
function feedLink(link: WikiLink, ref: FeedRef, guest: boolean): string {
  const shown = link.alias ?? ref.url;
  const anchor = `<a class="doc-feed-link" href="${escapeHtml(ref.url)}" target="_blank" rel="noopener noreferrer">${escapeHtml(shown)}</a>`;
  if (!link.embed || guest) return anchor;
  return `<span class="doc-feed-embed" data-feed-url="${escapeHtml(ref.url)}" data-feed-count="${ref.count}"${
    link.alias ? ` data-title="${escapeHtml(link.alias)}"` : ""
  }>${anchor}</span>`;
}

/**
 * [[countdown:…]] in the line, ![[countdown:…]] as a box: the date as text, which countdown.ts turns into the time left
 * and keeps ticking. Guests see it too: it's only a date. Exports and pages without scripts keep the text.
 */
function countdownHtml(link: WikiLink, ref: CountdownRef): string {
  const title = link.alias ? ` data-title="${escapeHtml(link.alias)}"` : "";
  const text = link.alias ? `${link.alias}: ${ref.shown}` : `Countdown to ${ref.shown}`;
  return `<span class="doc-countdown${link.embed ? " doc-countdown-block" : ""}" data-countdown-at="${escapeHtml(ref.at)}"${
    ref.shown.includes(" ") ? "" : " data-date-only"
  }${title}>${escapeHtml(text)}</span>`;
}

/**
 * [[video:…]] as a link to the video; ![[video:…]] as a placeholder videos.ts puts its player in (the link until then).
 * Guests can play it too.
 */
function videoLink(link: WikiLink, ref: VideoRef, resolver: LinkResolver): string {
  const own = ref.own && resolver.video ? resolver.video(ref.own.docId, ref.own.videoId) : null;
  const anchor = `<a class="doc-video-link" href="${escapeHtml(own ?? ref.url)}" target="_blank" rel="noopener noreferrer">${escapeHtml(link.alias ?? videoName(ref))}</a>`;
  if (!link.embed) return anchor;
  return `<span class="doc-video" data-video="${ref.kind}" data-src="${escapeHtml(own ?? ref.src)}"${
    ref.thumb ? ` data-thumb="${escapeHtml(ref.thumb)}"` : ""
  }${link.alias ? ` data-title="${escapeHtml(link.alias)}"` : ""}>${anchor}</span>`;
}

function safeUrl(url: string, image: boolean): string | null {
  const trimmed = url.trim();
  if (/^(https?:|mailto:)/i.test(trimmed) && !(image && /^mailto:/i.test(trimmed))) return trimmed;
  if (image && /^data:image\/(png|gif|jpe?g|webp);/i.test(trimmed)) return trimmed;
  if (/^(\/(?!\/)|#)/.test(trimmed)) return trimmed;
  return null;
}

export function escapeHtml(text: string): string {
  return text.replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]!);
}

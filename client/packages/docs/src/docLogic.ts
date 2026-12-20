/**
 * A doc's logic: values in a header at the top, ```json data=name blocks, {{ expressions }} in the text, and
 * {% if %} and {% for %} blocks. Like Liquid, it's deliberately not a programming language: loops only walk lists that
 * already exist, nothing can call itself or set anything, and there are caps on loops and output, so working out a doc
 * always finishes, quickly. Data from Pinmeld (docs, kanban tasks, board cards) comes from `sources`, fetched as the
 * person reading, so it never shows anyone what they couldn't open themselves.
 *
 * ```
 * ---
 * plan: pro
 * seats: 12
 * ---
 * {% if plan == "pro" %}
 * You get single sign-on, for {{ seats * 8 }} a month.
 * {% endif %}
 * {% for task in tasks("Website") limit: 5 %}
 * - {{ task }}: {{ task.status }}
 * {% else %}
 * Nothing on the Website kanban.
 * {% endfor %}
 * ```
 *
 * The result is Markdown with markers where {{ }} were (rendered by reading.ts) and a map from each of its lines to the
 * doc's line it came from, for the reading view's pointers and checkboxes.
 */

import {
  type Context,
  evaluate,
  isoDate,
  LogicError,
  type LogicSources,
  MAX_WORK,
  Pending,
  type Scope,
  spendOn,
  truthy,
  typeName,
  type Value,
} from "./docExpressions";

/** Times round all of a doc's loops together. */
export const MAX_ITERATIONS = 1_000;
/** Lines a doc may come to, once its loops have run. */
const MAX_LINES = 20_000;
/** Blocks inside blocks, and lists inside lists in data: past this, working them out could run out of stack. */
export const MAX_DEPTH = 100;
/** Biggest ```json data block read. */
const MAX_DATA = 256 * 1024;

/* ------------------------------------------------------------------ the header: "---", "key: value" lines, "---" */

const KEY = /^([A-Za-z_][A-Za-z0-9_]*)[ \t]*:(.*)$/;

export interface Header {
  vars: Record<string, Value>;
  /** Lines the header takes, both --- included. */
  lines: number;
}

/**
 * The header at the top of a doc, if it has one: "---" on the first line, then only "key: value" lines (and blank lines
 * and # comments), then "---". Values are numbers, true/false, "quoted text", [lists], or else the text as it is.
 */
export function parseHeader(text: string): Header | null {
  const lines = text.split("\n");
  if (lines[0]?.trimEnd() !== "---") return null;
  const vars: Record<string, Value> = {};
  for (let i = 1; i < lines.length; i++) {
    const line = lines[i]!.trimEnd();
    if (line === "---") return i > 1 ? { vars, lines: i + 1 } : null;
    if (line.trim() === "" || line.trimStart().startsWith("#")) continue;
    const m = KEY.exec(line);
    if (!m) return null;
    vars[m[1]!] = headerValue(m[2]!.trim());
  }
  return null;
}

function headerValue(raw: string): Value {
  if (raw === "") return null;
  // A literal (5, -2.5, "text", [1, 2], true): worked out. Anything else, even "1 + 1", is the text as written.
  if (/^(-?\d+(\.\d+)?$|"|'|\[|true$|false$|null$)/.test(raw)) {
    try {
      return evaluate(raw, () => undefined);
    } catch {
      // not a literal after all
    }
  }
  return raw;
}

/* ------------------------------------------------------------------ the doc's blocks */

const TAG_LINE = /^[ \t]*\{%-?[ \t]*([a-z]+)\b(.*?)-?%\}[ \t]*$/;
const FENCE_OPEN = /^ {0,3}(`{3,}|~{3,})(.*)$/;
const DATA_INFO = /^json\s+data=([A-Za-z_][A-Za-z0-9_]*)\s*$/;

type Node =
  | { kind: "text"; line: number; code: boolean }
  | { kind: "error"; line: number; message: string }
  | { kind: "if"; line: number; branches: { line: number; condition: string | null; body: Node[] }[] }
  | {
      kind: "for";
      line: number;
      name: string;
      list: string;
      limit: string | null;
      offset: string | null;
      reversed: boolean;
      body: Node[];
      empty: Node[] | null;
    }
  | { kind: "bad-for"; line: number; message: string; body: Node[] };

type Open = Extract<Node, { kind: "if" | "for" | "bad-for" }>;

/** On trimmed text: the list starts at its first non-space. */
const FOR = /^([A-Za-z_][A-Za-z0-9_]*)\s+in\s+(\S.*)$/;

/** Splits "x in list limit: 5 offset: 2 reversed" into its parts. */
function parseFor(rest: string): Omit<Extract<Node, { kind: "for" }>, "kind" | "line" | "body" | "empty"> | string {
  let text = rest.trim();
  let reversed = false;
  let limit: string | null = null;
  let offset: string | null = null;
  // Options come last; peel them off the end.
  for (;;) {
    // Matched on trimmed text from one space before the word, so a long run of spaces isn't tried from each of them.
    const opt = /\s(limit|offset)\s*:\s*([^\s:]+)$/.exec(text);
    const rev = /\sreversed$/.exec(text);
    if (opt) {
      if (opt[1] === "limit") limit = opt[2]!;
      else offset = opt[2]!;
      text = text.slice(0, opt.index).trimEnd();
    } else if (rev) {
      reversed = true;
      text = text.slice(0, rev.index).trimEnd();
    } else break;
  }
  const m = FOR.exec(text);
  if (!m) return "{% for %} is written {% for item in list %}.";
  if (["true", "false", "null", "loop", "and", "or", "not", "in"].includes(m[1]!))
    return `“${m[1]}” can't be the name of a loop's item.`;
  return { name: m[1]!, list: m[2]!, limit, offset, reversed };
}

interface Parsed {
  nodes: Node[];
  header: Header | null;
  data: Record<string, Value>;
  /** Why a ```json data block couldn't be read, by its name. */
  dataErrors: Record<string, string>;
}

function parse(lines: string[]): Parsed {
  const header = parseHeader(lines.join("\n"));
  const data: Record<string, Value> = {};
  const dataErrors: Record<string, string> = {};
  const root: Node[] = [];
  const stack: { node: Open; body: Node[] }[] = [];
  const body = () => (stack.length ? stack[stack.length - 1]!.body : root);
  const top = () => stack[stack.length - 1];
  let fence: { mark: string; data: string | null; from: number } | null = null;

  for (let i = header?.lines ?? 0; i < lines.length; i++) {
    const line = lines[i]!;
    if (fence) {
      body().push({ kind: "text", line: i, code: true });
      if (new RegExp(`^ {0,3}${fence.mark[0]}{${fence.mark.length},}[ \\t]*$`).test(line)) {
        if (fence.data) readData(fence.data, lines.slice(fence.from + 1, i).join("\n"), data, dataErrors);
        fence = null;
      }
      continue;
    }
    const open = FENCE_OPEN.exec(line);
    if (open && !(open[1]![0] === "`" && open[2]!.includes("`"))) {
      fence = { mark: open[1]!, data: DATA_INFO.exec(open[2]!.trim())?.[1] ?? null, from: i };
      body().push({ kind: "text", line: i, code: true });
      continue;
    }
    const m = TAG_LINE.exec(line);
    if (!m) {
      body().push({ kind: "text", line: i, code: false });
      continue;
    }
    const word = m[1]!;
    const rest = m[2]!.trim();
    const current = top();
    const error = (message: string) => body().push({ kind: "error", line: i, message });
    switch (word) {
      case "if": {
        const node: Open = { kind: "if", line: i, branches: [{ line: i, condition: rest, body: [] }] };
        body().push(node);
        stack.push({ node, body: node.branches[0]!.body });
        if (!rest) error('{% if %} needs a condition, like {% if plan == "pro" %}.');
        break;
      }
      case "elif":
      case "elsif":
      case "else": {
        if (current?.node.kind === "for" && word === "else") {
          if (current.node.empty) error("A {% for %} has one {% else %} at most.");
          else {
            current.node.empty = [];
            current.body = current.node.empty;
          }
          if (rest) error("{% else %} takes no condition.");
          break;
        }
        if (current?.node.kind !== "if") {
          error(`{% ${word} %} without an {% if %} above it.`);
          break;
        }
        const last = current.node.branches[current.node.branches.length - 1]!;
        if (last.condition === null) {
          error(`{% ${word} %} after the {% else %} of its {% if %}.`);
          break;
        }
        if (word === "else" && rest) error("{% else %} takes no condition: did you mean {% elif … %}?");
        if (word !== "else" && !rest) error(`{% ${word} %} needs a condition.`);
        const branch = { line: i, condition: word === "else" ? null : rest, body: [] as Node[] };
        current.node.branches.push(branch);
        current.body = branch.body;
        break;
      }
      case "endif":
      case "endfor": {
        const kind = word === "endif" ? "if" : "for";
        if (!current || (current.node.kind === "bad-for" ? "for" : current.node.kind) !== kind) {
          error(
            current
              ? `{% ${word} %} where the {% ${current.node.kind === "if" ? "if" : "for"} %} on line ${current.node.line + 1} needs its {% end${current.node.kind === "if" ? "if" : "for"} %}.`
              : `{% ${word} %} without a {% ${kind} %} above it.`,
          );
          break;
        }
        stack.pop();
        if (rest) error(`{% ${word} %} takes nothing after it.`);
        break;
      }
      case "for": {
        const parsed = parseFor(rest);
        const node: Open =
          typeof parsed === "string"
            ? { kind: "bad-for", line: i, message: parsed, body: [] }
            : { kind: "for", line: i, ...parsed, body: [], empty: null };
        body().push(node);
        stack.push({ node, body: node.body });
        break;
      }
      default:
        // {% something %} that isn't ours: left as text, so it shows.
        body().push({ kind: "text", line: i, code: false });
    }
  }
  for (const open of stack.reverse()) {
    const word = open.node.kind === "if" ? "if" : "for";
    open.body.push({
      kind: "error",
      line: lines.length - 1,
      message: `The {% ${word} %} on line ${open.node.line + 1} has no {% end${word} %}.`,
    });
  }
  return { nodes: root, header, data, dataErrors };
}

/** Goes down a level at a time rather than calling itself, so the depth it's checking can't break it. */
function deeperThan(value: Value, max: number): boolean {
  let level: Value[] = [value];
  for (let depth = 0; level.length > 0; depth++) {
    if (depth > max) return true;
    level = level.flatMap((v) => (v !== null && typeof v === "object" ? Object.values(v) : []));
  }
  return false;
}

function readData(name: string, text: string, data: Record<string, Value>, errors: Record<string, string>) {
  if (text.length > MAX_DATA) {
    errors[name] = `Too big: data blocks can be at most ${MAX_DATA / 1024} KB.`;
    return;
  }
  try {
    const value = JSON.parse(text) as Value;
    if (deeperThan(value, MAX_DEPTH))
      errors[name] = `Too deep: at most ${MAX_DEPTH} lists or objects inside each other.`;
    else data[name] = value;
  } catch (e) {
    errors[name] = `Not valid JSON: ${(e as Error).message}`;
  }
}

/* ------------------------------------------------------------------ working the blocks out */

/** What a {{ }} came to, for the renderer: a marker in the text points at one of these. */
export type Mark =
  | { kind: "value"; raw: string; value: Value }
  | { kind: "error"; raw: string; message: string }
  | { kind: "pending"; raw: string };

/** Around a mark's number in the text. A private-use character: never typed by people. */
export const MARK = "";
export const MARK_PATTERN = /(\d+)/g;

export interface Applied {
  /** The Markdown to render, with marks. */
  text: string;
  /** For each of its lines, the doc's line it came from. */
  source: number[];
  /** Its lines a loop made (repeats of one line of the doc). */
  looped: boolean[];
  marks: Mark[];
  vars: Record<string, Value>;
  dataErrors: Record<string, string>;
}

export interface LogicOptions {
  sources?: LogicSources | undefined;
  /** Why `sources` is missing, for anyone who uses them. */
  noSources?: string | undefined;
  now?: Date;
}

/** Quick check: does the doc use any of this at all? (Most don't; they skip the work.) */
export function hasLogic(text: string): boolean {
  return text.startsWith("---") || text.includes("{{") || text.includes("{%") || /json\s+data=/.test(text);
}

/** Works out a doc's logic. See the top of the file. */
export function applyLogic(text: string, options: LogicOptions = {}): Applied {
  const lines = text.split("\n");
  const parsed = parse(lines);
  const vars: Record<string, Value> = { ...builtIns(options.now), ...parsed.data, ...parsed.header?.vars };
  const out: Applied = { text: "", source: [], looped: [], marks: [], vars, dataErrors: parsed.dataErrors };
  const outLines: string[] = [];
  const ctx: Context = {
    sources: options.sources,
    noSources: options.noSources ?? "Pinmeld data isn't available here.",
    now: options.now,
    work: { left: MAX_WORK },
  };
  let iterations = 0;
  /** Set once the loops have gone round too many times: every loop stops. */
  let stopped = false;
  let full = false;

  const mark = (m: Mark) => `${MARK}${out.marks.push(m) - 1}${MARK}`;
  const push = (line: string, src: number, looped: boolean) => {
    if (full) return;
    if (outLines.length >= MAX_LINES) {
      full = true;
      outLines.push(
        mark({ kind: "error", raw: "", message: `This doc stops here: it came to over ${MAX_LINES} lines.` }),
      );
      out.source.push(src);
      out.looped.push(looped);
      return;
    }
    outLines.push(line);
    out.source.push(src);
    out.looped.push(looped);
  };
  const markLine = (line: number, m: Mark, looped: boolean) => {
    const indent = /^[ \t]*/.exec(lines[line] ?? "")![0];
    push(indent + mark(m), line, looped);
  };
  const markFor = (raw: string, e: unknown): Mark =>
    e instanceof Pending
      ? { kind: "pending", raw }
      : { kind: "error", raw, message: e instanceof LogicError ? e.message : `Something went wrong: ${String(e)}` };

  /** Replaces each {{ expression }} (not \{{) in a line with a mark; a {% %} in the middle of a line is an error. */
  const substitute = (line: string, scope: Scope): string =>
    // An expression or tag ends before the next one starts, so a line of unclosed {{ is read in one pass.
    line.replace(
      /(\\?)(\{\{((?:(?!\{\{|\}\})[^\n])*)\}\}|\{%((?:(?!\{%|%\})[^\n])*)%\})/g,
      (whole, escaped: string, _t, expr?: string, tag?: string) => {
        if (escaped) return whole;
        if (tag !== undefined) return mark({ kind: "error", raw: whole, message: "{% %} goes on a line of its own." });
        try {
          const value = evaluate(expr!, scope, ctx);
          spendOn(ctx, value);
          return mark({ kind: "value", raw: whole, value });
        } catch (e) {
          return mark(markFor(whole, e));
        }
      },
    );

  const run = (nodes: Node[], scope: Scope, looped: boolean, depth = 0) => {
    for (const node of nodes) {
      if (full) return;
      if (depth > MAX_DEPTH) {
        const message = `Too deep: at most ${MAX_DEPTH} blocks inside each other.`;
        return markLine(node.line, { kind: "error", raw: lines[node.line]!.trim(), message }, looped);
      }
      switch (node.kind) {
        case "text":
          push(node.code ? lines[node.line]! : substitute(lines[node.line]!, scope), node.line, looped);
          break;
        case "error":
          markLine(node.line, { kind: "error", raw: lines[node.line]!.trim(), message: node.message }, looped);
          break;
        case "if": {
          for (const branch of node.branches) {
            if (branch.condition === null) {
              run(branch.body, scope, looped, depth + 1);
              break;
            }
            let ok: boolean;
            try {
              ok = truthy(evaluate(branch.condition, scope, ctx));
            } catch (e) {
              // Can't tell which branch: show none, and say why where the condition is.
              markLine(branch.line, markFor(lines[branch.line]!.trim(), e), looped);
              break;
            }
            if (ok) {
              run(branch.body, scope, looped, depth + 1);
              break;
            }
          }
          break;
        }
        case "bad-for":
          markLine(node.line, { kind: "error", raw: lines[node.line]!.trim(), message: node.message }, looped);
          break;
        case "for": {
          let items: Value[];
          try {
            items = loopItems(node, scope, ctx);
          } catch (e) {
            markLine(node.line, markFor(lines[node.line]!.trim(), e), looped);
            break;
          }
          if (items.length === 0) {
            if (node.empty) run(node.empty, scope, looped, depth + 1);
            break;
          }
          for (let i = 0; i < items.length; i++) {
            if (stopped) return;
            if (++iterations > MAX_ITERATIONS) {
              stopped = true;
              markLine(
                node.line,
                {
                  kind: "error",
                  raw: lines[node.line]!.trim(),
                  message: `Loops stop after ${MAX_ITERATIONS} times round in all; add a limit: to show fewer.`,
                },
                looped,
              );
              return;
            }
            const loop: Value = {
              index: i + 1,
              index0: i,
              first: i === 0,
              last: i === items.length - 1,
              length: items.length,
            };
            const item = items[i]!;
            const inner: Scope = (name) => (name === node.name ? item : name === "loop" ? loop : scope(name));
            run(node.body, inner, true, depth + 1);
          }
          break;
        }
        default:
          node satisfies never;
      }
    }
  };

  // Header lines aren't shown, so they aren't in the output at all.
  run(parsed.nodes, (name) => (Object.hasOwn(vars, name) ? vars[name] : undefined), false);
  out.text = outLines.join("\n");
  return out;
}

function loopItems(node: Extract<Node, { kind: "for" }>, scope: Scope, ctx: Context): Value[] {
  const list = evaluate(node.list, scope, ctx);
  let items: Value[];
  if (Array.isArray(list)) items = list;
  else if (list === null) items = [];
  else if (typeof list === "object") items = Object.entries(list).map(([key, value]) => ({ key, value }) as Value);
  else throw new LogicError(`{% for %} needs a list, and ${node.list.trim()} is ${typeName(list)}.`);
  const count = (expr: string | null, what: string): number | null => {
    if (expr === null) return null;
    const n = evaluate(expr, scope, ctx);
    if (typeof n !== "number" || n < 0) throw new LogicError(`${what}: needs a number of 0 or more.`);
    return Math.floor(n);
  };
  const offset = count(node.offset, "offset") ?? 0;
  const limit = count(node.limit, "limit");
  items = items.slice(offset, limit === null ? undefined : offset + limit);
  return node.reversed ? [...items].reverse() : items;
}

/** What every doc can use: today's date, as 2026-12-13, so it compares with dates written the same way. */
export function builtIns(now = new Date()): Record<string, Value> {
  return { today: isoDate(now) };
}

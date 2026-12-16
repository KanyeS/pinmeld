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

export type Value = null | boolean | number | string | Value[] | { [key: string]: Value };
export type Scope = (name: string) => Value | undefined;

export class LogicError extends Error {}
/** Thrown by a source whose data is still on its way; the doc is drawn again when it arrives. */
export class Pending extends Error {}

/** What a doc can read from Pinmeld. Left out (share links, exports), the functions that need it say so. */
export interface LogicSources {
  /** Every doc, board and kanban the reader can open. */
  docs(): Value[];
  /** Tasks on the kanban with this title or path; with none, every open task in the organisation. */
  tasks(kanban?: string): Value[];
  /** The cards on the board with this title or path. */
  board(name: string): Value[];
}

/** Where a value links to, when {{ }} shows it: a doc (by its path) or a task (by its key). Not a field people see. */
export type Ref = { doc: string } | { task: string };
const refs = new WeakMap<object, Ref>();

/** Marks a value (a doc, a task, a card) as linking somewhere, so {{ it }} is shown as a link. */
export function withRef<T extends object>(value: T, ref: Ref): T {
  refs.set(value, ref);
  return value;
}

export function refOf(value: Value): Ref | undefined {
  return value !== null && typeof value === "object" ? refs.get(value) : undefined;
}

/** Longest expression worked out. */
const MAX_EXPRESSION = 500;
/** Longest text an expression may make. */
const MAX_STRING = 10_000;
/** Times round all of a doc's loops together. */
export const MAX_ITERATIONS = 1_000;
/** Lines a doc may come to, once its loops have run. */
const MAX_LINES = 20_000;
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

function readData(name: string, text: string, data: Record<string, Value>, errors: Record<string, string>) {
  if (text.length > MAX_DATA) {
    errors[name] = `Too big: data blocks can be at most ${MAX_DATA / 1024} KB.`;
    return;
  }
  try {
    data[name] = JSON.parse(text) as Value;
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
  sources?: LogicSources;
  /** Why `sources` is missing, for anyone who uses them. */
  noSources?: string;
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
          return mark({ kind: "value", raw: whole, value: evaluate(expr!, scope, ctx) });
        } catch (e) {
          return mark(markFor(whole, e));
        }
      },
    );

  const run = (nodes: Node[], scope: Scope, looped: boolean) => {
    for (const node of nodes) {
      if (full) return;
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
              run(branch.body, scope, looped);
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
              run(branch.body, scope, looped);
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
            if (node.empty) run(node.empty, scope, looped);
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
            run(node.body, inner, true);
          }
          break;
        }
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

export function isoDate(d: Date): string {
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

/* ------------------------------------------------------------------ expressions */

interface Context {
  sources?: LogicSources;
  noSources: string;
  now?: Date;
}

type Token =
  | { kind: "num"; value: number }
  | { kind: "str"; value: string }
  | { kind: "name"; value: string }
  | { kind: "op"; value: string };

const OPS = [
  "==",
  "!=",
  "<=",
  ">=",
  "&&",
  "||",
  "<",
  ">",
  "+",
  "-",
  "*",
  "/",
  "%",
  "!",
  "?",
  ":",
  "(",
  ")",
  "[",
  "]",
  ",",
  ".",
];

function tokenize(src: string): Token[] {
  const tokens: Token[] = [];
  let i = 0;
  while (i < src.length) {
    const c = src[i]!;
    if (/\s/.test(c)) {
      i++;
      continue;
    }
    const num = /^\d+(?:\.\d+)?/.exec(src.slice(i));
    if (num) {
      tokens.push({ kind: "num", value: Number(num[0]) });
      i += num[0].length;
      continue;
    }
    if (c === '"' || c === "'") {
      let value = "";
      let j = i + 1;
      for (; j < src.length && src[j] !== c; j++) value += src[j] === "\\" && j + 1 < src.length ? src[++j] : src[j];
      if (j >= src.length) throw new LogicError(`The text starting ${c}${value.slice(0, 12)} has no closing ${c}.`);
      tokens.push({ kind: "str", value });
      i = j + 1;
      continue;
    }
    const name = /^[A-Za-z_][A-Za-z0-9_]*/.exec(src.slice(i));
    if (name) {
      tokens.push({ kind: "name", value: name[0] });
      i += name[0].length;
      continue;
    }
    if (c === "=" && src[i + 1] !== "=") throw new LogicError("Use == to compare.");
    const op = OPS.find((o) => src.startsWith(o, i));
    if (!op) throw new LogicError(`Unexpected “${c}”.`);
    tokens.push({ kind: "op", value: op });
    i += op.length;
  }
  return tokens;
}

type Lazy = () => Value;

/**
 * Works out an expression: numbers, "text", true/false/null, [lists], names (the header's values, data blocks, a loop's
 * item), .fields and [indexes], + - * / %, == != < <= > >= in, and/or/not (&& || !), a ? b : c, brackets and the
 * functions in FUNCTIONS. Only what's needed is worked out: `a and b` doesn't look at b when a is false.
 */
export function evaluate(
  src: string,
  scope: Scope,
  ctx: Context = { noSources: "Pinmeld data isn't available here." },
): Value {
  if (src.length > MAX_EXPRESSION) throw new LogicError(`Too long (over ${MAX_EXPRESSION} characters).`);
  const tokens = tokenize(src);
  let pos = 0;
  const is = (value: string): boolean => {
    const t = tokens[pos];
    return t !== undefined && (t.kind === "op" || t.kind === "name") && t.value === value;
  };
  const take = (value: string): boolean => {
    if (!is(value)) return false;
    pos++;
    return true;
  };
  const expect = (value: string) => {
    if (!take(value))
      throw new LogicError(`Expected “${value}”${tokens[pos] ? ` before “${show(tokens[pos]!)}”` : " at the end"}.`);
  };

  const ternary = (): Lazy => {
    const cond = or();
    if (!take("?")) return cond;
    const yes = ternary();
    expect(":");
    const no = ternary();
    return () => (truthy(cond()) ? yes() : no());
  };
  const or = (): Lazy => {
    let left = and();
    while (take("or") || take("||")) {
      const l = left;
      const r = and();
      left = () => {
        const a = l();
        return truthy(a) ? a : r();
      };
    }
    return left;
  };
  const and = (): Lazy => {
    let left = not();
    while (take("and") || take("&&")) {
      const l = left;
      const r = not();
      left = () => {
        const a = l();
        return truthy(a) ? r() : a;
      };
    }
    return left;
  };
  const not = (): Lazy => {
    if (take("not") || take("!")) {
      const inner = not();
      return () => !truthy(inner());
    }
    return compare();
  };
  const compare = (): Lazy => {
    const left = add();
    const op = ["==", "!=", "<=", ">=", "<", ">", "in"].find((o) => is(o));
    if (!op) return left;
    pos++;
    const right = add();
    return () => compareValues(op, left(), right());
  };
  const binary = (next: () => Lazy, ops: string[]) => (): Lazy => {
    let left = next();
    for (let op = ops.find(is); op; op = ops.find(is)) {
      pos++;
      const l = left;
      const r = next();
      const o = op;
      left = () => arithmetic(o, l(), r());
    }
    return left;
  };
  const unary = (): Lazy => {
    if (take("-")) {
      const inner = unary();
      return () => arithmetic("-", 0, inner());
    }
    return postfix();
  };
  const mul = binary(unary, ["*", "/", "%"]);
  const add = binary(mul, ["+", "-"]);
  const postfix = (): Lazy => {
    let value = primary();
    for (;;) {
      if (take(".")) {
        const t = tokens[pos++];
        if (t?.kind !== "name") throw new LogicError("Expected a field's name after the dot.");
        const v = value;
        value = () => field(v(), t.value);
      } else if (take("[")) {
        const index = ternary();
        expect("]");
        const v = value;
        value = () => {
          const i = index();
          return typeof i === "string" ? field(v(), i) : item(v(), i);
        };
      } else return value;
    }
  };
  const primary = (): Lazy => {
    const t = tokens[pos++];
    if (!t) throw new LogicError("It ends too soon.");
    if (t.kind === "num" || t.kind === "str") return () => t.value;
    if (t.kind === "op" && t.value === "(") {
      const inner = ternary();
      expect(")");
      return inner;
    }
    if (t.kind === "op" && t.value === "[") {
      const items: Lazy[] = [];
      if (!take("]")) {
        do items.push(ternary());
        while (take(","));
        expect("]");
      }
      return () => items.map((i) => i());
    }
    if (t.kind === "name") {
      if (t.value === "true") return () => true;
      if (t.value === "false") return () => false;
      if (t.value === "null") return () => null;
      if (take("(")) {
        const fn = FUNCTIONS[t.value];
        if (!fn) throw new LogicError(`There's no function called ${t.value}.`);
        const args: Lazy[] = [];
        if (!take(")")) {
          do args.push(ternary());
          while (take(","));
          expect(")");
        }
        return () => fn(ctx, ...args.map((a) => a()));
      }
      return () => {
        const v = scope(t.value);
        if (v === undefined)
          throw new LogicError(
            FUNCTIONS[t.value]
              ? `${t.value} is a function: write ${t.value}(…).`
              : `Nothing is called ${t.value}. Add it to the header at the top of the doc.`,
          );
        return v;
      };
    }
    throw new LogicError(`Unexpected “${show(t)}”.`);
  };

  if (tokens.length === 0) throw new LogicError("There's nothing in it.");
  const result = ternary();
  if (pos < tokens.length) throw new LogicError(`Unexpected “${show(tokens[pos]!)}”.`);
  return result();
}

function show(t: Token): string {
  return t.kind === "str" ? `"${t.value}"` : String(t.value);
}

/** A field of an object (missing ones are null: data is often patchy), or a list's or text's size, first or last. */
function field(v: Value, name: string): Value {
  if (Array.isArray(v) || typeof v === "string") {
    if (name === "size" || name === "length") return v.length;
    if (name === "first") return v.length ? v[0]! : null;
    if (name === "last") return v.length ? v[v.length - 1]! : null;
    throw new LogicError(`${typeName(v)} has no .${name} (only .size, .first and .last).`);
  }
  if (v !== null && typeof v === "object") return Object.hasOwn(v, name) ? v[name]! : null;
  throw new LogicError(`Can't read .${name} of ${typeName(v)}.`);
}

function item(v: Value, i: Value): Value {
  if (typeof i !== "number" || !Number.isInteger(i)) throw new LogicError("A list's index is a whole number.");
  if (!Array.isArray(v) && typeof v !== "string") throw new LogicError(`Can't index ${typeName(v)}.`);
  const at = i < 0 ? v.length + i : i;
  return at >= 0 && at < v.length ? v[at]! : null;
}

export function truthy(v: Value): boolean {
  if (Array.isArray(v)) return v.length > 0;
  return v !== null && v !== false && v !== 0 && v !== "";
}

function typeName(v: Value): string {
  if (v === null) return "nothing";
  if (Array.isArray(v)) return "a list";
  if (typeof v === "object") return "an object";
  return typeof v === "number" ? "a number" : typeof v === "string" ? "text" : "true/false";
}

function equal(a: Value, b: Value): boolean {
  if (a === b) return true;
  if (a === null || b === null || typeof a !== "object" || typeof b !== "object") return false;
  if (Array.isArray(a) || Array.isArray(b))
    return Array.isArray(a) && Array.isArray(b) && a.length === b.length && a.every((x, i) => equal(x, b[i]!));
  const keys = Object.keys(a);
  return keys.length === Object.keys(b).length && keys.every((k) => Object.hasOwn(b, k) && equal(a[k]!, b[k]!));
}

function compareValues(op: string, a: Value, b: Value): boolean {
  if (op === "==") return equal(a, b);
  if (op === "!=") return !equal(a, b);
  if (op === "in") {
    if (Array.isArray(b)) return b.some((x) => equal(x, a));
    if (typeof b === "string" && typeof a === "string") return b.includes(a);
    if (b !== null && typeof b === "object" && typeof a === "string") return Object.hasOwn(b, a);
    throw new LogicError(`“in” needs a list, text or object on its right, not ${typeName(b)}.`);
  }
  if (!((typeof a === "number" && typeof b === "number") || (typeof a === "string" && typeof b === "string")))
    throw new LogicError(`Can't compare ${typeName(a)} with ${typeName(b)} using ${op}.`);
  if (op === "<") return a < b;
  if (op === ">") return a > b;
  if (op === "<=") return a <= b;
  return a >= b;
}

function arithmetic(op: string, a: Value, b: Value): Value {
  if (op === "+" && (typeof a === "string" || typeof b === "string")) {
    const s = format(a) + format(b);
    if (s.length > MAX_STRING) throw new LogicError("That makes too much text.");
    return s;
  }
  if (op === "+" && Array.isArray(a) && Array.isArray(b)) {
    if (a.length + b.length > MAX_STRING) throw new LogicError("That makes too long a list.");
    return [...a, ...b];
  }
  if (typeof a !== "number" || typeof b !== "number")
    throw new LogicError(`Can't use ${op} on ${typeName(a)} and ${typeName(b)}.`);
  if ((op === "/" || op === "%") && b === 0) throw new LogicError("Can't divide by zero.");
  const r = op === "+" ? a + b : op === "-" ? a - b : op === "*" ? a * b : op === "/" ? a / b : a % b;
  if (!Number.isFinite(r)) throw new LogicError("That number is too big.");
  return r;
}

/* ------------------------------------------------------------------ functions */

type Fn = (ctx: Context, ...args: Value[]) => Value;

function num(name: string, v: Value | undefined): number {
  if (typeof v !== "number") throw new LogicError(`${name}() needs a number, not ${typeName(v ?? null)}.`);
  return v;
}

function str(name: string, v: Value | undefined): string {
  if (typeof v !== "string") throw new LogicError(`${name}() needs text, not ${typeName(v ?? null)}.`);
  return v;
}

function arr(name: string, v: Value | undefined): Value[] {
  if (v === null) return [];
  if (!Array.isArray(v)) throw new LogicError(`${name}() needs a list, not ${typeName(v ?? null)}.`);
  return v;
}

function numbers(name: string, args: Value[]): number[] {
  const items = args.length === 1 && Array.isArray(args[0]) ? args[0] : args;
  return items.filter((v) => v !== null).map((v) => num(name, v));
}

function dayNumber(name: string, v: Value | undefined): number {
  const m = /^(\d{4})-(\d{2})-(\d{2})/.exec(str(name, v));
  if (!m) throw new LogicError(`${name}() needs a date written like 2027-01-31.`);
  return Date.UTC(Number(m[1]), Number(m[2]) - 1, Number(m[3])) / 86_400_000;
}

function sources(ctx: Context): LogicSources {
  if (!ctx.sources) throw new LogicError(ctx.noSources);
  return ctx.sources;
}

/** A field of each item, for where/sort_by/map. "a.b" reaches into objects. */
function pluck(v: Value, path: string): Value {
  let out = v;
  for (const part of path.split(".")) {
    if (out === null || typeof out !== "object" || Array.isArray(out)) return null;
    out = Object.hasOwn(out, part) ? out[part]! : null;
  }
  return out;
}

function order(a: Value, b: Value): number {
  // Nothing goes last; numbers by size; everything else as text.
  if (a === null || b === null) return a === b ? 0 : a === null ? 1 : -1;
  if (typeof a === "number" && typeof b === "number") return a - b;
  return format(a).localeCompare(format(b), undefined, { numeric: true, sensitivity: "base" });
}

export const FUNCTIONS: Record<string, Fn> = {
  round: (_, x, digits = 0) => {
    const f = 10 ** Math.min(10, Math.max(0, Math.trunc(num("round", digits))));
    return Math.round(num("round", x) * f) / f;
  },
  floor: (_, x) => Math.floor(num("floor", x)),
  ceil: (_, x) => Math.ceil(num("ceil", x)),
  abs: (_, x) => Math.abs(num("abs", x)),
  min: (_, ...args) => {
    const n = numbers("min", args);
    return n.length ? Math.min(...n) : null;
  },
  max: (_, ...args) => {
    const n = numbers("max", args);
    return n.length ? Math.max(...n) : null;
  },
  sum: (_, ...args) => numbers("sum", args).reduce((a, b) => a + b, 0),
  upper: (_, s) => str("upper", s).toUpperCase(),
  lower: (_, s) => str("lower", s).toLowerCase(),
  len: (_, v) => {
    if (typeof v === "string" || Array.isArray(v)) return v.length;
    if (v !== null && typeof v === "object") return Object.keys(v).length;
    throw new LogicError(`len() needs text or a list, not ${typeName(v ?? null)}.`);
  },
  /** Days from today until a date (negative once it's gone): days_until("2027-01-31"). */
  days_until: (ctx, date) => dayNumber("days_until", date) - dayNumber("days_until", isoDate(ctx.now ?? new Date())),
  /** where(tasks, "status", "done"): the items whose field is that; without a value, whose field is set. */
  where: (_, list, path, ...value) => {
    const p = str("where", path);
    return arr("where", list).filter((v) => (value.length ? equal(pluck(v, p), value[0]!) : truthy(pluck(v, p))));
  },
  /** sort_by(docs, "updated"): in order of a field. */
  sort_by: (_, list, path) => {
    const p = str("sort_by", path);
    return [...arr("sort_by", list)].sort((a, b) => order(pluck(a, p), pluck(b, p)));
  },
  /** sort(list): in order, by size or alphabetically. */
  sort: (_, list) => [...arr("sort", list)].sort(order),
  reverse: (_, list) => [...arr("reverse", list)].reverse(),
  /** map(tasks, "title"): one field of each. */
  map: (_, list, path) => {
    const p = str("map", path);
    return arr("map", list).map((v) => pluck(v, p));
  },
  /** join(list, " · "): the items as text, between each. */
  join: (_, list, sep = ", ") => {
    const s = arr("join", list).map(format).join(format(sep));
    if (s.length > MAX_STRING) throw new LogicError("That makes too much text.");
    return s;
  },
  /** unique(list): without repeats. */
  unique: (_, list) => {
    const out: Value[] = [];
    for (const v of arr("unique", list)) if (!out.some((o) => equal(o, v))) out.push(v);
    return out;
  },
  /** default(x, "none"): x, or the fallback when x is nothing or empty. */
  default: (_, v, fallback) => (truthy(v) || v === 0 || v === false ? v : (fallback ?? null)),
  /**
   * docs(): every doc, board and kanban the reader can open; docs("#launch") those tagged #launch; docs("Specs/") those
   * in the Specs folder (and below).
   */
  docs: (ctx, filter) => {
    const all = sources(ctx).docs();
    if (filter === undefined || filter === null) return all;
    const f = str("docs", filter);
    if (f.startsWith("#")) {
      const tag = f.slice(1).toLowerCase();
      return all.filter((d) => (pluck(d, "tags") as Value[] | null)?.some((t) => t === tag));
    }
    if (f.endsWith("/")) {
      const folder = f.slice(0, -1).toLowerCase();
      return all.filter((d) => {
        const own = String(pluck(d, "folder") ?? "").toLowerCase();
        return own === folder || own.startsWith(`${folder}/`);
      });
    }
    throw new LogicError('docs() takes a "#tag", a "Folder/", or nothing for every doc.');
  },
  /** tasks("Website"): the tasks on that kanban; tasks(): every open task in the organisation. */
  tasks: (ctx, kanban) =>
    sources(ctx).tasks(kanban === undefined || kanban === null ? undefined : str("tasks", kanban)),
  /** board("Launch map"): the cards on that board. */
  board: (ctx, name) => sources(ctx).board(str("board", name)),
};

/* ------------------------------------------------------------------ showing values */

/** A value as text: numbers without float noise (0.1 + 0.2 is 0.3), lists with commas, objects by title or as JSON. */
export function format(v: Value): string {
  if (v === null) return "";
  if (Array.isArray(v)) return v.map(format).join(", ");
  if (typeof v === "number") return String(Number(v.toPrecision(12)));
  if (typeof v === "object") {
    if (typeof v.title === "string") return typeof v.key === "string" ? `${v.key} ${v.title}` : v.title;
    if (typeof v.key === "string" && refOf(v)) return v.key;
    const json = JSON.stringify(v);
    return json.length > 200 ? `${json.slice(0, 199)}…` : json;
  }
  return String(v);
}

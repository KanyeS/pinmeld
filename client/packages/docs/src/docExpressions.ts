/**
 * The expressions in a doc's logic (see docLogic.ts): the values they work with, working one out, the functions they can
 * call, and showing the result. Nothing here loops over anything but a list that already exists, and what an expression
 * makes has a size limit, so every one finishes. Unit-tested: test/docLogic.test.ts.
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

/** How much a doc may have worked out in all: about one for each list item looked at and each character shown. */
export const MAX_WORK = 5_000_000;
/** Longest expression worked out. */
const MAX_EXPRESSION = 500;
/** Longest text an expression may make. */
const MAX_STRING = 10_000;

export function isoDate(d: Date): string {
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

/* ------------------------------------------------------------------ expressions */

export interface Context {
  sources?: LogicSources | undefined;
  noSources: string;
  now?: Date | undefined;
  /** What's left of MAX_WORK, shared by all of a doc's expressions. */
  work: { left: number };
}

/** Counts work against the doc's limit, so a big list used over and over can't hold the page up. */
function spend(ctx: Context, amount: number): void {
  ctx.work.left -= amount;
  if (ctx.work.left < 0) throw new LogicError("This doc stops here: there's too much in it to work out.");
}

/** Counts the work of showing or comparing a value: everything in it, however deep. */
export function spendOn(ctx: Context, value: Value): void {
  const pending: Value[] = [value];
  while (pending.length > 0) {
    const v = pending.pop()!;
    spend(ctx, typeof v === "string" ? v.length + 1 : 1);
    if (v !== null && typeof v === "object") for (const inner of Object.values(v)) pending.push(inner);
  }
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
  ctx: Context = { noSources: "Pinmeld data isn't available here.", work: { left: MAX_WORK } },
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
    return () => {
      const [a, b] = [left(), right()];
      if (b !== null && typeof b === "object") spendOn(ctx, b);
      return compareValues(op, a, b);
    };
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
        const fn = functionCalled(t.value);
        if (!fn) throw new LogicError(`There's no function called ${t.value}.`);
        const args: Lazy[] = [];
        if (!take(")")) {
          do args.push(ternary());
          while (take(","));
          expect(")");
        }
        return () => {
          const values = args.map((a) => a());
          for (const v of values) if (Array.isArray(v)) spend(ctx, v.length);
          return fn(ctx, ...values);
        };
      }
      return () => {
        const v = scope(t.value);
        if (v === undefined)
          throw new LogicError(
            functionCalled(t.value)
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

export function typeName(v: Value): string {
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
    return n.length ? n.reduce((a, b) => Math.min(a, b)) : null;
  },
  max: (_, ...args) => {
    const n = numbers("max", args);
    return n.length ? n.reduce((a, b) => Math.max(a, b)) : null;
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
  unique: (ctx, list) => {
    const seen = new Set<Value>();
    const objects: Value[] = [];
    return arr("unique", list).filter((v) => {
      if (v === null || typeof v !== "object") return !seen.has(v) && seen.add(v);
      spend(ctx, objects.length); // compared with each one so far
      return !objects.some((o) => equal(o, v)) && objects.push(v);
    });
  },
  /** default(x, "none"): x, or the fallback when x is nothing or empty. */
  default: (_, v = null, fallback = null) => (truthy(v) || v === 0 || v === false ? v : fallback),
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

/** Only the functions above: every object also has a constructor, a valueOf and so on, which aren't for docs. */
const functionCalled = (name: string): Fn | undefined => (Object.hasOwn(FUNCTIONS, name) ? FUNCTIONS[name] : undefined);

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

import fc from "fast-check";
import { describe, expect, it } from "vitest";
import { evaluate, LogicError, type Value } from "../src/docExpressions";
import { applyLogic, MAX_ITERATIONS } from "../src/docLogic";

/**
 * What has to hold for any doc anyone can write, not just the ones in docLogic.test.ts: working it out always finishes,
 * never throws, stays within its limits, and gives the same answer twice. fast-check makes up the docs, and when one
 * breaks a rule it finds the smallest that does; add that one to docLogic.test.ts when fixing it.
 */

const NAMES = [
  "plan",
  "seats",
  "items",
  "it",
  "nope",
  "constructor",
  "toString",
  "valueOf",
  "__proto__",
  "hasOwnProperty",
];
const CALLS = [
  ...NAMES,
  "len",
  "sum",
  "min",
  "max",
  "join",
  "sort",
  "unique",
  "where",
  "map",
  "default",
  "round",
  "docs",
  "tasks",
];

const name = fc.constantFrom(...NAMES);
const expression: fc.Arbitrary<string> = fc.letrec<{ e: string }>((tie) => ({
  e: fc.oneof(
    { maxDepth: 4, withCrossShrink: true },
    fc.oneof(
      name,
      fc.integer({ min: -99, max: 99 }).map(String),
      fc.constantFrom('"a"', '""', "[]", "true", "null", "1.5"),
    ),
    fc
      .tuple(tie("e"), fc.constantFrom("+", "-", "*", "/", "%", "==", "<", "in", "and", "or"), tie("e"))
      .map((t) => t.join(" ")),
    fc
      .tuple(fc.constantFrom(...CALLS), fc.array(tie("e"), { maxLength: 3 }))
      .map(([f, args]) => `${f}(${args.join(", ")})`),
    fc.array(tie("e"), { maxLength: 4 }).map((items) => `[${items.join(", ")}]`),
    fc.tuple(tie("e"), name).map(([v, field]) => `(${v}).${field}`),
    fc.tuple(tie("e"), tie("e")).map(([v, i]) => `(${v})[${i}]`),
    fc.tuple(tie("e"), tie("e"), tie("e")).map(([c, a, b]) => `(${c} ? ${a} : ${b})`),
  ),
})).e;

const line = fc.oneof(
  expression.map((e) => `Text {{ ${e} }} and more`),
  expression.map((e) => `{% if ${e} %}`),
  expression.map((e) => `{% for it in ${e} %}`),
  expression.map((e) => `{% elif ${e} %}`),
  fc.constantFrom(
    "{% else %}",
    "{% endif %}",
    "{% endfor %}",
    "```",
    "```json data=items",
    "[1, 2, 3]",
    "---",
    "{{",
    "{% for %}",
    "",
  ),
  fc.string({ maxLength: 40 }),
);
const doc = fc
  .tuple(
    fc.constantFrom("", "---\nplan: pro\nseats: 12\n---\n", "---\nitems: [1, 2, 3]\n---\n"),
    fc.array(line, { maxLength: 25 }),
  )
  .map(([header, lines]) => header + lines.join("\n"));

const SCOPE = new Map<string, Value>([
  ["plan", "pro"],
  ["seats", 12],
  ["items", [1, 2, 3]],
]);
const now = new Date(2027, 0, 31);

describe("a doc's logic, whatever the doc says", () => {
  it("is always worked out, the same each time, with every line traced to one in the doc", () => {
    fc.assert(
      fc.property(doc, (text) => {
        const first = applyLogic(text, { now });
        expect(applyLogic(text, { now })).toEqual(first);
        const source = text.split("\n").length;
        expect(first.source).toHaveLength(first.text === "" ? first.source.length : first.text.split("\n").length);
        for (const from of first.source) expect(from).toBeLessThan(source);
      }),
      { numRuns: 500 },
    );
  });

  it("gives a value, or an error meant for the person writing", () => {
    fc.assert(
      fc.property(expression, (e) => {
        let value: Value;
        try {
          value = evaluate(e, (n) => SCOPE.get(n));
        } catch (error) {
          expect(error).toBeInstanceOf(LogicError);
          return;
        }
        // Plain data only: never a function, or an object of the program's own.
        const plain = (v: unknown): boolean =>
          v === null ||
          ["string", "number", "boolean"].includes(typeof v) ||
          (Array.isArray(v) ? v.every(plain) : typeof v === "object" && Object.values(v as object).every(plain));
        expect(plain(value), String(value)).toBe(true);
      }),
      { numRuns: 2000 },
    );
  });

  it("goes round loops no more than the limit, however they're nested", () => {
    fc.assert(
      fc.property(fc.array(fc.integer({ min: 0, max: 60 }), { minLength: 1, maxLength: 4 }), (sizes) => {
        const list = (n: number) => `[${Array.from({ length: n }, () => 1).join(",")}]`;
        const text = [...sizes.map((n) => `{% for it in ${list(n)} %}`), "x", ...sizes.map(() => "{% endfor %}")].join(
          "\n",
        );
        const shown = applyLogic(text, { now })
          .text.split("\n")
          .filter((l) => l === "x").length;
        expect(shown).toBeLessThanOrEqual(MAX_ITERATIONS);
        const wanted = sizes.reduce((a, b) => a * b, 1);
        if (sizes.length === 1) expect(shown).toBe(Math.min(wanted, MAX_ITERATIONS));
      }),
      { numRuns: 60 },
    );
  });
});

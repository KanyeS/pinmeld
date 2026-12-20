import fc from "fast-check";
import { describe, expect, it } from "vitest";
import { parseRobots } from "../src/robots";

const blocks = (rule: string, path: string) => !parseRobots(`User-agent: *\nDisallow: ${rule}`).allows(path);

/** The same rules, the slow and obvious way: try every length for each `*`. */
function matchesSlowly(rule: string, path: string): boolean {
  if (rule === "") return true;
  if (rule === "$") return path === "";
  if (rule.startsWith("*")) {
    return Array.from({ length: path.length + 1 }, (_, i) => path.slice(i)).some((rest) =>
      matchesSlowly(rule.slice(1), rest),
    );
  }
  return path.startsWith(rule.charAt(0)) && matchesSlowly(rule.slice(1), path.slice(1));
}

describe("robots.txt wildcards", () => {
  const part = (chars: string[], maxLength: number) =>
    fc.array(fc.constantFrom(...chars), { maxLength }).map((c) => `/${c.join("")}`);

  it("match what trying every way to match would", () => {
    fc.assert(
      fc.property(part(["a", "b", "*", ".", "$"], 7), part(["a", "b", ".", "$"], 9), (rule, path) => {
        expect(blocks(rule, path)).toBe(matchesSlowly(rule, path));
      }),
      { numRuns: 2000 },
    );
  });

  it("take no time, however many there are", () => {
    const started = performance.now();
    expect(blocks(`/${"*a".repeat(5)}b`, `/${"a".repeat(200)}`)).toBe(false);
    expect(performance.now() - started).toBeLessThan(500);
  });
});

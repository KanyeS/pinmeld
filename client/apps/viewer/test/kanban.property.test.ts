import fc from "fast-check";
import { describe, expect, it } from "vitest";
import { csvCell } from "../src/kanban/kanbanExport";
import { kanbanFromJson, parseCsv } from "../src/kanban/kanbanImport";
import { byRank, rankBetween } from "../src/kanban/ranks";

/** Rules that hold for any kanban, not just the ones in the other tests. fast-check makes up the cases. */

describe("ranks", () => {
  it("there's always room between two, however often it's used", () => {
    fc.assert(
      fc.property(fc.array(fc.nat(), { maxLength: 60 }), (moves) => {
        const ranks: string[] = [];
        for (const move of moves) {
          const at = move % (ranks.length + 1);
          const [before, after] = [ranks[at - 1] ?? null, ranks[at] ?? null];
          const rank = rankBetween(before, after);
          if (before !== null) expect(rank > before, `${rank} after ${before}`).toBe(true);
          if (after !== null) expect(rank < after, `${rank} before ${after}`).toBe(true);
          ranks.splice(at, 0, rank);
        }
      }),
      { numRuns: 500 },
    );
  });

  it("sort the same way for everyone, ties included", () => {
    const ranked = fc.record({ rank: fc.constantFrom("a", "b", "c"), id: fc.uuid() });
    fc.assert(
      fc.property(fc.uniqueArray(ranked, { selector: (r) => r.id }), (items) => {
        expect([...items].reverse().sort(byRank)).toEqual([...items].sort(byRank));
      }),
    );
  });
});

describe("CSV", () => {
  it("what's exported is read back as it was", () => {
    const text = fc.oneof(
      fc.string(),
      fc.string({ unit: fc.constantFrom("'", "=", "-", "+", "@", ",", ";", '"', "\n", "\r", "\t", "a") }),
    );
    fc.assert(
      fc.property(fc.array(fc.tuple(text, text, text), { maxLength: 6 }), (rows) => {
        const all = [["Key", "Title", "Description"], ...rows];
        const csv = all.map((row) => row.map(csvCell).join(",")).join("\r\n");
        // Blank rows are left out when reading.
        expect(parseCsv(csv)).toEqual(all.filter((r) => r.some((c) => c.trim())));
      }),
      { numRuns: 500 },
    );
  });

  it("no cell can start a formula in a spreadsheet", () => {
    fc.assert(fc.property(fc.string(), (text) => !/^"?[=+\-@\t\r]/.test(csvCell(text))));
  });
});

it("takes any JSON file without failing in a way it doesn't explain", () => {
  const file = fc.record({ columns: fc.array(fc.jsonValue()), tasks: fc.array(fc.jsonValue()) });
  fc.assert(
    fc.property(file, (json) => {
      kanbanFromJson(json);
    }),
    { numRuns: 300 },
  );
});

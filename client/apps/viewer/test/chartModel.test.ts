import { describe, expect, it } from "vitest";
import * as Y from "yjs";
import { chartLines } from "../src/boards/boardExport";
import { addCard, boardRange, readCards, setBoardRange, updateCard } from "../src/boards/boardModel";
import { chartMarkdown, EXPORT_ROWS, sample } from "../src/metrics/chartExport";
import {
  extent,
  formatValue,
  headline,
  MAX_SERIES,
  nearestIndex,
  niceTicks,
  type QueryResult,
  readView,
  timeTicks,
  toPlot,
} from "../src/metrics/chartModel";

const series = (n: number): QueryResult => ({
  columns: [
    { name: "time", type: "Time" },
    ...Array.from({ length: n }, (_, i) => ({ name: `s${i}`, type: "Number" as const })),
  ],
  rows: [
    [1000, ...Array.from({ length: n }, (_, i) => i)],
    [2000, ...Array.from({ length: n }, () => null)],
  ],
});

describe("charts of metrics", () => {
  it("draws time series, a colour slot each in answer order, and leaves out what's past eight", () => {
    const plot = toPlot(series(10));
    expect(plot?.kind).toBe("time");
    expect(plot?.times).toEqual([1000, 2000]);
    expect(plot?.series.map((s) => s.slot)).toEqual([0, 1, 2, 3, 4, 5, 6, 7]);
    expect(plot?.series).toHaveLength(MAX_SERIES);
    expect(plot?.hidden).toBe(2);
    expect(plot?.series[3]?.values).toEqual([3, null]);
  });

  it("draws labelled rows as categories, and nothing when there are no numbers", () => {
    const plot = toPlot({
      columns: [
        { name: "page", type: "Text" },
        { name: "visits", type: "Number", unit: "visits" },
      ],
      rows: [
        ["/", 10],
        ["/shop", 4],
      ],
    });
    expect(plot?.kind).toBe("category");
    expect(plot?.labels).toEqual(["/", "/shop"]);
    expect(plot?.series[0]?.unit).toBe("visits");
    expect(toPlot({ columns: [{ name: "page", type: "Text" }], rows: [["/"]] })).toBeNull();
  });

  it("uses a unit given in the view over the source's", () => {
    const plot = toPlot(
      {
        columns: [
          { name: "t", type: "Time" },
          { name: "p95", type: "Number", unit: "s" },
        ],
        rows: [[1, 2]],
      },
      "ms",
    );
    expect(plot?.series[0]?.unit).toBe("ms");
  });

  it("starts bars and areas at zero, and gives round ticks", () => {
    const plot = toPlot({
      columns: [
        { name: "t", type: "Time" },
        { name: "v", type: "Number" },
      ],
      rows: [
        [1, 40],
        [2, 90],
      ],
    });
    const s = plot?.series ?? [];
    expect(extent(s, false)).toEqual([40, 90]);
    expect(extent(s, true)).toEqual([0, 90]);
    expect(niceTicks(0, 90)).toEqual([0, 25, 50, 75, 100]);
    expect(niceTicks(0.1, 0.37)).toEqual([0.1, 0.2, 0.3, 0.4]);
  });

  it("formats values compactly with their unit", () => {
    expect(formatValue(1234)).toBe("1234");
    expect(formatValue(12_345)).toBe("12.35k");
    expect(formatValue(2_500_000, "req")).toBe("2.5M req");
    expect(formatValue(42.5, "%")).toBe("42.5%");
    expect(formatValue(0.00431)).toBe("0.0043");
    expect(formatValue(null)).toBe("–");
  });

  it("finds the nearest point, the headline number and its change", () => {
    expect(nearestIndex([0, 10, 20, 30], 14)).toBe(1);
    expect(nearestIndex([0, 10, 20, 30], 16)).toBe(2);
    expect(nearestIndex([0, 10, 20, 30], 99)).toBe(3);
    expect(headline({ name: "v", slot: 0, values: [100, null, 150, null] })).toEqual({ value: 150, change: 0.5 });
    expect(headline({ name: "v", slot: 0, values: [null] })).toEqual({ value: null, change: null });
  });

  it("spaces time ticks evenly across the range", () => {
    const ticks = timeTicks(0, 3_600_000, 4);
    expect(ticks.length).toBeGreaterThanOrEqual(2);
    expect(ticks.length).toBeLessThanOrEqual(5);
    expect(ticks.every((t, i) => i === 0 || t - (ticks[i - 1] ?? 0) === (ticks[1] ?? 0) - (ticks[0] ?? 0))).toBe(true);
  });

  it("gives a week and a day at least two labels even on a narrow chart", () => {
    const now = Date.UTC(2026, 11, 13, 2, 20);
    expect(timeTicks(now - 7 * 86_400_000, now, 3).length).toBeGreaterThanOrEqual(2);
    expect(timeTicks(now - 86_400_000, now, 3).length).toBeGreaterThanOrEqual(2);
  });

  it("reads only the view settings it knows", () => {
    expect(readView({ chart: "area", unit: "ms", other: 1 })).toEqual({ chart: "area", unit: "ms" });
    expect(readView({ chart: "pie" })).toEqual({ chart: undefined, unit: undefined });
    expect(readView(null)).toEqual({});
  });
});

describe("chart cards on boards", () => {
  it("keep their metric and own range, and follow the board's range otherwise", () => {
    const doc = new Y.Doc();
    const id = addCard(doc, { x: 10, y: 20 }, { type: "chart", metricId: "m1" });
    expect(readCards(doc)).toMatchObject([{ id, type: "chart", metricId: "m1", w: 420, h: 260 }]);
    expect(boardRange(doc)).toBe("7d");
    setBoardRange(doc, "24h");
    expect(boardRange(doc)).toBe("24h");
    updateCard(doc, id, { range: "30d" });
    expect(readCards(doc)[0]).toMatchObject({ range: "30d" });
    updateCard(doc, id, { range: undefined });
    expect(readCards(doc)[0]).not.toHaveProperty("range", "30d");
  });
});

describe("charts in exports", () => {
  it("samples evenly, keeping the first and last point", () => {
    expect(sample(5, 12)).toEqual([0, 1, 2, 3, 4]);
    expect(sample(100, 4)).toEqual([0, 33, 66, 99]);
  });

  it("writes a short table under the chart's name", () => {
    const result = {
      columns: [
        { name: "time", type: "Time" as const },
        { name: "visits", type: "Number" as const },
      ],
      rows: Array.from({ length: 30 }, (_, i) => [Date.UTC(2026, 11, 1, i), i * 100]),
      markers: [],
      truncated: false,
    };
    const md = chartMarkdown("Visits | web", "Last 24 hours", result as never);
    const lines = md.split("\n");
    expect(lines[0]).toBe("**Visits \\| web** · Last 24 hours");
    expect(lines[2]).toBe("| Time | visits |");
    expect(lines.filter((l) => l.startsWith("| ")).length).toBe(2 + EXPORT_ROWS); // the header, the rule and the rows
    expect(md).toContain("| 2900 |"); // the last point is always kept
    expect(md).toContain(`_${EXPORT_ROWS} of 30 points._`);
    expect(chartMarkdown("Empty", "Last hour", { ...result, rows: [] } as never)).toContain("No data");
  });

  it("draws a board card's lines with gaps where there's no value", () => {
    const svg = chartLines([[1, 2, null, 4], [0]], { x: 0, y: 0, w: 90, h: 40 });
    expect(svg.match(/<polyline/g)?.length).toBe(3);
    expect(svg).toContain('points="0.0,30.0 30.0,20.0"');
    expect(chartLines([[null]], { x: 0, y: 0, w: 90, h: 40 })).toBe("");
  });
});

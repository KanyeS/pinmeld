import { describe, expect, it } from "vitest";
import { fromLocalInput, toLocalInput } from "../src/lib/localTime";

describe("datetime-local values", () => {
  it("round-trips to the minute", () => {
    const iso = fromLocalInput("2026-12-06T09:30");
    expect(iso).toBeDefined();
    expect(toLocalInput(iso)).toBe("2026-12-06T09:30");
  });

  it("reads a value as local time", () => {
    expect(fromLocalInput("2026-12-06T09:30")).toBe(new Date(2026, 11, 6, 9, 30).toISOString());
  });

  it("treats empty and broken values as none", () => {
    expect(fromLocalInput("")).toBeUndefined();
    expect(fromLocalInput("soon")).toBeUndefined();
    expect(toLocalInput(null)).toBe("");
    expect(toLocalInput("not a date")).toBe("");
  });
});

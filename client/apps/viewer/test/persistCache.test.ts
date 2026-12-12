import { describe, expect, it } from "vitest";
import { type Saved, usable } from "../src/lib/persistCache";

describe("saved data (desktop app)", () => {
  const saved = (build: string, savedAt: number): Saved => ({ build, savedAt, state: { queries: [], mutations: [] } });
  const day = 24 * 60 * 60 * 1000;

  it("is put back only from the same build of the viewer and for a week", () => {
    expect(usable(saved("a", 0), "a", day)).toBe(true);
    expect(usable(saved("a", 0), "b", day)).toBe(false);
    expect(usable(saved("a", 0), "a", 7 * day)).toBe(false);
    expect(usable(saved("a", 2 * day), "a", day)).toBe(false);
    expect(usable(undefined, "a", day)).toBe(false);
  });
});

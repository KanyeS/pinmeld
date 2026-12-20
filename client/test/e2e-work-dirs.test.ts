import { spawnSync } from "node:child_process";
import { describe, expect, it } from "vitest";
import { inUse } from "../apps/extension/e2e/driver";

// Browser test files run at the same time. One that tidies up must leave another's browser profile alone.
describe("inUse", () => {
  it("is true for a folder of a process that's running", () => {
    expect(inUse(`firefox-${process.pid}-aB3xYz`)).toBe(true);
  });

  it("is false once that process has ended", () => {
    const { pid } = spawnSync(process.execPath, ["-e", ""]);
    expect(inUse(`firefox-${pid}-aB3xYz`)).toBe(false);
  });

  it("is false for a folder that names no process", () => {
    expect(inUse("firefox-aB3xYz")).toBe(false);
  });
});

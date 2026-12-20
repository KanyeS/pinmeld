// @vitest-environment node
import { mkdtempSync, writeFileSync } from "node:fs";
import { homedir, tmpdir } from "node:os";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { clock } from "../src/browser";
import { recordingLimit, savePath } from "../src/recordings";

describe("recording limits", () => {
  it("is a minute unless asked, between 5 seconds and 10 minutes", () => {
    expect(recordingLimit()).toBe(60_000);
    expect(recordingLimit(240)).toBe(240_000);
    expect(recordingLimit(1)).toBe(5_000);
    expect(recordingLimit(100_000)).toBe(600_000);
    expect(clock(75_000)).toBe("1:15");
  });
});

describe("where recordings are saved", () => {
  it("takes full paths, adds .webm, and never replaces a file", async () => {
    const dir = mkdtempSync(join(tmpdir(), "pinmeld-save-test-"));
    expect(await savePath(join(dir, "walkthrough"))).toBe(join(dir, "walkthrough.webm"));
    expect(await savePath("~/Videos/w.webm")).toBe(join(homedir(), "Videos", "w.webm"));
    writeFileSync(join(dir, "taken.webm"), "");
    await expect(savePath(join(dir, "taken.webm"))).rejects.toThrow("already there");
    await expect(savePath("walkthrough.webm")).rejects.toThrow("full path");
    await expect(savePath(join(dir, "w.mp4"))).rejects.toThrow(".webm");
  });
});

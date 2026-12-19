// @vitest-environment node
import { existsSync, mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { chromium } from "playwright-core";
import { beforeAll, describe, expect, it } from "vitest";
import { pickFrames } from "../src/review";
import { openVideo } from "../src/video";

/** Seeing a video's frames, in a real Chromium. Skipped where Playwright's Chromium isn't installed. */

describe.skipIf(!existsSync(chromium.executablePath()))("a recording, as Chromium makes it", () => {
  const dir = mkdtempSync(join(tmpdir(), "pinmeld-video-test-"));
  const file = join(dir, "a.webm");
  let clicked = 0;

  beforeAll(async () => {
    const browser = await chromium.launch();
    const page = await browser.newPage({ viewport: { width: 1280, height: 720 } });
    await page.setContent(
      `<body style="font:600 16px sans-serif"><p style="position:absolute;right:20px;top:0">Basket (<b>0</b>)</p>`,
    );
    await page.screencast.start({ path: file, size: { width: 1280, height: 720 } });
    const started = Date.now();
    await page.waitForTimeout(1500);
    clicked = (Date.now() - started) / 1000;
    await page.evaluate(() => {
      document.querySelector("b")!.textContent = "1";
    });
    await page.waitForTimeout(1500);
    await page.screencast.stop();
    await browser.close();
  }, 30_000);

  it("shows one changed digit after a step, in a sheet, a frame and part of one", async () => {
    await openVideo(file, async (video) => {
      expect(video.seconds).toBeGreaterThan(2);
      const steps = [{ at: clicked, what: "click text=Add" }];
      const { picked } = await pickFrames(video, { seconds: 3, steps, captions: [] });
      expect(picked.map((p) => p.why)).toEqual(["start", "click text=Add"]);

      expect(size(await video.sheet(picked))).toEqual([1286, 360]);
      expect(size(await video.sheet([...picked, ...picked.slice(0, 1)]))).toEqual([1286, 726]);
      expect(size(await video.frame(2))).toEqual([1280, 720]);
      expect(size(await video.frame(2, { x: 0.5, y: 0, width: 0.5, height: 0.25 }))).toEqual([640, 180]);
      await expect(video.frame(60)).rejects.toThrow("no frame at that time");
      await expect(video.frame(1, { x: 0.8, y: 0, width: 0.5, height: 1 })).rejects.toThrow("fractions");
    });
  }, 30_000);

  it("says when it can't play something", async () => {
    const work = async () => undefined;
    await expect(openVideo("/etc/passwd", work)).rejects.toThrow("Only .webm and .mp4");
    const broken = join(dir, "broken.webm");
    writeFileSync(broken, "not a video");
    await expect(openVideo(broken, work)).rejects.toThrow("can't play this video");
  }, 30_000);
});

/** A JPEG's width and height, from its frame header. */
function size(jpeg: Buffer): [number, number] {
  let i = 2;
  while (jpeg[i + 1]! < 0xc0 || jpeg[i + 1]! > 0xc2) i += 2 + jpeg.readUInt16BE(i + 2);
  return [jpeg.readUInt16BE(i + 7), jpeg.readUInt16BE(i + 5)];
}

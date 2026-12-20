import { execFileSync } from "node:child_process";
import { mkdtempSync, readFileSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { describe, expect, it } from "vitest";
import { compressRecording } from "../src/recordings";

const hasFfmpeg = (() => {
  try {
    return execFileSync("ffmpeg", ["-hide_banner", "-encoders"], { encoding: "utf8" }).includes("libvpx-vp9");
  } catch {
    return false;
  }
})();

describe("compressRecording", () => {
  it("keeps the video as it is without ffmpeg", async () => {
    const path = join(mkdtempSync(join(tmpdir(), "pinmeld-review-test-")), "page.webm");
    writeFileSync(path, "not really a video");
    expect(await compressRecording(path, "/nowhere/ffmpeg")).toBe(path);
    expect(readFileSync(path, "utf8")).toBe("not really a video");
  });

  it.skipIf(!hasFfmpeg)(
    "re-encodes a large video smaller, in the same place",
    async () => {
      const path = join(mkdtempSync(join(tmpdir(), "pinmeld-review-test-")), "page.webm");
      // Like Playwright's: VP8 at a high bitrate and 25 frames a second.
      execFileSync("ffmpeg", [
        "-v",
        "error",
        "-f",
        "lavfi",
        "-i",
        "testsrc=size=1280x800:rate=25:duration=2",
        "-c:v",
        "libvpx",
        "-b:v",
        "3M",
        path,
      ]);
      const before = statSync(path).size;
      expect(await compressRecording(path)).toBe(path);
      expect(statSync(path).size).toBeLessThan(before);
      const probe = execFileSync(
        "ffprobe",
        ["-v", "error", "-show_entries", "stream=codec_name,r_frame_rate", "-of", "csv=p=0", path],
        {
          encoding: "utf8",
        },
      );
      expect(probe.trim()).toBe("vp9,15/1");
    },
    60_000,
  );
});

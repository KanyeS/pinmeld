// @vitest-environment node
import { describe, expect, it } from "vitest";
import type { Api } from "../src/api";
import {
  docVideoPath,
  FramePicker,
  lookTimes,
  moments,
  type Picked,
  stamp,
  timelineText,
  withVideo,
} from "../src/review";

const SIZE = 320 * 180;
/** A grey picture with the first `n` pixels white. */
const picture = (n = 0) => new Uint8Array(SIZE).fill(0).fill(255, 0, n);

function pick(pictures: Uint8Array[], due: Picked[] = []) {
  const picker = new FramePicker(due);
  pictures.forEach((p, i) => {
    picker.add(p, i / 4);
  });
  picker.end();
  return picker;
}
const times = (n: number, p: Uint8Array) => Array.from({ length: n }, () => p);

describe("the timeline", () => {
  it("lists steps and captions in order", () => {
    const t = {
      seconds: 5,
      steps: [{ at: 2, what: "click text=Add" }],
      captions: [{ at: 1, until: 3.25, text: "The shop", chapter: false }],
    };
    expect(timelineText(t)).toBe('0:01.0 caption "The shop" (until 0:03.3)\n0:02.0 click text=Add');
    expect(stamp(83.46)).toBe("1:23.5");
    expect(stamp(59.97)).toBe("1:00.0");
  });

  it("gives steps close together one frame, after the last", () => {
    const steps = [
      { at: 1, what: "a" },
      { at: 1.5, what: "b" },
      { at: 4, what: "c" },
    ];
    expect(moments({ seconds: 5, steps, captions: [] })).toEqual([
      { at: 2, why: "a; b" },
      { at: 4.5, why: "c" },
    ]);
  });
});

describe("picking frames", () => {
  it("looks after each step and at the end, and less often in between in a long video", () => {
    const due = [
      { at: 0.6, why: "a" },
      { at: 9, why: "past the end" },
    ];
    expect(lookTimes(1, due)).toEqual([0, 0.25, 0.5, 0.6, 0.75, 1]);
    const long = lookTimes(600, [{ at: 100.1, why: "a" }]);
    expect(long).toContain(100.1);
    expect(long.length).toBeLessThan(410);
  });

  it("keeps one frame of a video where nothing changes, and says a step did nothing", () => {
    const { picked, same } = pick(times(12, picture()), [{ at: 1, why: "click" }]);
    expect(picked).toEqual([{ at: 0, why: "start" }]);
    expect(same).toEqual([{ at: 1, why: "click" }]);
  });

  it("keeps a small change after a step", () => {
    const { picked } = pick([...times(4, picture()), ...times(8, picture(12))], [{ at: 1.5, why: "click" }]);
    expect(picked).toEqual([
      { at: 0, why: "start" },
      { at: 1.5, why: "click" },
    ]);
  });

  it("keeps a big change without a step, once it has settled", () => {
    const moving = [3000, 8000, 14000].map(picture);
    const { picked } = pick([...times(4, picture()), ...moving, ...times(6, picture(14000))]);
    expect(picked).toEqual([
      { at: 0, why: "start" },
      { at: 1.75, why: "the screen changed" },
    ]);
  });

  it("leaves out the start when a step's frame follows at once", () => {
    const { picked } = pick([...times(2, picture()), ...times(6, picture(500))], [{ at: 0.6, why: "caption" }]);
    expect(picked).toEqual([{ at: 0.75, why: "caption" }]);
  });

  it("keeps how it ends, with steps too late for a frame of their own", () => {
    const { picked } = pick([...times(6, picture()), picture(12)], [{ at: 9, why: "click" }]);
    expect(picked.at(-1)).toEqual({ at: 1.5, why: "click" });
  });

  it("stops at a limit on a screen that never stops moving, and still sees the steps after it", () => {
    const moving = Array.from({ length: 1000 }, (_, i) => picture((i * 7919) % 50000));
    const { picked } = pick(moving, [{ at: 240, why: "click" }]);
    expect(picked.filter((p) => p.why === "the screen changed")).toHaveLength(24);
    expect(picked.some((p) => p.why === "click")).toBe(true);
  });
});

describe("which video", () => {
  const server = "https://pinmeld.test";
  const id = "0190a0b0-0000-7000-8000-000000000001";
  const path = `/api/docs/${id}/videos/${id}.webm`;
  it("knows a doc's video, however it's written", () => {
    for (const v of [path, `${server}${path}`, `![[video:${path}]]`, `![[video:${path}|The shop]]`])
      expect(docVideoPath(v, server)).toBe(path);
    for (const v of ["/api/me", `https://other.test${path}`, `/api/docs/../../videos/${id}.webm`, "/tmp/a.webm"])
      expect(docVideoPath(v, server)).toBeNull();
  });

  it("refuses other sites' videos", async () => {
    const api = { serverUrl: server } as Api;
    await expect(withVideo(api, "https://youtu.be/abc", async () => 1)).rejects.toThrow("Only files on this computer");
  });
});

// @vitest-environment node
import { mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { describe, expect, it, vi } from "vitest";
import type { Api } from "../src/api";
import type { ReviewBrowser } from "../src/browser";
import { addVideoToDoc } from "../src/docVideo";
import { reviewTools } from "../src/tools";

const dir = mkdtempSync(join(tmpdir(), "pinmeld-doc-video-"));
const file = join(dir, "page.webm");
writeFileSync(file, "webm");
const api = () => ({ post: vi.fn(async () => ({ url: "/api/docs/d1/videos/v1.webm" })) });
const context = { signal: new AbortController().signal, progress: () => undefined };

describe("adding a video to a doc", () => {
  it("uploads the file and gives the text that plays it", async () => {
    const a = api();
    expect(await addVideoToDoc(a as unknown as Api, "d1", file, "The [new] flow")).toBe(
      "![[video:/api/docs/d1/videos/v1.webm|The  new  flow]]",
    );
    expect(a.post).toHaveBeenCalledWith("/api/docs/d1/videos", expect.anything(), "video/webm");
    await expect(addVideoToDoc(a as unknown as Api, "d1", "/tmp/secrets.txt")).rejects.toThrow(".webm and .mp4");
  });

  it("takes the last recording, which is kept if the upload fails", async () => {
    const a = api();
    const browser = {
      recording: false,
      finishedRecording: { path: file },
      discardRecording: vi.fn(async () => undefined),
    };
    const tool = reviewTools(a as unknown as Api, browser as unknown as ReviewBrowser).find(
      (t) => t.name === "add_video_to_doc",
    )!;
    a.post.mockRejectedValueOnce(new Error("413"));
    await expect(tool.run({ doc_id: "d1" }, context)).rejects.toThrow("413");
    expect(browser.discardRecording).not.toHaveBeenCalled();
    expect(JSON.stringify(await tool.run({ doc_id: "d1" }, context))).toContain(
      "![[video:/api/docs/d1/videos/v1.webm]]",
    );
    expect(browser.discardRecording).toHaveBeenCalled();
  });

  it("keeps what was done in the recording, for review_video, after it's in the doc", async () => {
    const id = "0190a0b0-0000-7000-8000-000000000001";
    const url = `/api/docs/${id}/videos/${id}.webm`;
    const recording = { path: file, seconds: 3, captions: [], steps: [{ at: 1, what: "click text=Add" }] };
    const browser = {
      recording: false,
      finishedRecording: recording as typeof recording | null,
      discardRecording: async () => {
        browser.finishedRecording = null;
      },
    };
    const a = { serverUrl: "https://pinmeld.test", post: async () => ({ url }) };
    const tools = reviewTools(a as unknown as Api, browser as unknown as ReviewBrowser);
    const run = (name: string, args: object) => tools.find((t) => t.name === name)!.run({ ...args }, context);
    await run("add_video_to_doc", { doc_id: id });
    for (const video of [undefined, url, `![[video:${url}]]`])
      expect(JSON.stringify(await run("review_video", { video, view: "timeline" }))).toContain("0:01.0 click text=Add");
  });

  it("asks for a recording when there's none", async () => {
    const browser = { recording: false, finishedRecording: null } as unknown as ReviewBrowser;
    const tool = reviewTools(api() as unknown as Api, browser).find((t) => t.name === "add_video_to_doc")!;
    await expect(tool.run({ doc_id: "d1" }, context)).rejects.toThrow("No recording to add");
  });
});

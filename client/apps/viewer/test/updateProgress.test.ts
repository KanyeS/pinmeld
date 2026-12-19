import type { UpdatesResponse } from "@pinmeld/api";
import { describe, expect, it } from "vitest";
import { isUpdating, nextProgress, progressText, type UpdateProgress } from "../src/lib/updateProgress";

const server = (changes: Partial<UpdatesResponse> = {}) =>
  ({
    current: "0.6.0",
    updateAvailable: true,
    auto: false,
    installHour: 3,
    updater: { connected: true, nextAt: null },
    installRequested: null,
    installing: null,
    lastInstall: null,
    ...changes,
  }) as UpdatesResponse;
const installing = (step: "backup" | "download") =>
  server({ installRequested: "0.9.3", installing: { version: "0.9.3", step, since: "2026-12-20T00:00:00Z" } });
const asked = server({ installRequested: "0.9.3" });
const result = (ok: boolean, at: string) => ({ from: "0.6.0", to: "0.9.3", ok, message: "It didn't start.", at });

/** Plays the server's answers; null is it not answering. Gives the step after each. */
function play(...answers: (UpdatesResponse | null)[]) {
  let progress: UpdateProgress | null = null;
  let last = server();
  return answers.map((a) => {
    last = a ?? last;
    progress = nextProgress(progress, last, a !== null);
    return progress?.step ?? null;
  });
}

describe("following an update", () => {
  it("goes through each step, and takes the silence after the download as the restart", () => {
    expect(
      play(server(), asked, installing("backup"), installing("download"), null, null, server({ current: "0.9.3" })),
    ).toEqual([null, "waiting", "backup", "download", "restart", "restart", "done"]);
  });

  it("follows automatic installs nobody asked for here", () => {
    const auto = server({ installing: { version: "0.9.3", step: "download", since: "2026-12-20T03:00:00Z" } });
    expect(play(auto, null, server(), server({ lastInstall: result(false, "b") }))).toEqual([
      "download",
      "restart",
      "check",
      "failed",
    ]);
  });

  it("says when the old version was put back, and can be tried again", () => {
    const old = result(false, "a");
    const failed = server({ lastInstall: result(false, "b") });
    expect(
      play(
        { ...asked, lastInstall: old },
        { ...installing("download"), lastInstall: old },
        null,
        { ...asked, lastInstall: old },
        failed,
        failed,
        { ...asked, lastInstall: failed.lastInstall },
      ),
    ).toEqual(["waiting", "download", "restart", "check", "failed", "failed", "waiting"]);
  });

  it("doesn't take a hiccup while waiting, or with nothing going on, for a restart", () => {
    expect(play(server(), null, asked, null, asked)).toEqual([null, null, "waiting", "waiting", "waiting"]);
  });

  it("carries on when the server answers again mid-download", () => {
    expect(play(installing("download"), null, installing("download"))).toEqual(["download", "restart", "download"]);
  });

  it("says about when the updater starts", () => {
    const waiting = nextProgress(
      null,
      { ...asked, updater: { ...asked.updater, nextAt: "2026-12-20T00:03:30Z" } },
      true,
    )!;
    const now = Date.parse("2026-12-20T00:00:00Z");
    expect(isUpdating(waiting)).toBe(true);
    expect(progressText(waiting, now)).toContain("in about 4 minutes");
    expect(progressText(waiting, now + 600_000)).toContain("any moment now");
    expect(progressText({ ...waiting, nextAt: null }, now)).toContain("within ten minutes");
  });
});

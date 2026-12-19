import type { UpdatesResponse } from "@pinmeld/api";

/**
 * How far an update of Pinmeld has got, put together from the server's answers while it's up and from it not answering
 * while it restarts. Pure, and unit-tested in test/updateProgress.test.ts.
 */

/** The steps in order; `check` is the old version answering again after a restart, before the updater says why. */
export type UpdateStep = "waiting" | "backup" | "download" | "restart" | "check" | "done" | "failed";

export interface UpdateProgress {
  version: string;
  step: UpdateStep;
  /** When the updater should next ask what to do, while waiting for it. */
  nextAt: string | null;
  /** Why it failed. */
  message: string;
  /** The last install's time when this one was first seen, to tell its result from an older one's. */
  before: string | null;
}

export const isUpdating = (p: UpdateProgress | null): p is UpdateProgress =>
  p !== null && p.step !== "done" && p.step !== "failed";

/** The progress after the server answered (`answered`), or after it couldn't be reached (`u` is then its last answer). */
export function nextProgress(
  previous: UpdateProgress | null,
  u: UpdatesResponse,
  answered: boolean,
): UpdateProgress | null {
  const active = isUpdating(previous) ? previous : null;
  if (!answered) {
    // Not answering once an install has begun is the restart. While still waiting, it's only a hiccup.
    return active && active.step !== "waiting" ? { ...active, step: "restart" } : previous;
  }

  const at = (version: string, step: UpdateStep): UpdateProgress => ({
    version,
    step,
    nextAt: step === "waiting" ? (u.updater.nextAt ?? null) : null,
    message: "",
    before: active?.version === version ? active.before : (u.lastInstall?.at ?? null),
  });

  if (active) {
    if (u.current === active.version) return { ...active, step: "done" };
    const result = u.lastInstall;
    if (result && result.to === active.version && result.at !== active.before)
      return { ...active, step: result.ok ? "done" : "failed", message: result.message };
  }
  if (u.installing) return at(u.installing.version, u.installing.step);
  // It had begun, and the old version is running with nothing under way: it was put back, and the reason is on its way.
  if (active && active.step !== "waiting") return { ...active, step: "check" };
  if (u.installRequested) return at(u.installRequested, "waiting");
  return active ? null : previous;
}

/** What's happening, in a sentence. */
export function progressText(p: UpdateProgress, now: number): string {
  switch (p.step) {
    case "waiting":
      return `Waiting for the updater to start, ${startsIn(p.nextAt, now)}.`;
    case "backup":
      return "Backing up the database.";
    case "download":
      return "Downloading the new version. This can take a few minutes.";
    case "restart":
      return "Restarting. The server isn't answering for a moment, so people may see it reconnect.";
    case "check":
      return "The previous version is running again. Waiting for the updater to say why.";
    case "done":
      return `Pinmeld ${p.version} is running. Reload the page to use it.`;
    case "failed":
      return p.message || "The updater didn't say why. See its logs on the server.";
  }
}

function startsIn(nextAt: string | null, now: number): string {
  if (!nextAt) return "usually within ten minutes";
  const minutes = Math.ceil((new Date(nextAt).getTime() - now) / 60_000);
  return minutes <= 1 ? "any moment now" : `in about ${minutes} minutes`;
}

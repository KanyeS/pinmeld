import { checksToShow, commentToOpen, elementToShow } from "@pinmeld/overlay";
import type { LiveInit } from "./lib/live";
import type { Response } from "./lib/messages";
import type { RecorderState } from "./lib/recorder-protocol";
import { followStoredTheme } from "./lib/theme";
import { call, messageOf } from "./live/call";
import type { View } from "./live/context";
import { RecordingEffects } from "./live/recording-effects";
import { LiveSession } from "./live/session";
import { showChecklist } from "./live/showChecklist";
import { showElement } from "./live/showElement";
import { PresenceClient } from "./presence-page";

/**
 * The live content script's entry point (built as live.js). It loads on every http(s) page but stays invisible unless
 * the site has comments (the background checks only the origin) or the user chooses "Comment on this page" in the
 * toolbar popup. The panel itself is LiveSession (live/session.ts); live cursors are PresenceClient.
 */

declare global {
  var __pinmeldLive: boolean | undefined;
}

/**
 * The hidden directives "Open on the page", "Go to" and "Check on the page" add to an address, naming a comment to open,
 * an element to show or a checklist: all of them, as they may come together.
 */
const OPEN_DIRECTIVE = /:~:pinmeld=(?:comment|element|checks):[^#]*/;

let session: LiveSession | null = null;
let starting: Promise<void> | null = null;
/** Pinmeld was paused while this page was open: nothing starts again until the page reloads (and it won't load then). */
let paused = false;
/** Checks the address of single-page apps for comments, until a session starts. */
let watch = 0;
let presence: PresenceClient | null = null;

/** Starts the session with comments already loaded, or opens it (on `view`) if it's running. */
function startSession(load: () => Promise<LiveInit | null>, open: boolean, view: View = "comments"): Promise<void> {
  if (paused) return Promise.resolve();
  if (session) {
    if (open) session.open(view);
    return Promise.resolve();
  }
  // A quiet check is under way (the page has only just loaded): once it's done, open the session it started, or
  // start one that opens if it found nothing to show. Joining it as it is would start the session closed.
  if (starting && open) return starting.then(() => startSession(load, open, view));
  starting ??= (async () => {
    const init = await load();
    if (!init || paused) return;
    session = new LiveSession(init);
    await session.start(open, view);
  })().finally(() => {
    starting = null;
  });
  return starting;
}

/** Asks the background for this page's comments, as for "Comment on this page". */
function openPage(): Promise<LiveInit> {
  return call<LiveInit>({ type: "live.open", url: location.href });
}

/** Messages from our own extension only (the popup and background), never from pages. */
function fromUs(sender: chrome.runtime.MessageSender): boolean {
  return sender.id === chrome.runtime.id;
}

/** "Comment on this page" or "Activity log" from the toolbar popup. */
function listenForOpen(): void {
  chrome.runtime.onMessage.addListener((message: { type?: string; view?: View }, sender) => {
    if (!fromUs(sender) || message?.type !== "pinmeld.live.open") return;
    const view: View = message.view === "activity" ? "activity" : "comments";
    startSession(openPage, true, view).catch((e: unknown) => window.alert(`Pinmeld: ${messageOf(e)}`));
  });
}

/** "Open on the page" from the web viewer: the address carries a hidden directive naming the comment. */
function commentFromAddress(): string | null {
  const navigation = performance.getEntriesByType("navigation")[0] as PerformanceNavigationTiming | undefined;
  const wanted = commentToOpen(location.href, navigation?.name);
  if (wanted && location.href.includes(":~:pinmeld=")) {
    // This browser left the directive in the address: take it out, so the site never sees it.
    history.replaceState(history.state, "", location.href.replace(OPEN_DIRECTIVE, "").replace(/#$/, ""));
  }
  return wanted;
}

/**
 * "Go to" from a site map's problem, or "Check on the page" from its checklist: the address carries hidden directives
 * naming the element to show, and the map and route whose checklist goes with it.
 */
function elementFromAddress(): { element: string | null; checks: { docId: string; route: string } | null } {
  const navigation = performance.getEntriesByType("navigation")[0] as PerformanceNavigationTiming | undefined;
  const element = elementToShow(location.href, navigation?.name);
  const checks = checksToShow(location.href, navigation?.name);
  if ((element || checks) && location.href.includes(":~:pinmeld=")) {
    history.replaceState(history.state, "", location.href.replace(OPEN_DIRECTIVE, "").replace(/#$/, ""));
  }
  return { element, checks };
}

/**
 * The recorder, recording this tab: clicks and drawing shown on the page while it records, and the recording, once
 * it's made, attached to the comment being written. The recording carries on across page changes (it's made outside
 * the page): each page picks it up as it loads, with the comment it's for, and again when it's shown from the
 * browser's back/forward cache.
 */
function listenForRecordings(): void {
  const effects = new RecordingEffects();
  const pickUp = async (restored: boolean) => {
    const state = await call<RecorderState | null>({ type: "live.recorder" });
    effects.setRecording(state?.phase === "recording");
    if (!state) {
      if (restored) session?.recorderGone();
      return;
    }
    await startSession(openPage, false);
    // A quiet check that was already under way (and found nothing to show) doesn't start one: start it now.
    if (!session) await startSession(openPage, false);
    session?.resumeRecording(state);
  };
  void pickUp(false).catch(() => undefined);
  addEventListener("pageshow", (e) => {
    if (e.persisted) void pickUp(true).catch(() => undefined);
  });
  chrome.runtime.onMessage.addListener(
    (message: { type?: string; recordingId?: string; seconds?: number; recording?: boolean }, sender) => {
      if (!fromUs(sender)) return;
      if (message?.type === "pinmeld.recordingState") {
        effects.setRecording(message.recording === true);
        session?.recordingTab(message.recording === true);
      } else if (message?.type === "pinmeld.recordingDraw") effects.toggleDrawing();
      else if (message?.type === "pinmeld.recording" && message.recordingId)
        session?.recordingReady(message.recordingId, message.seconds ?? 0);
    },
  );
}

/** Live cursors: only in tabs where the user turned them on in the toolbar popup. The flag lasts until the tab closes. */
function startPresence(): void {
  const client = new PresenceClient(() => Array.from(document.querySelectorAll("pinmeld-live, pinmeld-bubbles")));
  presence = client;
  chrome.runtime.onMessage.addListener((message: { type?: string; on?: boolean }, sender) => {
    if (!fromUs(sender) || message?.type !== "pinmeld.presence") return;
    if (message.on && !paused) client.start();
    else client.stop();
  });
  void chrome.runtime
    .sendMessage({ type: "presence.status" })
    .then((response: Response<boolean> | undefined) => {
      if (response?.ok && response.value && !paused) client.start();
    })
    .catch(() => undefined);
}

/** Paused from the toolbar: take everything off this page and stop following it. */
function listenForPause(): void {
  chrome.runtime.onMessage.addListener((message: { type?: string }, sender) => {
    if (!fromUs(sender) || message?.type !== "pinmeld.paused") return;
    paused = true;
    window.clearInterval(watch);
    presence?.stop();
    session?.stop();
    session = null;
  });
}

if (!globalThis.__pinmeldLive && window.top === window) {
  globalThis.__pinmeldLive = true;
  // The panel and bubbles go light or dark as chosen in the popup's settings.
  followStoredTheme();
  listenForPause();
  listenForOpen();
  listenForRecordings();

  const { element, checks } = elementFromAddress();
  if (element) void showElement(element).catch(() => undefined);
  if (checks) void showChecklist(checks.docId, checks.route, element).catch(() => undefined);

  const wanted = commentFromAddress();
  if (wanted) {
    void startSession(openPage, true)
      .then(() => session?.focusComment(wanted))
      .catch(() => undefined);
  } else {
    // Automatically, only if this site has comments, or this page is a pull request with comments linked to it (the
    // background checks both locally before asking about this page).
    const retryDelays = [250, 500, 1000, 2000, 4000];
    let failedChecks = 0;
    let retry: number | undefined;
    const check = () => {
      if (session || paused) return;
      void startSession(() => call<LiveInit | null>({ type: "live.check", url: location.href }), false).then(
        () => {
          if (retry !== undefined) window.clearTimeout(retry);
          retry = undefined;
          failedChecks = 0;
        },
        () => {
          if (retry !== undefined || failedChecks >= retryDelays.length) return;
          retry = window.setTimeout(() => {
            retry = undefined;
            check();
          }, retryDelays[failedChecks++]!);
        },
      );
    };
    void check();
    // Sites like GitHub change pages without reloading: check again when the address changes, until a session starts.
    let checked = location.href;
    watch = window.setInterval(() => {
      if (session || paused) {
        window.clearInterval(watch);
        return;
      }
      if (location.href === checked || starting) return;
      checked = location.href;
      void check();
    }, 1500);
  }

  startPresence();
}

import { getSettings, isPaused } from "./settings";

/** The script that shows comments on live pages: which sites it runs on, and putting it in a tab now. */

const SCRIPT_ID = "pinmeld-live";
const CAPTURE_SCRIPT_ID = "pinmeld-capture";
const ALL_SITES = ["https://*/*", "http://*/*"];

export async function signedIn(): Promise<boolean> {
  const { serverUrl, tokens } = await getSettings();
  return Boolean(serverUrl && tokens);
}

/* -------------------------------------------------------------- the content scripts */

/**
 * Registers the live script for every site (if the user granted site access), or unregisters it when signed out or
 * paused, so no Pinmeld code loads on pages at all.
 */
export async function syncLiveScript(): Promise<void> {
  const allowed =
    (await signedIn()) && !(await isPaused()) && (await chrome.permissions.contains({ origins: ALL_SITES }));
  const registered = await chrome.scripting.getRegisteredContentScripts({ ids: [SCRIPT_ID, CAPTURE_SCRIPT_ID] });
  const existing = registered.map((s) => s.id);
  if (!allowed) {
    if (existing.length > 0) await chrome.scripting.unregisterContentScripts({ ids: existing });
    return;
  }
  const missing: chrome.scripting.RegisteredContentScript[] = [];
  if (!existing.includes(SCRIPT_ID)) {
    missing.push({
      id: SCRIPT_ID,
      matches: ALL_SITES,
      js: ["live.js"],
      runAt: "document_idle",
      allFrames: false,
      persistAcrossSessions: true,
    });
  }
  // Keeps the page's last few console errors and failed requests, in the page, for bug reports (capture-main.ts).
  if (!existing.includes(CAPTURE_SCRIPT_ID)) {
    missing.push({
      id: CAPTURE_SCRIPT_ID,
      matches: ALL_SITES,
      js: ["capture.js"],
      runAt: "document_start",
      allFrames: false,
      persistAcrossSessions: true,
      world: "MAIN",
    });
  }
  if (missing.length > 0) await chrome.scripting.registerContentScripts(missing);
}

/** Opens the live panel in a tab, injecting the script first if the page loaded before it was registered. */
export async function openLiveInTab(tabId: number, view: "comments" | "activity" = "comments"): Promise<void> {
  await chrome.scripting.executeScript({ target: { tabId }, files: ["live.js"] }); // a no-op if it's already there
  await chrome.tabs.sendMessage(tabId, { type: "pinmeld.live.open", view });
}

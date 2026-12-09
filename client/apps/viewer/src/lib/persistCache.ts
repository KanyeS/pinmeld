import { isDesktop } from "@pinmeld/docs/host";
import { type DehydratedState, dehydrate, hydrate, type QueryClient } from "@tanstack/react-query";
import { ApiError } from "./api";

/**
 * In the desktop app, what the viewer last showed is kept in IndexedDB and put back before the first render, so the
 * app opens straight onto the person's data and refreshes it behind (restored data counts as stale). It's kept per
 * build of the viewer, since another build may expect another shape; for at most a week; and only for the person
 * signed in: signing out, or the server no longer accepting the sign-in, forgets it.
 *
 * Browsers don't keep it: a shared computer's browser would hold someone's data after their session ended.
 */

const DB = "pinmeld";
const STORE = "cache";
const KEY = "queries";
const MAX_AGE_MS = 7 * 24 * 60 * 60 * 1000;
/** How long the first render waits for the saved data before going ahead without it. */
const RESTORE_WAIT_MS = 300;
const SAVE_DELAY_MS = 1000;

/** Changes with every build of the viewer: this module's own file name carries the build's content hash. */
export const BUILD = import.meta.url;

export interface Saved {
  build: string;
  savedAt: number;
  state: DehydratedState;
}

/** Whether saved data can be put back: from this build and recent enough. Unit-tested. */
export function usable(saved: Saved | undefined, build: string, now: number): saved is Saved {
  return !!saved && saved.build === build && now - saved.savedAt >= 0 && now - saved.savedAt < MAX_AGE_MS;
}

function open(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open(DB, 1);
    request.onupgradeneeded = () => request.result.createObjectStore(STORE);
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error);
  });
}

async function run<T>(mode: IDBTransactionMode, use: (store: IDBObjectStore) => IDBRequest<T>): Promise<T> {
  const db = await open();
  try {
    return await new Promise<T>((resolve, reject) => {
      const request = use(db.transaction(STORE, mode).objectStore(STORE));
      request.onsuccess = () => resolve(request.result);
      request.onerror = () => reject(request.error);
    });
  } finally {
    db.close();
  }
}

/** Puts back the saved data, waiting at most a moment for it. Never throws. */
export async function restoreCache(client: QueryClient): Promise<void> {
  const read = run<Saved | undefined>("readonly", (s) => s.get(KEY)).then(
    (saved) => {
      if (usable(saved, BUILD, Date.now())) hydrate(client, saved.state);
    },
    (e) => console.warn("Couldn't read the saved data:", e),
  );
  await Promise.race([read, new Promise((r) => setTimeout(r, RESTORE_WAIT_MS))]);
}

/** Set once the person signs out or the server stops accepting them: nothing more is saved from this page. */
let forgotten = false;

/** Forgets the saved data, and saves no more from this page (on signing out). */
export function forgetCache(): Promise<void> {
  forgotten = true;
  if (!isDesktop()) return Promise.resolve();
  return run("readwrite", (s) => s.delete(KEY)).then(
    () => undefined,
    () => undefined,
  );
}

/** Saves the data a moment after it changes, and when the window is hidden or closed. */
export function keepCache(client: QueryClient): () => void {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const save = () => {
    clearTimeout(timer);
    timer = undefined;
    if (forgotten) return;
    const saved: Saved = { build: BUILD, savedAt: Date.now(), state: dehydrate(client) };
    run("readwrite", (s) => s.put(saved, KEY)).catch((e) => console.warn("Couldn't save the data:", e));
  };
  const unsubscribe = client.getQueryCache().subscribe((event) => {
    // Not signed in (any more): nothing of this person's is kept.
    const error = event.query.state.error;
    if (event.query.queryHash === '["me"]' && error instanceof ApiError && error.status === 401) {
      clearTimeout(timer);
      void forgetCache();
      return;
    }
    if (forgotten || event.type !== "updated" || event.action.type !== "success") return;
    timer ??= setTimeout(save, SAVE_DELAY_MS);
  });
  const hidden = () => {
    if (document.visibilityState === "hidden" && timer) save();
  };
  const leaving = () => timer && save();
  document.addEventListener("visibilitychange", hidden);
  window.addEventListener("pagehide", leaving);
  return () => {
    unsubscribe();
    clearTimeout(timer);
    document.removeEventListener("visibilitychange", hidden);
    window.removeEventListener("pagehide", leaving);
  };
}

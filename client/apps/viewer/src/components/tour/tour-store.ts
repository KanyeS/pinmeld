import { useSyncExternalStore } from "react";

/**
 * Which tour is open, if any (the welcome tour or one page's), and which page tour the page on screen offers, for the
 * account menu's "Tour this page". One store for the whole app.
 */
interface TourState {
  active: string | null;
  page: string | null;
}

let state: TourState = { active: null, page: null };
const listeners = new Set<() => void>();

function set(next: Partial<TourState>) {
  state = { ...state, ...next };
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

export const openTour = (id: string) => set({ active: id });
export const closeTour = () => set({ active: null });
export const activeTour = () => state.active;

export function useActiveTour(): string | null {
  return useSyncExternalStore(subscribe, () => state.active);
}

/** The page on screen offers this tour (null when it's gone). */
export function setPageTour(id: string | null) {
  if (state.page !== id) set({ page: id });
}

export function usePageTourId(): string | null {
  return useSyncExternalStore(subscribe, () => state.page);
}

/** Page tours seen, kept in this browser (or desktop app), per person. */
const seenKey = (userId: string) => `pinmeld.toursSeen.${userId}`;

export function hasSeenTour(userId: string, id: string): boolean {
  try {
    return (JSON.parse(localStorage.getItem(seenKey(userId)) ?? "[]") as string[]).includes(id);
  } catch {
    return false;
  }
}

export function markTourSeen(userId: string, id: string) {
  try {
    const seen = new Set(JSON.parse(localStorage.getItem(seenKey(userId)) ?? "[]") as string[]);
    seen.add(id);
    localStorage.setItem(seenKey(userId), JSON.stringify([...seen]));
  } catch {
    // Storage full or off: at worst it opens once more.
  }
}

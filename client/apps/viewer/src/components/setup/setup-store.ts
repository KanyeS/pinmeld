import { useSyncExternalStore } from "react";

/** Whether the setup guide is open, and the step asked for: one guide for the whole app, opened from anywhere. */
interface SetupOpen {
  isOpen: boolean;
  step?: string | undefined;
}

let current: SetupOpen = { isOpen: false };
const listeners = new Set<() => void>();

function set(next: SetupOpen) {
  current = next;
  for (const listener of listeners) listener();
}

/** Opens the guide, on `step` if given, otherwise where it was left. */
export function openSetup(step?: string) {
  set({ isOpen: true, step });
}

export function closeSetup() {
  set({ isOpen: false });
}

export function useSetupOpen(): SetupOpen {
  return useSyncExternalStore(
    (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    () => current,
  );
}

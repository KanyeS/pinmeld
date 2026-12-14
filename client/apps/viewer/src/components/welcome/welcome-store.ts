import { useSyncExternalStore } from "react";

/** Whether the welcome guide is open: one for the whole app, opened by itself once or from the account menu. */
let open = false;
const listeners = new Set<() => void>();

function set(next: boolean) {
  open = next;
  for (const listener of listeners) listener();
}

export const openWelcome = () => set(true);
export const closeWelcome = () => set(false);

export function useWelcomeOpen(): boolean {
  return useSyncExternalStore(
    (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    () => open,
  );
}

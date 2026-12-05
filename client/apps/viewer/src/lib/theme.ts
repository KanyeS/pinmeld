import {
  followColorScheme,
  onThemeChange,
  parseThemeChoice,
  setThemeChoice,
  type ThemeChoice,
  themeChoice,
} from "@pinmeld/overlay";
import { useSyncExternalStore } from "react";

/** The person's light/dark choice in the viewer, kept in this browser (and followed by its other tabs). */

const THEME_KEY = "pinmeld.theme";

/** Applies the remembered choice before the first paint, and keeps the page in it from then on. */
export function followTheme(): void {
  try {
    setThemeChoice(parseThemeChoice(localStorage.getItem(THEME_KEY)));
  } catch {
    // Storage blocked: follow the system.
  }
  followColorScheme(document.documentElement);
  // Another tab changed it.
  window.addEventListener("storage", (e) => {
    if (e.key === THEME_KEY) setThemeChoice(parseThemeChoice(e.newValue));
  });
}

export function chooseTheme(choice: ThemeChoice): void {
  setThemeChoice(choice);
  try {
    if (choice === "system") localStorage.removeItem(THEME_KEY);
    else localStorage.setItem(THEME_KEY, choice);
  } catch {
    // Storage blocked: it lasts until the page is closed.
  }
}

/** The current choice, re-rendering when it changes. */
export function useThemeChoice(): ThemeChoice {
  return useSyncExternalStore(onThemeChange, themeChoice);
}

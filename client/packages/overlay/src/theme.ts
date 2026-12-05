/**
 * Light or dark: the person's choice of theme, shared by everything on one page (the viewer, the extension's popup and
 * its panels on pages). "system" follows the computer's setting. Where the choice is kept is up to the app (the viewer
 * in localStorage, the extension in chrome.storage); it tells this module with setThemeChoice.
 */

export type ThemeChoice = "system" | "light" | "dark";
export const THEME_CHOICES: readonly ThemeChoice[] = ["system", "light", "dark"];

const DARK_QUERY = "(prefers-color-scheme: dark)";

let choice: ThemeChoice = "system";
const listeners = new Set<() => void>();

/** A stored value as a choice: anything unknown (or nothing) is "system". */
export function parseThemeChoice(value: unknown): ThemeChoice {
  return value === "light" || value === "dark" ? value : "system";
}

export function themeChoice(): ThemeChoice {
  return choice;
}

export function setThemeChoice(next: ThemeChoice): void {
  if (next === choice) return;
  choice = next;
  for (const listener of [...listeners]) listener();
}

/** Whether the dark palette applies now. */
export function isDark(): boolean {
  return choice === "system" ? matchMedia(DARK_QUERY).matches : choice === "dark";
}

/** Calls `listener` when the choice or the system setting changes. Returns a stop function. */
export function onThemeChange(listener: () => void): () => void {
  const media = matchMedia(DARK_QUERY);
  media.addEventListener("change", listener);
  listeners.add(listener);
  return () => {
    media.removeEventListener("change", listener);
    listeners.delete(listener);
  };
}

/**
 * Applies the theme's dark palette to an element (a page's <html>, or a shadow host whose tokens live under
 * `:host(.dark)`), now and whenever the choice or the system setting changes.
 */
export function followColorScheme(host: HTMLElement): () => void {
  const apply = () => host.classList.toggle("dark", isDark());
  apply();
  return onThemeChange(apply);
}

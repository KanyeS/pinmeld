import { parseThemeChoice, setThemeChoice, type ThemeChoice } from "@pinmeld/overlay";

/**
 * The person's light/dark choice in the extension, chosen in the popup's settings and kept in chrome.storage, so the
 * popup, its pages and the panels on pages all follow it (and change together when it changes). Unset is "system".
 */

/** Where the choice is kept in chrome.storage.local. */
export const THEME_KEY = "theme";

/** Keeps this page's theme choice in step with the stored one. Pages apply it with followColorScheme. */
export function followStoredTheme(): void {
  void chrome.storage.local.get(THEME_KEY).then((stored) => setThemeChoice(parseThemeChoice(stored[THEME_KEY])));
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === "local" && THEME_KEY in changes) setThemeChoice(parseThemeChoice(changes[THEME_KEY]?.newValue));
  });
}

export async function chooseTheme(choice: ThemeChoice): Promise<void> {
  setThemeChoice(choice);
  if (choice === "system") await chrome.storage.local.remove(THEME_KEY);
  else await chrome.storage.local.set({ [THEME_KEY]: choice });
}

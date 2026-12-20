import { createRequire } from "node:module";
import { type Browser, chromium } from "playwright-core";

/** Starting the browser, and what to do when there isn't one. */

/** How to install the Chromium that this playwright-core needs. */
export const INSTALL_BROWSER = `npx -y playwright-core@${createRequire(import.meta.url)("playwright-core/package.json").version} install chromium`;

/** Starts Playwright's Chromium, or says how to install it. */
export async function launch(headless: boolean): Promise<Browser> {
  try {
    return await chromium.launch({ headless });
  } catch (error) {
    const first = error instanceof Error ? (error.message.split("\n")[0] ?? "") : String(error);
    if (!headless && /display|XServer|headed/i.test(first)) {
      throw new Error(
        "There's no screen to show a window on here, so you can't sign in to the site from this session.",
      );
    }
    throw new Error(`Couldn't start Chromium (${first}). Install it with: ${INSTALL_BROWSER}`);
  }
}

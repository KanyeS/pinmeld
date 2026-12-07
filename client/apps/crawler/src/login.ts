import type { Locator, Page } from "playwright-core";
import { totp } from "./totp";

export interface FormLogin {
  url: string;
  username: string;
  password: string;
  totp?: string | null;
}

/** Fields that take a username or email. */
const USERNAME = [
  'input[autocomplete="username"]',
  'input[autocomplete="email"]',
  'input[type="email"]',
  'input[name*="user" i]',
  'input[name*="email" i]',
  'input[name*="login" i]',
  'input[id*="user" i]',
  'input[id*="email" i]',
  'input[id*="login" i]',
].join(", ");

/** Fields that take a one-time code. */
const ONE_TIME_CODE = [
  'input[autocomplete="one-time-code"]',
  'input[name*="otp" i]',
  'input[name*="totp" i]',
  'input[name*="code" i]',
  'input[id*="otp" i]',
  'input[id*="code" i]',
  'input[inputmode="numeric"]',
].join(", ");

const STEP_MS = 10_000;

/**
 * Signs in with a test account the way a person would: the sign-in page, the username (and Next, when the password is
 * on a second step), the password, Enter, and a one-time code when one is asked for. Throws with a sentence for the run's
 * note when it doesn't work.
 */
export async function signIn(page: Page, login: FormLogin): Promise<void> {
  await page.goto(login.url, { waitUntil: "load", timeout: 20_000 });
  const password = page.locator('input[type="password"]').filter({ visible: true }).first();
  const username = page.locator(USERNAME).filter({ visible: true }).first();

  if (!(await visible(username)) && !(await visible(password)))
    throw new Error(`There's no sign-in form at ${login.url}: no username or password field was found.`);
  if (await visible(username)) {
    await username.fill(login.username);
    // Some sign-ins ask for the password on a second step.
    if (!(await visible(password))) {
      await username.press("Enter");
      await password.waitFor({ state: "visible", timeout: STEP_MS }).catch(() => {
        throw new Error("After the username, the sign-in page didn't ask for a password.");
      });
    }
  }
  await password.fill(login.password);
  await settled(page, () => password.press("Enter"));

  if (login.totp) {
    const code = page.locator(ONE_TIME_CODE).filter({ visible: true }).first();
    if (
      await code.waitFor({ state: "visible", timeout: STEP_MS }).then(
        () => true,
        () => false,
      )
    ) {
      await code.fill(totp(login.totp));
      await settled(page, () => code.press("Enter"));
    }
  }

  if (await visible(page.locator('input[type="password"]').filter({ visible: true }).first()))
    throw new Error(
      "Signing in didn't work: the sign-in form was still showing afterwards. Check the username and password.",
    );
}

async function visible(locator: Locator): Promise<boolean> {
  return locator.isVisible().catch(() => false);
}

/** Does `action` and waits for whatever it set off (a new page, or the app moving on) to finish. */
async function settled(page: Page, action: () => Promise<void>): Promise<void> {
  const navigated = page.waitForNavigation({ waitUntil: "load", timeout: STEP_MS }).catch(() => undefined);
  await action();
  await navigated;
  await page.waitForLoadState("networkidle", { timeout: STEP_MS }).catch(() => undefined);
}

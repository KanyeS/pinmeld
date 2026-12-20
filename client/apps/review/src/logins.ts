import { asObject, isString } from "@pinmeld/json";
import type { BrowserContext, Cookie, Page } from "playwright-core";

/**
 * Sign-ins to the sites being reviewed: what's kept of them, and telling a login page from a signed-in one.
 * Unit-tested: test/logins.test.ts.
 *
 * The kept state has Playwright's storage-state shape, but it's never read with context.storageState(): for every
 * origin the context has been to that no tab is on now (an SSO provider, a support-login host), that opens a new tab,
 * loads the origin and closes it again. In the visible sign-in window those tabs flash beside the person's, every time
 * the state is read. snapshot() reads cookies from the context and local storage only from the tabs already open.
 */

export type StorageState = Awaited<ReturnType<BrowserContext["storageState"]>>;
export type OriginState = StorageState["origins"][number];

/** Whether a saved file holds a storage state. Its cookies and origins are Playwright's own, so only the outline is checked. */
export function isStorageState(value: unknown): value is StorageState {
  const state = asObject(value);
  return (
    Array.isArray(state.cookies) &&
    state.cookies.every((c) => isString(asObject(c).name) && isString(asObject(c).value)) &&
    Array.isArray(state.origins) &&
    state.origins.every((o) => isString(asObject(o).origin) && Array.isArray(asObject(o).localStorage))
  );
}

/**
 * The site a host belongs to, near enough: its last two labels (example.com for app.staging.example.com), or three
 * under a two-letter country code with a short second label (example.co.uk). IP addresses and single labels as they are.
 */
export function siteOf(host: string): string {
  const name = host.toLowerCase().replace(/\.$/, "");
  if (/^[\d.]+$/.test(name) || name.includes(":") || !name.includes(".")) return name;
  const labels = name.split(".");
  const [second = "", top = ""] = labels.slice(-2);
  const keep = top.length === 2 && second.length <= 3 && labels.length > 2 ? 3 : 2;
  return labels.slice(-keep).join(".");
}

/** Hosts of well-known sign-in providers. */
const PROVIDERS =
  /(^|\.)(jumpcloud\.com|okta\.com|oktapreview\.com|okta-emea\.com|auth0\.com|onelogin\.com|login\.microsoftonline\.com|login\.live\.com|accounts\.google\.com|duosecurity\.com|pingidentity\.com|pingone\.com|authentik\.|keycloak\.|cognito\.amazonaws\.com|amazoncognito\.com|clerk\.accounts\.dev|workos\.com)$/i;
const LOGIN_HOST = /^(login|signin|sign-in|sso|auth|id|idp|accounts?|identity|adfs)\./i;
const LOGIN_PATH =
  /(^|[/_.-])(log-?in|log-?on|sign-?in|sign-?on|sso|saml2?|oauth2?|openid|oidc|authorize|authenticate|auth|cas|adfs|mfa|2fa|otp|session\/new|sessions\/new|users\/sign_in)([/_.?-]|$)/i;

/**
 * Why this looks like a login page, or null if it doesn't: a sign-in provider's address, a login-ish path
 * (/login, /signin, /sso, /oauth/authorize…), or a password field on the page.
 */
export function loginReason(url: string, hasPasswordField: boolean): string | null {
  let address: URL;
  try {
    address = new URL(url);
  } catch {
    return null;
  }
  if (PROVIDERS.test(address.hostname)) return `it's on ${address.hostname}, a sign-in provider`;
  if (LOGIN_HOST.test(address.hostname)) return `it's on ${address.hostname}`;
  if (LOGIN_PATH.test(address.pathname)) return `its address is ${address.pathname}`;
  if (hasPasswordField) return "it has a password field";
  return null;
}

/** The page's state, for telling a login page; null if it can't be read now (loading, a dialog open…). */
export async function readPage(page: Page): Promise<{ url: string; ready: boolean; password: boolean } | null> {
  const url = page.url();
  const read = page
    .evaluate(() => ({
      ready: document.readyState === "complete",
      password: [...document.querySelectorAll("input[type=password]")].some(
        (el) => (el as HTMLElement).getClientRects().length > 0,
      ),
    }))
    .catch(() => null);
  const result = await withTimeout(read, 2000, null);
  return result ? { url, ...result } : null;
}

/** Why the open page looks like a login page, or null. */
export async function pageLoginReason(page: Page): Promise<string | null> {
  const read = await readPage(page);
  return loginReason(page.url(), read?.password ?? false);
}

/** One cookie, as a string that changes when anything about it does. */
export const cookieKey = (c: Cookie): string => `${c.domain}\t${c.path}\t${c.name}\t${c.value}\t${c.expires}`;

/** Whether some cookie for `site` is new or changed since `before` (cookie keys). */
export function cookiesChangedOn(before: ReadonlySet<string>, after: Cookie[], site: string): boolean {
  return after.some((c) => siteOf(c.domain.replace(/^\./, "")) === site && !before.has(cookieKey(c)));
}

/**
 * Whether fetching `url` in the context's session (its cookies, without opening a tab) gets the page rather than a
 * login: a 2xx without a password field, or a redirect within the site that isn't to a login page.
 */
export async function requestShowsSignedIn(context: BrowserContext, url: string): Promise<boolean> {
  try {
    const response = await context.request.get(url, { maxRedirects: 0, failOnStatusCode: false, timeout: 10_000 });
    const status = response.status();
    if (status >= 200 && status < 300) {
      const body = await response.text().catch(() => "");
      return loginReason(url, /<input[^>]*type\s*=\s*["']?password/i.test(body)) === null;
    }
    if (status >= 300 && status < 400) {
      const location = response.headers().location;
      if (!location) return false;
      const to = new URL(location, url);
      return siteOf(to.hostname) === siteOf(new URL(url).hostname) && loginReason(to.href, false) === null;
    }
    return false;
  } catch {
    return false;
  }
}

/**
 * The context's sign-ins: all its cookies, and local storage from the tabs open now (`known` keeps each origin's last
 * one, so origins no tab is on keep what they had). Opens nothing.
 */
export async function snapshot(context: BrowserContext, known: Map<string, OriginState>): Promise<StorageState> {
  for (const page of context.pages()) {
    let origin: string;
    try {
      origin = new URL(page.url()).origin;
    } catch {
      continue;
    }
    if (!origin.startsWith("http")) continue;
    const read: Promise<{ name: string; value: string }[] | null> = page
      .evaluate(() =>
        Object.keys(window.localStorage).map((name) => ({ name, value: window.localStorage.getItem(name) ?? "" })),
      )
      .catch(() => null);
    const entries = await withTimeout(read, 2000, null);
    // The page may have moved on while it was read.
    if (entries && new URL(page.url()).origin === origin) known.set(origin, { origin, localStorage: entries });
  }
  return {
    cookies: await context.cookies(),
    origins: [...known.values()].filter((o) => o.localStorage.length > 0),
  };
}

/** The origins of a kept state, to carry on from. */
export function knownOrigins(state: StorageState | null): Map<string, OriginState> {
  return new Map((state?.origins ?? []).map((o) => [o.origin, o]));
}

export function withTimeout<T>(work: Promise<T>, ms: number, fallback: T): Promise<T> {
  let timer: NodeJS.Timeout | undefined;
  return Promise.race([
    work.finally(() => clearTimeout(timer)),
    new Promise<T>((resolve) => {
      timer = setTimeout(() => resolve(fallback), ms);
    }),
  ]);
}

/**
 * A bar along the bottom of each page in the sign-in window, so the person knows what it's for and when they're done.
 * It lets clicks through, so it never gets in the way of the site's own buttons.
 */
export const SIGNED_IN_FLAG = "__pinmeldSignedIn";
export const BANNER_SCRIPT = `(() => {
  if (window.top !== window) return;
  const show = () => {
    if (!document.body) return;
    let bar = document.getElementById("pinmeld-sign-in-banner");
    if (!bar) {
      bar = document.createElement("div");
      bar.id = "pinmeld-sign-in-banner";
      bar.setAttribute("role", "status");
      bar.style.cssText = "all:initial;position:fixed;left:0;right:0;bottom:0;z-index:2147483647;pointer-events:none;" +
        "font:14px/1.4 system-ui,sans-serif;padding:8px 14px;color:#fff;text-align:center;box-shadow:0 -1px 4px rgba(0,0,0,.3)";
      document.body.append(bar);
    }
    const done = globalThis[${JSON.stringify(SIGNED_IN_FLAG)}] === true;
    bar.style.background = done ? "#15803d" : "#b45309";
    bar.textContent = done
      ? "Signed in. Claude carries on with this sign-in; you can close this window."
      : "Sign in to the site in this window. Claude carries on as soon as you're signed in.";
  };
  globalThis.__pinmeldSignInBanner = show;
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", show);
  else show();
})();`;

import type { CollectedPage } from "./collect";
import { pageUrl, sameKey } from "./urls";

/**
 * Signing in partway: a long crawl can outlast the site's sign-in, after which every page sends the browser to the
 * sign-in page. The crawl watches for that (see `CrawlOptions.session`): a page that lands on something like a sign-in
 * page is a hint, checked by opening again a page that read fine before. If that one now lands on sign-in too, the
 * sign-in has ended, and the crawl signs in again (or asks the person to) and opens the page again.
 */

/** What the extension says of a page that sent the browser to another site, where it can't read it. */
export const LEFT_SITE = "The page sent the browser to another site (often a sign-in page), so Pinmeld didn't read it.";

/** Paths of sign-in pages. */
const SIGN_IN_PATH =
  /(^|[/_.-])(log-?in|sign-?in|signon|sso|auth|authenticate|authorize|oauth2?|session|account\/login|users\/sign_in|cas)([/_.?-]|$)/i;

/**
 * Whether a page looks like a sign-in page rather than the page that was asked for: it sent the browser to another site
 * (where the extension can't read it), it landed on the map's sign-in page, or it shows a password field, or it was sent
 * to another address that looks like sign-in. A hint only: a site's own sign-in page, linked from its header, looks the
 * same. The crawl checks before acting on it.
 */
export function looksLikeSignIn(result: CollectedPage | string, requested: string, signInUrl?: string | null): boolean {
  if (typeof result === "string") return result === LEFT_SITE;
  if (atSignInPage(result, requested, signInUrl)) return true;
  if (result.passwordField === true) return true;
  let landed: URL;
  try {
    landed = new URL(result.url);
  } catch {
    return false;
  }
  const moved = !samePage(result.url, requested);
  return moved && SIGN_IN_PATH.test(landed.pathname);
}

/** Whether it landed on the map's own sign-in page: sure enough to sign in again without checking first. */
export function atSignInPage(result: CollectedPage | string, requested: string, signInUrl?: string | null): boolean {
  return (
    typeof result !== "string" && !!signInUrl && samePage(result.url, signInUrl) && !samePage(requested, signInUrl)
  );
}

/** Two addresses of the same page: the same origin and path (no query or fragment, no trailing slash). */
function samePage(a: string, b: string): boolean {
  try {
    const x = new URL(a);
    const y = new URL(b);
    if (x.origin !== y.origin) return false;
    const pa = pageUrl(a, a, x.origin);
    const pb = pageUrl(b, b, y.origin);
    if (pa && pb) return sameKey(pa) === sameKey(pb);
    return x.pathname.replace(/\/$/, "") === y.pathname.replace(/\/$/, "");
  } catch {
    return false;
  }
}

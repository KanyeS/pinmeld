// @vitest-environment node
import { execFileSync } from "node:child_process";
import { existsSync, mkdtempSync, readFileSync, statSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { type Browser, chromium } from "playwright-core";
import { afterEach, describe, expect, it } from "vitest";
import { ReviewBrowser } from "../src/browser";
import { pageLoginReason, type StorageState } from "../src/logins";
import { saveRecording } from "../src/recordings";
import { type SsoSite, ssoSite } from "./sso-site";

/**
 * The review browser in a real Chromium, against a pretend site behind single sign-on on another domain (sso-site.ts).
 * The sign-in "window" runs headless unless PINMELD_TEST_HEADED=1; the pretend provider signs the person in by itself.
 * Skipped where Playwright's Chromium isn't installed.
 */

const PAGE_SCRIPT = fileURLToPath(new URL("../../../../claude-plugin/review/page.js", import.meta.url));
const hasChromium = existsSync(chromium.executablePath());
const hasFfprobe = (() => {
  try {
    execFileSync("ffprobe", ["-version"]);
    return true;
  } catch {
    return false;
  }
})();

let site: SsoSite;
let browser: ReviewBrowser;
/** Browsers started for sign-in windows, with the page tabs each one opened (counted by Chromium, not Playwright). */
let windows: { browser: Browser; tabs: string[] }[];

async function setUp(personMs = 1500) {
  site = await ssoSite(personMs);
  windows = [];
  const logins = join(mkdtempSync(join(tmpdir(), "pinmeld-review-it-")), "sites.json");
  browser = new ReviewBrowser({
    pageScript: PAGE_SCRIPT,
    headless: true,
    siteLogins: logins,
    launch: async (headless) => {
      const launched = await chromium.launch({ headless: headless || process.env.PINMELD_TEST_HEADED !== "1" });
      if (!headless) {
        const window = { browser: launched, tabs: [] as string[] };
        windows.push(window);
        const cdp = await launched.newBrowserCDPSession();
        cdp.on("Target.targetCreated", (e) => {
          if (e.targetInfo.type === "page") window.tabs.push(e.targetInfo.url || "(new tab)");
        });
        await cdp.send("Target.setDiscoverTargets", { discover: true });
      }
      return launched;
    },
  });
  return logins;
}

const saved = (file: string) => JSON.parse(readFileSync(file, "utf8")) as StorageState;
const hasSession = (state: StorageState) => state.cookies.some((c) => c.name === "sid" && c.value === "valid");
const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

afterEach(async () => {
  await browser?.close();
  await site?.close();
});

describe.skipIf(!hasChromium)("the review browser, on a site behind SSO on another domain", () => {
  it("says when open_page lands on a login page", async () => {
    await setUp();
    const page = await browser.open(`${site.app}/admin`);
    expect(page.url()).toBe(`${site.app}/login?next=/admin`);
    expect(await pageLoginReason(page)).toBe("its address is /login");
    await browser.open(`${site.app}/elsewhere`);
    expect(await pageLoginReason(browser.page())).toBeNull();
  }, 30_000);

  it("signs in through the provider and back in one tab, returns once signed in, and keeps it", async () => {
    const logins = await setUp();
    await browser.open(`${site.app}/admin`);
    const progress: string[] = [];
    const result = await browser.signInToSite({
      url: `${site.app}/support-login`,
      progress: (m) => progress.push(m),
    });

    expect(result).toEqual({ status: "signed-in", url: `${site.app}/admin` });
    // One tab, no others opened beside it; the support login (which always goes round the provider) visited once.
    expect(windows).toHaveLength(1);
    expect(windows[0]?.tabs).toHaveLength(1);
    expect(site.supportLogins).toBe(1);
    // Returned with the window still open, saying the person can close it.
    const window = windows[0]?.browser;
    expect(window?.isConnected()).toBe(true);
    const banner = await window?.contexts()[0]?.pages()[0]?.locator("#pinmeld-sign-in-banner").textContent();
    expect(banner).toContain("Signed in");
    expect(progress[0]).toContain("Waiting for you to sign in");
    // Saved, with both sites' local storage, and the review tab uses it.
    expect(hasSession(saved(logins))).toBe(true);
    expect(saved(logins).origins.map((o) => o.origin)).toContain(site.app);
    expect(browser.page().url()).toBe(`${site.app}/admin`);
    await browser.open(`${site.app}/admin`);
    expect(await browser.page().locator("h1").textContent()).toBe("Admin");

    // A while later, still only the one tab: nothing opens beside it as the window keeps saving.
    await wait(4000);
    expect(windows[0]?.tabs).toHaveLength(1);
    expect(site.supportLogins).toBe(1);
  }, 60_000);

  it("tells when the person is signed in from a page that needs a login, without loading it in a tab", async () => {
    await setUp();
    const call = browser.signInToSite({ url: `${site.app}/admin`, checkUrl: `${site.app}/admin` });
    // The page sends the window to the app's own login page, where the person picks single sign-on.
    await wait(2500);
    const tab = windows[0]?.browser.contexts()[0]?.pages()[0];
    expect(tab?.url()).toBe(`${site.app}/login?next=/admin`);
    await tab?.getByText("Sign in with SSO").click();
    const result = await call;
    expect(result).toEqual({ status: "signed-in", url: `${site.app}/admin` });
    expect(windows[0]?.tabs).toHaveLength(1);
    // Checked by fetching, not by loading the page in a tab: the window loaded the signed-out page only once.
    expect(site.signedOutPageLoads).toBe(1);
  }, 60_000);

  it("keeps the sign-in when the call is cancelled before the person finishes", async () => {
    const logins = await setUp(3000);
    await browser.open(`${site.app}/admin`);
    const cancel = new AbortController();
    const call = browser.signInToSite({ url: `${site.app}/support-login`, signal: cancel.signal });
    await wait(1500);
    cancel.abort();
    await expect(call).rejects.toThrow("Cancelled");
    // The review tab carries on meanwhile, and doesn't write its signed-out state over the window's.
    await browser.open(`${site.app}/admin`);
    expect(browser.page().url()).toContain("/login");
    // The person finishes signing in afterwards, in the window that stayed open.
    await wait(5000);
    expect(hasSession(saved(logins))).toBe(true);
    await browser.open(`${site.app}/admin`);
    expect(browser.page().url()).toBe(`${site.app}/admin`);
    expect(windows[0]?.tabs).toHaveLength(1);
  }, 60_000);

  it("asked again while its window is open, waits on the same window", async () => {
    await setUp(3000);
    const cancel = new AbortController();
    const first = browser.signInToSite({ url: `${site.app}/support-login`, signal: cancel.signal });
    await wait(1000);
    cancel.abort();
    await first.catch(() => undefined);
    const again = await browser.signInToSite({ url: `${site.app}/support-login` });
    expect(again.status).toBe("signed-in");
    expect(windows).toHaveLength(1);
  }, 60_000);
});

describe.skipIf(!hasChromium)("recording", () => {
  it("records the page as it is, with captions, and saves it to a file without a comment", async () => {
    await setUp();
    await browser.open(`${site.app}/login`);
    const page = browser.page();
    await page.locator("input[name=email]").fill("typed before recording");
    await browser.startRecording({ maxSeconds: 120 });
    // Nothing reloaded.
    expect(await page.locator("input[name=email]").inputValue()).toBe("typed before recording");
    await browser.caption("The login page", { chapter: true });
    await browser.caption("The email field keeps what was typed");
    await browser.step("click a", () => page.locator("a").click());
    await page.waitForURL(/authorize/);
    await wait(2500);
    // The caption about the page before went with it, once it could be read.
    await browser.caption("The provider's sign-in");
    await wait(1000);
    const recording = await browser.stopRecording();
    expect(recording.seconds).toBeGreaterThanOrEqual(2);
    expect(recording.captions.map((c) => [c.text, c.chapter])).toEqual([
      ["The login page", true],
      ["The email field keeps what was typed", false],
      ["The provider's sign-in", false],
    ]);
    const [, email, provider] = recording.captions;
    expect(email!.until! - email!.at).toBeGreaterThan(1.4);
    expect(provider!.at - email!.until!).toBeGreaterThan(0.5);
    expect(recording.steps[0]?.what).toBe("click a");
    expect(recording.steps[1]?.what).toMatch(/^now on http.*authorize$/);
    expect(await page.locator("[data-pinmeld-click]").count()).toBe(0);

    const out = join(mkdtempSync(join(tmpdir(), "pinmeld-review-save-")), "walkthrough");
    const files = await saveRecording(recording, out);
    expect(files.video).toBe(`${out}.webm`);
    expect(statSync(files.video).size).toBeGreaterThan(1000);
    expect(readFileSync(files.captions ?? "", "utf8")).toMatch(
      /^WEBVTT\n\n00:00:00\.\d{3} --> .*\nChapter: The login page/,
    );
    if (hasFfprobe) {
      const seconds = Number(
        execFileSync("ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", files.video], {
          encoding: "utf8",
        }),
      );
      expect(seconds).toBeGreaterThan(1.5);
    }
  }, 60_000);

  it("stops by itself at the time asked for", async () => {
    await setUp();
    await browser.open(`${site.app}/`);
    await browser.startRecording({ maxSeconds: 5 });
    await wait(7000);
    expect(browser.recording).toBe(false);
    expect(browser.finishedRecording?.seconds).toBe(5);
    expect(browser.takeAutoStopped()).toBe(5000);
  }, 30_000);
});

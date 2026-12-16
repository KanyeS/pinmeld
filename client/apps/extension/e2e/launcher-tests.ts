/**
 * End-to-end: the real built extension in a real browser, signed in to a fake Pinmeld server.
 *
 * Checks that the collapsed panel (the "Pinmeld" launcher) shows by itself on a site that has comments, not on one
 * without, and that pausing takes it off and resuming brings it back. The same tests run in Chromium and Firefox
 * (chromium.e2e.ts, firefox.e2e.ts). Needs a build first (`pnpm build`).
 *
 * The site is a page the test serves itself (test-site.ts), so the run needs no internet and can gate CI. Set E2E_SITE
 * to a real site instead (E2E_SITE=https://www.reddit.com/), and E2E_HEADED=1 to watch. For many real sites at once,
 * see sites-tests.ts.
 */
import assert from "node:assert/strict";
import { after, before, describe, test } from "node:test";
import type { Driver, Tab } from "./driver.ts";
import { FakeServer } from "./fake-server.ts";
import { Harness } from "./harness.ts";
import { TestSite } from "./test-site.ts";

export function launcherTests(browser: string, launch: () => Promise<Driver>): void {
  const realSite = process.env.E2E_SITE;
  describe(`${browser}: the launcher on ${realSite ? new URL(realSite).origin : "the test's own site"}`, () => {
    const server = new FakeServer();
    const testSite = new TestSite();
    const sandboxedSite = new TestSite({ sandboxed: true });
    let site: string;
    let origin: string;
    let driver: Driver;

    let harness: Harness;
    const popupRequest = <T>(type: string, extra?: Record<string, unknown>) => harness.popupRequest<T>(type, extra);
    const signIn = () => harness.signIn();
    const registeredScripts = () => harness.registeredScripts();
    const alarm = () => harness.notificationAlarm();

    /**
     * Whether the panel's host element is on the page and drawn. Its insides are in a closed shadow root, so only the
     * host can be seen: present with a size means the launcher (or the open panel) is showing. Undefined while the
     * page is between documents (real sites like Reddit redirect and swap pages).
     */
    const launcherShown = (tab: Tab) =>
      tab
        .evaluate<boolean>(
          `(() => { const h = document.querySelector("pinmeld-live"); const b = h?.getBoundingClientRect();
            return Boolean(h?.isConnected && b.width > 0 && b.height > 0); })()`,
        )
        .catch(() => undefined);

    async function waitForLauncher(tab: Tab, shown: boolean, timeout = 15_000): Promise<void> {
      const start = Date.now();
      while (Date.now() - start < timeout) {
        if ((await launcherShown(tab)) === shown) return;
        await new Promise((resolve) => setTimeout(resolve, 250));
      }
      assert.fail(`The launcher ${shown ? "never showed" : "didn't go away"} within ${timeout} ms.`);
    }

    before(async () => {
      await server.start();
      if (!realSite) await testSite.start();
      await sandboxedSite.start();
      site = realSite ?? testSite.url;
      origin = new URL(site).origin;
      server.originsWithComments = [origin, new URL(sandboxedSite.url).origin];
      driver = await launch();
      harness = new Harness(driver, server);
      await signIn();
      assert.deepEqual(await registeredScripts(), ["pinmeld-capture", "pinmeld-live"]);
    });

    after(async () => {
      await driver?.close();
      server.stop();
      testSite.stop();
      sandboxedSite.stop();
    });

    test("shows by itself on a site with comments", async () => {
      const tab = await driver.open(site);
      await waitForLauncher(tab, true);
      await tab.close();
    });

    test("retries a transient failure checking the site's comments", async () => {
      await signIn();
      server.failLiveOrigins = 1;
      const tab = await driver.open(site);
      await waitForLauncher(tab, true);
      await tab.close();
    });

    // Hosted prototype sites run in a CSP sandbox (an opaque origin): the extension must still work on them.
    test("shows by itself on a sandboxed page, as hosted sites are served", async () => {
      const tab = await driver.open(sandboxedSite.url);
      assert.equal(await tab.evaluate("self.origin"), "null", "The page should be in an opaque origin.");
      await waitForLauncher(tab, true);
      await tab.close();
    });

    // In CI (only there), Firefox's storage for the add-on stops answering for a while during these two, and every
    // storage call fails with "An unexpected error occurred". Under investigation in
    // https://github.com/KanyeS/pinmeld/pull/23; they still run in Chromium and Chrome, and in Firefox locally.
    const skipInCi =
      browser === "Firefox" && process.env.CI ? "Firefox's add-on storage stalls in CI: see pull request #23" : false;

    test("stays away on a site without comments", { skip: skipInCi }, async () => {
      server.originsWithComments = ["https://elsewhere.test"];
      await signIn();
      try {
        const tab = await driver.open(site);
        await new Promise((resolve) => setTimeout(resolve, 5_000)); // long enough for the quiet check to answer
        assert.equal(await launcherShown(tab), false);
        await tab.close();
      } finally {
        server.originsWithComments = [origin, new URL(sandboxedSite.url).origin];
        await signIn();
      }
    });

    test("pausing takes it off open pages and stops the page scripts; resuming brings it back", {
      skip: skipInCi,
    }, async () => {
      const tab = await driver.open(site);
      await waitForLauncher(tab, true);

      await popupRequest("setPaused", { on: true });
      await waitForLauncher(tab, false, 5_000);
      assert.deepEqual(await registeredScripts(), []);
      assert.equal(await alarm(), null);

      // A page loaded while paused gets no Pinmeld code at all.
      await tab.reload();
      await new Promise((resolve) => setTimeout(resolve, 3_000));
      assert.equal(await tab.evaluate('document.querySelector("pinmeld-live") !== null'), false);

      await popupRequest("setPaused", { on: false });
      await tab.reload();
      await waitForLauncher(tab, true);
      assert.notEqual(await alarm(), null);
      await tab.close();
    });
  });
}

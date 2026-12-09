import assert from "node:assert/strict";
import type { Driver } from "./driver.ts";
import type { FakeServer } from "./fake-server.ts";

/** Talks to the extension the way its popup does: requests to the background, and its storage. */
export class Harness {
  readonly #driver: Driver;
  readonly #server: FakeServer;

  constructor(driver: Driver, server: FakeServer) {
    this.#driver = driver;
    this.#server = server;
  }

  /** What still works in the extension's page when its storage write fails, and whether a fresh page can write. */
  async #probe(write: string): Promise<void> {
    const page = this.#driver.extension();
    const checks: Record<string, string> = {
      href: "location.href",
      manifest: "chrome.runtime.getManifest().version",
      storageGet: "chrome.storage.local.get('serverUrl').then((v) => JSON.stringify(v))",
      storageSession: "chrome.storage.session.get(null).then((v) => Object.keys(v).length)",
      sendMessage: "chrome.runtime.sendMessage({ type: 'state' }).then((r) => JSON.stringify(r).slice(0, 120))",
      browserStorageSet: write.replace("chrome.storage", "browser.storage").concat(".then(() => 'ok')"),
    };
    let href = "";
    for (const [name, expression] of Object.entries(checks)) {
      const result = await page.evaluate<unknown>(expression).then(
        (v) => `ok ${JSON.stringify(v)}`,
        (e: unknown) => `FAILED ${e instanceof Error ? e.message : String(e)}`,
      );
      if (name === "href" && result.startsWith("ok")) href = JSON.parse(result.slice(3)) as string;
      process.stderr.write(`signIn probe: ${name}: ${result}\n`);
    }
    if (!href) return;
    const fresh = await this.#driver.open(href);
    const result = await fresh.evaluate(`${write}.then(() => 'ok')`).then(
      (v) => `ok ${JSON.stringify(v)}`,
      (e: unknown) => `FAILED ${e instanceof Error ? e.message : String(e)}`,
    );
    process.stderr.write(`signIn probe: write from a fresh extension tab: ${result}\n`);
    await fresh.close();
  }

  /** Sends a popup request to the background, as the popup does. */
  async popupRequest<T>(type: string, extra: Record<string, unknown> = {}): Promise<T> {
    const response = await this.#driver
      .extension()
      .evaluate<{ ok: boolean; value?: T; error?: string }>(
        `chrome.runtime.sendMessage(${JSON.stringify({ type, ...extra })})`,
      );
    assert.ok(response.ok, `${type} failed: ${response.error}`);
    return response.value as T;
  }

  /**
   * Signs in to the fake server afresh, with a token that won't need refreshing during the test. Signing out first
   * clears the background's cached list of sites with comments; the state request (as when the popup opens) registers
   * the page scripts again.
   */
  async signIn(): Promise<void> {
    await this.popupRequest("signOut").catch((e: unknown) => {
      process.stderr.write(`signIn: signing out failed: ${e instanceof Error ? e.message : String(e)}\n`);
    });
    const tokens = { accessToken: "e2e", refreshToken: null, expiresAt: Date.now() + 3_600_000 };
    // Firefox in CI sometimes refuses this write just after a sign-out ("An unexpected error occurred"), and takes it
    // a moment later: try a few times, and say so, to see whether it's only a moment.
    const write = `chrome.storage.local.set(${JSON.stringify({ serverUrl: this.#server.url, tokens })})`;
    for (let tries = 1; ; tries++) {
      try {
        await this.#driver.extension().evaluate(write);
        if (tries > 1) process.stderr.write(`signIn: the storage write took ${tries} tries.\n`);
        break;
      } catch (error) {
        if (tries === 3) await this.#probe(write);
        if (tries === 10) throw error;
        const why = error instanceof Error ? error.message : String(error);
        process.stderr.write(`signIn: the storage write failed (try ${tries}): ${why}\n`);
        await sleep(300);
      }
    }
    const state = await this.popupRequest<{ signedIn: boolean }>("state");
    assert.equal(state.signedIn, true);
    // The state request registers the page scripts without waiting for it: wait here.
    for (let tries = 0; (await this.registeredScripts()).length < 2; tries++) {
      assert.ok(tries < 50, "The page scripts were never registered.");
      await sleep(100);
    }
  }

  registeredScripts(): Promise<string[]> {
    return this.#driver
      .extension()
      .evaluate<string[]>("chrome.scripting.getRegisteredContentScripts().then((s) => s.map((x) => x.id).sort())");
  }

  notificationAlarm(): Promise<unknown> {
    return this.#driver
      .extension()
      .evaluate<unknown>('chrome.alarms.get("pinmeld-notifications").then((a) => a ?? null)');
  }
}

export const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

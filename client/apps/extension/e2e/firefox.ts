import { type ChildProcess, spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { createWriteStream } from "node:fs";
import { mkdir, readdir, readFile, rm, writeFile } from "node:fs/promises";
import path from "node:path";
import { asJson, type Driver, inTime, NAVIGATION_TIMEOUT_MS, type Tab, withSiteAccess, workDir } from "./driver.ts";

/**
 * Firefox through WebDriver BiDi, the protocol Firefox has built in, with the Firefox build (dist-firefox/) installed
 * as a temporary add-on. Playwright's Firefox can't load extensions, so this talks to Firefox directly: no extra
 * dependencies, just Firefox itself (FIREFOX_BIN to pick one).
 */

const ADDON_ID = "pinmeld-extension@pinmeld";

/** A minimal BiDi client: commands with replies, over Node's WebSocket. */
class Bidi {
  readonly #socket: WebSocket;
  readonly #pending = new Map<number, { resolve: (v: unknown) => void; reject: (e: Error) => void }>();
  #nextId = 1;

  private constructor(socket: WebSocket) {
    this.#socket = socket;
    socket.addEventListener("message", (event) => {
      const message = JSON.parse(String(event.data)) as {
        id?: number;
        type: string;
        result?: unknown;
        error?: string;
        message?: string;
      };
      if (message.id === undefined) return; // an event
      const waiting = this.#pending.get(message.id);
      this.#pending.delete(message.id);
      if (message.type === "error") waiting?.reject(new Error(`${message.error}: ${message.message}`));
      else waiting?.resolve(message.result);
    });
  }

  static async connect(url: string): Promise<Bidi> {
    const socket = new WebSocket(url);
    await new Promise((resolve, reject) => {
      socket.addEventListener("open", resolve, { once: true });
      socket.addEventListener("error", () => reject(new Error(`Couldn't connect to Firefox at ${url}.`)), {
        once: true,
      });
    });
    return new Bidi(socket);
  }

  send<T = Record<string, unknown>>(method: string, params: Record<string, unknown> = {}): Promise<T> {
    const id = this.#nextId++;
    this.#socket.send(JSON.stringify({ id, method, params }));
    return new Promise((resolve, reject) =>
      this.#pending.set(id, { resolve: resolve as (v: unknown) => void, reject }),
    );
  }

  close(): void {
    this.#socket.close();
  }
}

/** Where Firefox's output is kept (CI uploads the folder when a test fails). */
const LOG_DIR = path.resolve(import.meta.dirname, "../e2e-work/screens");

/** Starts Firefox with BiDi on a free port, and waits for it to say where. */
function startFirefox(profile: string): Promise<{ process: ChildProcess; url: string }> {
  // System access lets a test run code in the add-on's own pages, not only in web pages.
  const args = [
    "--no-remote",
    "--profile",
    profile,
    "--remote-debugging-port",
    "0",
    "--remote-allow-system-access",
    "about:blank",
  ];
  if (process.env.E2E_HEADED !== "1") args.unshift("--headless");
  // Some Firefox versions take the environment variable rather than the flag: give both.
  const firefox = spawn(process.env.FIREFOX_BIN ?? "firefox", args, {
    stdio: ["ignore", "pipe", "pipe"],
    env: {
      ...process.env,
      MOZ_REMOTE_ALLOW_SYSTEM_ACCESS: "1",
      // Firefox's storage and quota logging (CI's add-on storage stops answering for a while): set E2E_FIREFOX_MOZLOG.
      ...(process.env.E2E_FIREFOX_MOZLOG
        ? {
            MOZ_LOG: "timestamp,QuotaManager:4,IndexedDB:4,DOMQuota:4,BounceTrackingProtection:4,ExtensionStorageIDB:4",
            MOZ_LOG_FILE: path.join(LOG_DIR, `mozlog-${path.basename(profile)}`),
          }
        : {}),
    },
  });
  return new Promise((resolve, reject) => {
    let output = "";
    const timer = setTimeout(() => reject(new Error(`Firefox didn't start BiDi:\n${output}`)), 30_000);
    const look = (chunk: Buffer) => {
      output += chunk.toString();
      const match = /WebDriver BiDi listening on (ws:\/\/\S+)/.exec(output);
      if (!match) return;
      clearTimeout(timer);
      resolve({ process: firefox, url: match[1]! });
    };
    firefox.stdout!.on("data", look);
    firefox.stderr!.on("data", look);
    // Everything Firefox prints (with the console prefs below, its add-on and console errors too), kept next to the
    // failure screenshots: an add-on API's "An unexpected error occurred" only says what went wrong there.
    void mkdir(LOG_DIR, { recursive: true }).then(() => {
      const log = createWriteStream(path.join(LOG_DIR, `firefox-${path.basename(profile)}.log`));
      log.write(output);
      firefox.stdout!.pipe(log);
      firefox.stderr!.pipe(log);
    });
    firefox.on("exit", (code) => reject(new Error(`Firefox exited (${code}):\n${output}`)));
  });
}

/** Where a test records its session, so a later run can close a Firefox that a crashed run left open. */
const SESSION_FILE = "e2e-session.json";

/**
 * Closes the Firefoxes earlier runs left behind and removes their profiles. Firefox keeps a session open when the
 * connection drops, and a snap's Firefox may refuse signals, so the only way to close one is its own session.
 */
async function closeLeftovers(): Promise<void> {
  const root = path.dirname(await workDir("probe-"));
  await rm(path.join(root, (await readdir(root)).find((d) => d.startsWith("probe-"))!), { recursive: true });
  for (const dir of (await readdir(root)).filter((d) => d.startsWith("firefox-"))) {
    const profile = path.join(root, dir);
    try {
      const { port, sessionId } = JSON.parse(await readFile(path.join(profile, SESSION_FILE), "utf8"));
      const bidi = await Bidi.connect(`ws://127.0.0.1:${port}/session/${sessionId}`);
      await Promise.race([bidi.send("browser.close"), new Promise((resolve) => setTimeout(resolve, 5_000))]);
      bidi.close();
    } catch {
      // Already closed, or never got as far as a session.
    }
    await rm(profile, { recursive: true, force: true }).catch(() => undefined);
  }
}

export async function launchFirefox(): Promise<Driver> {
  await closeLeftovers();
  const extension = await withSiteAccess(path.resolve(import.meta.dirname, "../dist-firefox"), OPEN_POPUP);
  const profile = await workDir("firefox-");
  // The add-on's internal address is random per profile unless it's set here.
  const uuid = randomUUID();
  const prefs: Record<string, string | boolean> = {
    "extensions.webextensions.uuids": JSON.stringify({ [ADDON_ID]: uuid }),
    "browser.shell.checkDefaultBrowser": false,
    "browser.aboutwelcome.enabled": false,
    "browser.startup.homepage_override.mstone": "ignore",
    "datareporting.policy.dataSubmissionEnabled": false,
    "toolkit.telemetry.reportingpolicy.firstRun": false,
    // Errors from add-ons and their pages go to Firefox's output, and so to its log (startFirefox).
    "devtools.console.stdout.chrome": true,
    "devtools.console.stdout.content": true,
    "extensions.logging.enabled": true,
  };
  await writeFile(
    path.join(profile, "user.js"),
    Object.entries(prefs)
      .map(([k, v]) => `user_pref(${JSON.stringify(k)}, ${JSON.stringify(v)});`)
      .join("\n"),
  );

  const firefox = await startFirefox(profile);
  const bidi = await Bidi.connect(`${firefox.url}/session`);
  const { sessionId } = await bidi.send<{ sessionId: string }>("session.new", { capabilities: {} });
  await writeFile(path.join(profile, SESSION_FILE), JSON.stringify({ port: new URL(firefox.url).port, sessionId }));
  /** Closes Firefox through BiDi: a snap's Firefox can't always be sent a signal, and a lost session keeps it open. */
  const quit = async () => {
    await bidi.send("browser.close").catch(() => undefined);
    bidi.close();
    await new Promise((resolve) => {
      if (firefox.process.exitCode !== null) resolve(null);
      else firefox.process.once("exit", resolve);
      setTimeout(resolve, 10_000);
    });
    await rm(profile, { recursive: true, force: true });
    await rm(extension, { recursive: true, force: true });
  };

  try {
    await bidi.send("webExtension.install", { extensionData: { type: "path", path: extension } });

    const tab = (context: string): Tab => ({
      evaluate: async <T>(expression: string) => {
        const result = await inTime(
          bidi.send<{
            type: string;
            result?: { value?: string };
            exceptionDetails?: { text: string };
          }>("script.evaluate", { expression: asJson(expression), target: { context }, awaitPromise: true }),
        );
        if (result.type === "exception") throw new Error(result.exceptionDetails?.text ?? "Script failed.");
        return JSON.parse(result.result?.value ?? "null") as T;
      },
      reload: async () => {
        await bidi.send("browsingContext.reload", { context, wait: "interactive" });
      },
      screenshot: async () => {
        const { data } = await bidi.send<{ data: string }>("browsingContext.captureScreenshot", { context });
        return Buffer.from(data, "base64");
      },
      close: async () => {
        await bidi.send("browsingContext.close", { context });
      },
    });

    const open = async (url: string): Promise<Tab> => {
      const { context } = await bidi.send<{ context: string }>("browsingContext.create", { type: "tab" });
      await Promise.race([
        bidi.send("browsingContext.navigate", { context, url, wait: "interactive" }).catch(() => undefined),
        new Promise((resolve) => setTimeout(resolve, NAVIGATION_TIMEOUT_MS)),
      ]);
      return tab(context);
    };

    // BiDi may not open the add-on's own pages, so the test copy opens one itself (OPEN_POPUP): find its tab.
    const popupUrl = `moz-extension://${uuid}/popup.html`;
    let popup: Tab | null = null;
    for (let tries = 0; !popup && tries < 50; tries++) {
      const { contexts } = await bidi.send<{ contexts: { context: string; url: string }[] }>(
        "browsingContext.getTree",
        { maxDepth: 0 },
      );
      const found = contexts.find((c) => c.url.startsWith(popupUrl));
      if (found) popup = tab(found.context);
      else await new Promise((resolve) => setTimeout(resolve, 200));
    }
    if (!popup) throw new Error("The add-on's page never opened.");
    // Its document may still be loading.
    for (let tries = 0; tries < 50; tries++) {
      if (await popup.evaluate<boolean>("typeof chrome?.runtime?.sendMessage === 'function'").catch(() => false)) break;
      await new Promise((resolve) => setTimeout(resolve, 200));
    }
    const page = popup;
    return { open, extension: () => page, close: quit };
  } catch (error) {
    await quit();
    throw error;
  }
}

/** Added to the test copy's background: opens the add-on's popup page in a tab, for the test to run requests from. */
export const OPEN_POPUP = 'chrome.runtime.onInstalled.addListener(() => chrome.tabs.create({ url: "popup.html" }));\n';

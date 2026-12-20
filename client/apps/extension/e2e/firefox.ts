import { type ChildProcess, spawn } from "node:child_process";
import { randomUUID } from "node:crypto";
import { mkdir, readdir, readFile, rm, writeFile } from "node:fs/promises";
import path from "node:path";
import {
  asJson,
  type Driver,
  inTime,
  inUse,
  NAVIGATION_TIMEOUT_MS,
  type Tab,
  WORK_ROOT,
  withSiteAccess,
  workDir,
} from "./driver.ts";

/**
 * Firefox through WebDriver BiDi, the protocol Firefox has built in, with the Firefox build (dist-firefox/) installed
 * as a temporary add-on. Playwright's Firefox can't load extensions, so this talks to Firefox directly: no extra
 * dependencies, just Firefox itself (FIREFOX_BIN to pick one).
 */

const ADDON_ID = "pinmeld-extension@pinmeld";

/** How long Firefox may take to start: slow on a CI runner that's starting two other browsers at the same time. */
const START_TIMEOUT_MS = 90_000;

/** How long Firefox may take to answer a command: longer than a navigation, which has its own limit. */
const COMMAND_TIMEOUT_MS = NAVIGATION_TIMEOUT_MS + 10_000;

/**
 * A minimal BiDi client: commands with replies, over Node's WebSocket. Every command ends: with its reply, or with an
 * error when Firefox goes away or doesn't answer, so a test fails there rather than waiting forever.
 */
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
    socket.addEventListener("close", () => {
      for (const { reject } of this.#pending.values()) reject(new Error("Firefox closed the connection."));
      this.#pending.clear();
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
    if (this.#socket.readyState !== WebSocket.OPEN)
      return Promise.reject(new Error(`${method}: the connection to Firefox is closed.`));
    const id = this.#nextId++;
    this.#socket.send(JSON.stringify({ id, method, params }));
    let timer: ReturnType<typeof setTimeout> | undefined;
    return new Promise<T>((resolve, reject) => {
      this.#pending.set(id, { resolve: resolve as (v: unknown) => void, reject });
      timer = setTimeout(() => {
        this.#pending.delete(id);
        reject(new Error(`${method}: Firefox didn't answer within ${COMMAND_TIMEOUT_MS} ms.`));
      }, COMMAND_TIMEOUT_MS);
    }).finally(() => clearTimeout(timer));
  }

  close(): void {
    this.#socket.close();
  }
}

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
    env: { ...process.env, MOZ_REMOTE_ALLOW_SYSTEM_ACCESS: "1" },
  });
  return new Promise((resolve, reject) => {
    let output = "";
    const timer = setTimeout(() => reject(new Error(`Firefox didn't start BiDi:\n${output}`)), START_TIMEOUT_MS);
    const look = (chunk: Buffer) => {
      output += chunk.toString();
      const match = /WebDriver BiDi listening on (ws:\/\/\S+)/.exec(output);
      if (!match) return;
      clearTimeout(timer);
      resolve({ process: firefox, url: match[1]! });
    };
    firefox.stdout!.on("data", look);
    firefox.stderr!.on("data", look);
    firefox.on("exit", (code) => reject(new Error(`Firefox exited (${code}):\n${output}`)));
  });
}

/** Where a test records its session, so a later run can close a Firefox that a crashed run left open. */
const SESSION_FILE = "e2e-session.json";

/**
 * Closes the Firefoxes earlier runs left behind and removes their profiles. Firefox keeps a session open when the
 * connection drops, and a snap's Firefox may refuse signals, so the only way to close one is its own session. One that
 * another test file is using right now is left alone: deleting its profile breaks its add-on's storage.
 */
async function closeLeftovers(): Promise<void> {
  await mkdir(WORK_ROOT, { recursive: true });
  for (const dir of (await readdir(WORK_ROOT)).filter((d) => d.startsWith("firefox-") && !inUse(d))) {
    const profile = path.join(WORK_ROOT, dir);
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
      setTimeout(resolve, 10_000).unref();
    });
    if (firefox.process.exitCode === null) {
      firefox.process.once("error", () => undefined); // a snap's Firefox refuses the signal
      firefox.process.kill("SIGKILL");
    }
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

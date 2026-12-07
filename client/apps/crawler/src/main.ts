import { readFileSync } from "node:fs";
import path from "node:path";
import { PinmeldApi, PinmeldError } from "./api";

// The site map crawler service: the Pinmeld image's second container (docker compose service "crawler"). It asks the
// server for queued runs and crawls them in headless Chromium, one at a time. Settings:
//   PINMELD_URL                 the server, from inside the compose network (http://server:8080)
//   PINMELD_CRAWLER_KEY_FILE    a file with the server's key, which the server writes (docker compose shares it)
//   PINMELD_CRAWLER_KEY         or the key itself (32 characters or more)
//   PINMELD_CRAWLER_ALLOW       host:port pairs pages may reach though they're private (local development only)
//   PINMELD_CRAWLER_USER        the user to run as after reading the key, when started as root (default 1655:1655: not the server's user, so the browser can't read the key file)
//   PINMELD_CRAWLER_POLL_SECONDS how often to ask for work when there's none (default 15)

const url = process.env.PINMELD_URL ?? "";
const keyFile = process.env.PINMELD_CRAWLER_KEY_FILE ?? "";
const allow = (process.env.PINMELD_CRAWLER_ALLOW ?? "")
  .split(",")
  .map((s) => s.trim())
  .filter(Boolean);
const pollMs = Number(process.env.PINMELD_CRAWLER_POLL_SECONDS ?? 15) * 1000;

function log(message: string) {
  process.stdout.write(`${new Date().toISOString()} ${message}\n`);
}

/** The key: from the file the server writes (waiting for the server to write it), else from the environment. */
async function readKey(): Promise<string> {
  if (!keyFile) return process.env.PINMELD_CRAWLER_KEY ?? "";
  for (let waited = 0; ; waited += 2) {
    try {
      const key = readFileSync(keyFile, "utf8").trim();
      if (key.length >= 32) return key;
    } catch {
      // Not written yet: the server writes it when it starts.
    }
    if (waited % 60 === 0) log(`waiting for the server to write ${keyFile}`);
    await new Promise((resolve) => setTimeout(resolve, 2000));
  }
}

const key = await readKey();
if (!url || key.length < 32) {
  log(
    "PINMELD_URL and PINMELD_CRAWLER_KEY_FILE or PINMELD_CRAWLER_KEY (32 characters or more) must be set. Not crawling.",
  );
  process.exit(1);
}

// The key mustn't be readable by the browser: it's dropped from the environment its processes inherit, and when started
// as root the crawler becomes an ordinary user that can't read the key file, which also makes this process's memory and /proc entries (where the
// starting environment stays) unreadable to the browser's processes, though they run as that same user.
delete process.env.PINMELD_CRAWLER_KEY;
if (process.getuid?.() === 0) {
  const [uid, gid] = (process.env.PINMELD_CRAWLER_USER ?? "1655:1655").split(":").map(Number);
  process.setgroups?.([]);
  process.setgid?.(gid ?? 1655);
  process.setuid?.(uid ?? 1655);
  process.env.HOME = "/tmp";
}

const api = new PinmeldApi(url, key);
const shutdown = new AbortController();
for (const signal of ["SIGTERM", "SIGINT"] as const) {
  process.on(signal, () => {
    log(`${signal}: finishing the current run and stopping`);
    shutdown.abort();
  });
}

const sleep = (ms: number) =>
  new Promise<void>((resolve) => {
    const timer = setTimeout(resolve, ms);
    shutdown.signal.addEventListener("abort", () => {
      clearTimeout(timer);
      resolve();
    });
  });

log(`crawler started for ${url}`);
while (!shutdown.signal.aborted) {
  let job: Awaited<ReturnType<PinmeldApi["claim"]>> = null;
  try {
    job = await api.claim();
  } catch (error) {
    if (error instanceof PinmeldError && error.status === 404) {
      // The server has another key now (or no crawler): stop, so a restart reads the key again.
      log("Pinmeld doesn't accept this crawler's key. Stopping.");
      process.exit(1);
    }
    log(`couldn't reach Pinmeld: ${error instanceof Error ? error.message : error}`);
  }
  if (!job) {
    await sleep(pollMs);
    continue;
  }
  log(`run ${job.runId}: ${job.startUrl} (at most ${job.maxPages} pages)`);
  try {
    // Playwright is loaded for the first run, not at start: the crawler waits most of the time, and idles smaller.
    const { runJob } = await import("./run");
    const axePath = path.join(import.meta.dirname, "axe.js");
    const result = await runJob(job, api, { axePath, allow, log, signal: shutdown.signal });
    log(`run ${job.runId}: ${result.status}${result.note ? ` (${result.note})` : ""}`);
  } catch (error) {
    log(`run ${job.runId} couldn't be finished: ${error instanceof Error ? error.message : error}`);
  }
}
process.exit(0);

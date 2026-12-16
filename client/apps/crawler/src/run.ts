import { crawl, type RouteRule } from "@pinmeld/sitemap";
import type { CrawlerJob, FinishRequest, PinmeldApi } from "./api";
import { CrawlSession, launchBrowser } from "./browser";
import { signIn } from "./login";
import { startProxy } from "./proxy";

export interface RunOptions {
  axePath: string;
  /** `host:port` pairs the browser may reach though they're private (local development and tests only). */
  allow: string[];
  /** Least time between pages. */
  delayMs?: number;
  executablePath?: string;
  log?: (message: string) => void;
  /** Ends the run early, as stopped (the crawler is shutting down). */
  signal?: AbortSignal;
}

export const VERIFY_PATH = "/.well-known/pinmeld.txt";

/** Whether the site's pinmeld.txt has the map's line. */
export function publishes(text: string | null, token: string): boolean {
  return (text ?? "").split(/\r?\n/).some((line) => line.trim() === `pinmeld-site-map: ${token}`);
}

/**
 * Crawls one run: a proxy and a browser of its own, the site's verification, signing in, then the crawl, sending pages
 * as it goes. Always finishes the run, saying why when it didn't get through.
 */
export async function runJob(job: CrawlerJob, api: PinmeldApi, options: RunOptions): Promise<FinishRequest> {
  const log = options.log ?? (() => {});
  const refused = new Set<string>();
  const proxy = await startProxy({
    allow: options.allow,
    onRefused: (where, reason) => {
      if (refused.size < 50 && !refused.has(where)) log(`refused ${where}: ${reason}`);
      refused.add(where);
    },
  });
  const finish = (
    status: FinishRequest["status"],
    note?: string,
    extra: Partial<FinishRequest> = {},
  ): FinishRequest => ({
    status,
    ...(note ? { note } : {}),
    ...extra,
  });
  let result: FinishRequest;
  let browser: Awaited<ReturnType<typeof launchBrowser>> | null = null;
  let session: CrawlSession | null = null;
  try {
    browser = await launchBrowser({
      proxyPort: proxy.port,
      axePath: options.axePath,
      ...(options.executablePath ? { executablePath: options.executablePath } : {}),
    });
    const origin = new URL(job.startUrl).origin;
    const header =
      job.login?.kind === "header" && job.login.headerName && job.login.headerValue
        ? { origin, name: job.login.headerName, value: job.login.headerValue }
        : undefined;
    session = await CrawlSession.open(browser, {
      axePath: options.axePath,
      proxyPort: proxy.port,
      cookies: job.cookies,
      ...(header ? { header } : {}),
    });
    const tab = session;
    tab.screenshots = job.screenshots ?? false;
    tab.hide = job.hide ?? [];
    tab.dismiss = job.dismiss ?? [];

    if (job.verifyToken && !publishes(await tab.fetchText(origin + VERIFY_PATH), job.verifyToken)) {
      result = finish(
        "failed",
        `The site doesn't publish this map's line at ${origin}${VERIFY_PATH}, so the server didn't crawl it. Add the line from the map's server settings.`,
      );
    } else {
      const form =
        job.login?.kind === "form" && job.login.url && job.login.username && job.login.password
          ? {
              url: job.login.url,
              username: job.login.username,
              password: job.login.password,
              totp: job.login.totp ?? null,
            }
          : null;
      if (form) {
        await signIn(tab.tab, form);
        log(`signed in to ${origin}`);
      }

      const stop = new AbortController();
      options.signal?.addEventListener("abort", () => stop.abort(), { once: true });
      const crawled = await crawl(
        {
          startUrl: job.startUrl,
          maxPages: job.maxPages,
          rules: job.rules as RouteRule[],
          delayMs: options.delayMs ?? 1000,
          // Small batches: each is also how the crawler hears that someone pressed Stop.
          batch: 5,
          ...(job.scope ? { scope: job.scope } : {}),
          // A signed-in crawl watches for the site signing it out partway; a form login signs in again (with a fresh code).
          ...(form ? { session: { signInUrl: form.url } } : job.login ? { session: {} } : {}),
        },
        {
          open: (url) => tab.visit(url),
          fetchText: (url) => tab.fetchText(url),
          send: async (pages, groups) => {
            if (await api.pages(job.runId, pages, groups)) stop.abort();
          },
          sendShot: (url, shot) => api.screenshot(job.runId, url, shot),
          wait: (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
          now: () => Date.now(),
          ...(form
            ? {
                signIn: async () => {
                  try {
                    await signIn(tab.tab, form);
                    log(`signed in to ${origin} again`);
                    return true;
                  } catch (error) {
                    log(`signing in again failed: ${error instanceof Error ? error.message : String(error)}`);
                    return false;
                  }
                },
              }
            : {}),
        },
        () => {},
        stop.signal,
      );
      const note = options.signal?.aborted
        ? "The server's crawler was restarted before the run finished."
        : (crawled.signedOut ??
          (crawled.signIns > 0
            ? `The site signed the crawl out partway; it signed in again ${crawled.signIns === 1 ? "once" : `${crawled.signIns} times`}.`
            : undefined));
      // Signed out for good: the pages so far are fine, so it ends as stopped (with why) rather than failed.
      const status = crawled.signedOut || crawled.stopped ? "stopped" : "done";
      result = finish(status, note, {
        capped: crawled.capped,
        sitemapUrls: crawled.sitemapUrls,
        groups: crawled.groups,
      });
    }
  } catch (error) {
    result = finish("failed", error instanceof Error ? error.message.split("\n")[0] : String(error));
  } finally {
    await session?.close();
    await browser?.close().catch(() => undefined);
    await proxy.close();
  }
  await api.finish(job.runId, result);
  return result;
}

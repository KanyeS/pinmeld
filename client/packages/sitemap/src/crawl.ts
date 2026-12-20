import type { AxeViolation } from "./axe";
import type { CollectedPage, Skeleton, Timing } from "./collect";
import { parseRobots, parseSitemap, type Robots } from "./robots";
import { atSignInPage, looksLikeSignIn } from "./session";
import { openUrl, pageUrl, RouteLearner, type RouteRule, sameKey } from "./urls";

/**
 * A site map's crawl: from the start page, breadth first (so each page's depth is its fewest clicks from the start),
 * following links on the same site only. Polite: robots.txt is respected, pages are opened one at a time at most once a
 * second, at most `perRoute` pages of each route are opened, and it stops at `maxPages`. Links that look like actions
 * (sign out, delete) are never followed, and nothing is ever clicked or submitted.
 *
 * The browser work (opening a page, fetching a file, sending to Pinmeld) comes in through {@link CrawlDeps}, so this is
 * tested on its own in test/sitemap.test.ts.
 */

/** A page as sent to Pinmeld. */
/** The most full addresses (with a query) kept per link: the ways a page that's kept without its query was reached. */
export const MAX_OPENS = 5;

export interface PageReport {
  url: string;
  route: string;
  finalUrl: string | null;
  status: number | null;
  title: string;
  depth: number;
  error: string | null;
  /**
   * Where the page links: each page once, kept without its query, with the full addresses (query included) the page's
   * links to it had when they had one, up to {@link MAX_OPENS}.
   */
  links: { url: string; route: string; text: string; opens?: string[] }[];
  clickables: { text: string; element: string }[];
  skeleton: Skeleton | null;
  timing: Timing | null;
  axe: AxeViolation[] | null;
  /** Why axe-core couldn't check the page. */
  axeError: string | null;
}

/** A page's full-page screenshot, taken by whoever opened it (the extension, or the server's crawler). */
export interface PageShot {
  image: Blob;
  width: number;
  height: number;
}

export interface CrawlDeps {
  /**
   * Opens the page and reads it; an error (a string) when it didn't load or couldn't be read. With `shot`, a screenshot
   * taken of it too (when the map takes them), sent with {@link sendShot} after the page.
   */
  open(url: string): Promise<(CollectedPage & { shot?: PageShot | null }) | string>;
  /** A file on the site (robots.txt, sitemap.xml), or null when there isn't one. */
  fetchText(url: string): Promise<string | null>;
  /** Sends a batch of visited pages to Pinmeld, with the slugs learned so far (see {@link RouteLearner}). */
  send(pages: PageReport[], groups: string[]): Promise<void>;
  /** Sends a page's screenshot, once the page has been sent. A failure is the screenshot's alone: the crawl goes on. */
  sendShot?(url: string, shot: PageShot): Promise<void>;
  wait(ms: number): Promise<void>;
  now(): number;
  /**
   * The crawl found it's been signed out partway (see {@link CrawlOptions.session}): sign in again, by the map's test
   * account (the server's crawler) or by the person (the extension pauses and asks). True to go on, opening the page
   * again; false to end the crawl. Without it, being signed out ends the crawl.
   */
  signIn?(): Promise<boolean>;
}

export interface CrawlOptions {
  startUrl: string;
  maxPages: number;
  /** Pages opened per route; the rest of a route's addresses are kept as links only. */
  perRoute?: number;
  /** Least time between opening pages. */
  delayMs?: number;
  /** Pages sent to Pinmeld at a time. */
  batch?: number;
  /** The site map's rules for which parts of addresses are slugs. */
  rules?: RouteRule[];
  /**
   * Only addresses that start with this are followed (a site hosted in a folder of another, like Pinmeld's hosted sites
   * at `/sites/{slug}/`). The host's robots.txt and sitemap.xml aren't the folder's, so they're not read.
   */
  scope?: string;
  /**
   * Watch for the sign-in ending partway through (see session.ts). Leave it out for a crawl that isn't signed in: a
   * public site's sign-in pages are then just pages.
   */
  session?: {
    /** The site's sign-in page, when known: landing there is taken as signed out without checking first. */
    signInUrl?: string | null;
    /** The most times the crawl signs in again before it gives up (3 when left out). */
    maxSignIns?: number;
  };
}

/** Pages opened after a check finds the sign-in still good before another hint of sign-in is checked. */
const SIGN_IN_CHECK_EVERY = 20;

export interface CrawlProgress {
  visited: number;
  /** Addresses found that are still to be opened (not those over their route's quota or disallowed by robots.txt). */
  queued: number;
  current: string | null;
  problems: number;
  /** Addresses robots.txt asked crawlers not to visit, skipped. */
  skippedByRobots: number;
}

export interface CrawlResult {
  /** Stopped at maxPages with pages still to visit. */
  capped: boolean;
  /** Stopped by the person. */
  stopped: boolean;
  visited: number;
  sitemapUrls: string[];
  /** The routes whose next part was learned to be a slug: `/c` for `/c/:slug`. */
  groups: string[];
  /** The crawl ended because it was signed out and couldn't sign in again: why, in a sentence. */
  signedOut: string | null;
  /** How many times it signed in again partway. */
  signIns: number;
}

const MAX_SITEMAP_URLS = 2000;
const MAX_SITEMAP_FILES = 5;

export async function crawl(
  options: CrawlOptions,
  deps: CrawlDeps,
  onProgress: (progress: CrawlProgress) => void,
  signal: AbortSignal,
): Promise<CrawlResult> {
  const perRoute = options.perRoute ?? 3;
  const delayMs = options.delayMs ?? 1000;
  const batchSize = options.batch ?? 10;
  const origin = new URL(options.startUrl).origin;
  const start = pageUrl(options.startUrl, options.startUrl, origin);
  if (!start) throw new Error("That address can't be mapped: it has to be a web page (http or https).");

  const scope = options.scope ?? null;
  if (scope && !start.startsWith(scope)) throw new Error("The start page has to be inside the site's folder.");
  const robots = scope ? parseRobots("") : await readRobots(origin, deps);
  const sitemapUrls = scope ? [] : await readSitemaps(origin, robots, deps);
  // The sitemap's addresses are a head start on which parts of the site's addresses are slugs.
  const learner = new RouteLearner(options.rules);
  for (const url of [start, ...sitemapUrls]) learner.observe(url);

  // Each page is kept as `url` (no query) and opened at `open`: the full address it was first linked by.
  const queue: { url: string; open: string; depth: number }[] = [
    { url: start, open: openUrl(options.startUrl, options.startUrl, origin) ?? start, depth: 0 },
  ];
  const seen = new Set([sameKey(start)]);
  // Pages opened per route, counted again whenever the learner changes what a route is.
  const opened: string[] = [];
  let counts = new Map<string, number>();
  let countedAt = -1;
  const openedIn = (route: string) => {
    if (countedAt !== learner.version) {
      counts = new Map();
      for (const url of opened) {
        const route = learner.route(url);
        counts.set(route, (counts.get(route) ?? 0) + 1);
      }
      countedAt = learner.version;
    }
    return counts.get(route) ?? 0;
  };
  const progress: CrawlProgress = { visited: 0, queued: 1, current: null, problems: 0, skippedByRobots: 0 };
  let pending: PageReport[] = [];
  let pendingShots: { url: string; shot: PageShot }[] = [];
  let lastOpen = Number.NEGATIVE_INFINITY;
  let stopped = false;
  let signedOut: string | null = null;
  let signIns = 0;
  /** The last page read as itself (not something like sign-in): opened again to check whether the sign-in ended. */
  let lastGood: string | null = null;
  /** No sign-in check before this many pages have been visited (one found the sign-in still good). */
  let checkAfter = 0;
  const session = options.session ?? null;
  const maxSignIns = session?.maxSignIns ?? 3;

  /** Opens `url` no sooner than `delayMs` after the last page. */
  const openPolitely = async (url: string) => {
    const since = deps.now() - lastOpen;
    if (since < delayMs) await deps.wait(delayMs - since);
    lastOpen = deps.now();
    return deps.open(url);
  };

  /**
   * Whether a page that looks like sign-in means the crawl was signed out: it landed on the map's own sign-in page, or
   * the last page that read fine now lands on sign-in too.
   */
  const isSignedOut = async (result: Awaited<ReturnType<CrawlDeps["open"]>>, open: string) => {
    if (atSignInPage(result, open, session?.signInUrl)) return true;
    if (!lastGood || progress.visited < checkAfter) return false;
    const again = await openPolitely(lastGood);
    if (looksLikeSignIn(again, lastGood, session?.signInUrl)) return true;
    checkAfter = progress.visited + SIGN_IN_CHECK_EVERY;
    return false;
  };

  const flush = async () => {
    if (pending.length === 0) return;
    const batch = pending;
    const shots = pendingShots;
    pending = [];
    pendingShots = [];
    await deps.send(batch, learner.groups);
    for (const { url, shot } of shots) await deps.sendShot?.(url, shot).catch(() => undefined);
  };

  /** Queues the pages a report links to, the first time each is seen; the page it ended up on counts as seen. */
  const follow = (report: PageReport, opens: Map<string, string>) => {
    const landed = report.finalUrl ? pageUrl(report.finalUrl, report.finalUrl, origin) : null;
    if (landed) seen.add(sameKey(landed));
    for (const link of report.links) {
      if (seen.has(sameKey(link.url))) continue;
      seen.add(sameKey(link.url));
      queue.push({ url: link.url, open: opens.get(link.url) ?? link.url, depth: report.depth + 1 });
    }
  };

  /** The next address worth opening: within its route's quota and allowed by robots.txt. */
  const next = () => {
    while (queue.length > 0) {
      const item = queue.shift()!;
      const route = learner.route(item.url);
      if (openedIn(route) >= perRoute) continue;
      const url = new URL(item.open);
      if (!robots.allows(url.pathname + url.search)) {
        progress.skippedByRobots++;
        continue;
      }
      return { ...item, route };
    }
    return null;
  };

  /**
   * How many queued addresses would still be opened: no more of a route than its quota has room for, and none that
   * robots.txt disallows. The queue itself keeps the rest, skipping them when they come up (a route's quota can change
   * when the learner regroups it).
   */
  const waiting = () => {
    const room = new Map<string, number>();
    let count = 0;
    for (const item of queue) {
      const route = learner.route(item.url);
      const left = room.get(route) ?? perRoute - openedIn(route);
      if (left <= 0) continue;
      const url = new URL(item.open);
      if (!robots.allows(url.pathname + url.search)) continue;
      room.set(route, left - 1);
      count++;
    }
    return count;
  };

  while (progress.visited < options.maxPages) {
    if (signal.aborted) {
      stopped = true;
      break;
    }
    const item = next();
    if (!item) break;
    const before = openedIn(item.route);
    opened.push(item.url);
    counts.set(item.route, before + 1);

    progress.current = item.open;
    progress.queued = waiting();
    onProgress({ ...progress });

    let result = await openPolitely(item.open);
    if (session && looksLikeSignIn(result, item.open, session.signInUrl) && (await isSignedOut(result, item.open))) {
      // Signed out: nothing more is read as itself until signed in again. The page isn't kept as the sign-in page.
      if (signIns >= maxSignIns || !deps.signIn) {
        signedOut = !deps.signIn
          ? "The site signed the crawl out partway, and it can't sign in again by itself."
          : `The site signed the crawl out ${signIns + 1} times, so it stopped: signing in again didn't last.`;
        break;
      }
      signIns++;
      await flush();
      if (!(await deps.signIn())) {
        if (signal.aborted) stopped = true;
        else signedOut = "The site signed the crawl out partway, and signing in again didn't work.";
        break;
      }
      if (signal.aborted) {
        stopped = true;
        break;
      }
      // Whatever it is this time is kept: a page only signed-in people of another role can see is still a page.
      result = await openPolitely(item.open);
    }
    if (!looksLikeSignIn(result, item.open, session?.signInUrl)) lastGood = item.open;
    progress.visited++;
    const { report, opens } = reportFor(item, result, origin, learner, scope);
    if (typeof result !== "string" && result.shot) pendingShots.push({ url: report.url, shot: result.shot });
    if (report.error !== null || (report.status ?? 0) >= 400) progress.problems++;
    follow(report, opens);
    pending.push(report);
    if (pending.length >= batchSize) await flush();
  }

  await flush();
  // Capped only if something was left that would have been opened.
  const capped = !stopped && !signedOut && progress.visited >= options.maxPages && next() !== null;
  progress.current = null;
  progress.queued = 0;
  onProgress({ ...progress });
  return { capped, stopped, visited: progress.visited, sitemapUrls, groups: learner.groups, signedOut, signIns };
}

/**
 * What a visited page is sent as: its links on the site, or why it couldn't be read. With it, where to open each link:
 * its first full address on the page.
 */
function reportFor(
  item: { url: string; route: string; depth: number },
  result: CollectedPage | string,
  origin: string,
  learner: RouteLearner,
  scope: string | null,
): { report: PageReport; opens: Map<string, string> } {
  const opens = new Map<string, string>();
  const report: PageReport = {
    url: item.url,
    route: item.route,
    finalUrl: null,
    status: null,
    title: "",
    depth: item.depth,
    error: null,
    links: [],
    clickables: [],
    skeleton: null,
    timing: null,
    axe: null,
    axeError: null,
  };
  if (typeof result === "string") return { report: { ...report, error: result }, opens };
  report.title = result.title;
  report.status = result.status;
  report.clickables = result.clickables;
  report.skeleton = result.skeleton ?? null;
  report.timing = result.timing ?? null;
  if (typeof result.axe === "string") report.axeError = result.axe;
  else report.axe = result.axe ?? null;
  const final = new URL(result.url);
  const finalPage = pageUrl(result.url, result.url, final.origin);
  if (finalPage && sameKey(finalPage) !== sameKey(item.url)) report.finalUrl = result.url;
  // A page that sends visitors to another site (often a sign-in page): its links aren't this site's.
  if (final.origin !== origin) return { report, opens };
  const { kept, withQuery } = readLinks(result, origin, scope, learner, opens);
  // Routes after all the page's links are seen: a list of slugs on one page is often what gives them away.
  report.route = learner.route(item.url);
  for (const [url, text] of kept) {
    const found = withQuery.get(url);
    report.links.push({ url, route: learner.route(url), text, ...(found ? { opens: [...found] } : {}) });
  }
  return { report, opens };
}

/**
 * A page's links on the site, each once (with its text), and the full addresses with a query each was linked at. Notes
 * each link's first full address in `opens`, where it'll be opened.
 */
function readLinks(
  result: CollectedPage,
  origin: string,
  scope: string | null,
  learner: RouteLearner,
  opens: Map<string, string>,
): { kept: Map<string, string>; withQuery: Map<string, Set<string>> } {
  const kept = new Map<string, string>();
  const withQuery = new Map<string, Set<string>>();
  for (const link of result.links) {
    const url = pageUrl(link.href, result.url, origin);
    if (!url || (scope && !url.startsWith(scope))) continue;
    const open = openUrl(link.href, result.url, origin) ?? url;
    if (open !== url && new URL(open).search) {
      const found = withQuery.get(url) ?? new Set<string>();
      if (found.size < MAX_OPENS) found.add(open);
      withQuery.set(url, found);
    }
    if (kept.has(url)) continue;
    kept.set(url, link.text);
    opens.set(url, open);
    learner.observe(url);
  }
  return { kept, withQuery };
}

async function readRobots(origin: string, deps: CrawlDeps): Promise<Robots> {
  const text = await deps.fetchText(`${origin}/robots.txt`).catch(() => null);
  return parseRobots(text ?? "");
}

/** The pages the site's sitemaps list: those robots.txt names on this site, else /sitemap.xml; indexes followed. */
async function readSitemaps(origin: string, robots: Robots, deps: CrawlDeps): Promise<string[]> {
  const files = robots.sitemaps.filter((s) => s.startsWith(`${origin}/`));
  if (files.length === 0) files.push(`${origin}/sitemap.xml`);
  const pages = new Set<string>();
  let read = 0;
  while (files.length > 0 && read < MAX_SITEMAP_FILES && pages.size < MAX_SITEMAP_URLS) {
    const file = files.shift()!;
    read++;
    const xml = await deps.fetchText(file).catch(() => null);
    if (!xml) continue;
    const found = parseSitemap(xml);
    files.push(...found.sitemaps.filter((s) => s.startsWith(`${origin}/`)));
    for (const page of found.pages) {
      if (pages.size >= MAX_SITEMAP_URLS) break;
      const url = pageUrl(page, origin, origin);
      if (url) pages.add(url);
    }
  }
  return [...pages];
}

/**
 * A site map's crawl, shared by the extension (in the person's browser) and the crawler service (headless Chromium on a
 * server): which links to follow, how routes are named, robots.txt, and what's read from each page. Nothing here knows
 * how a page is opened; that comes in through {@link CrawlDeps}.
 */
export * from "./axe";
export * from "./collect";
export * from "./crawl";
export * from "./popups";
export * from "./robots";
export * from "./session";
export * from "./urls";

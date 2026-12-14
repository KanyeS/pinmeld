import type { FeedItemResponse, FeedResponse } from "@pinmeld/api";
import { ApiError, api } from "@/lib/api";

/** A feed, or why it can't be shown. */
type Loaded = { feed: FeedResponse } | { error: string };

/** Feeds already read on this page, so redrawing the doc while someone types doesn't ask again. The server keeps them 15 minutes. */
const known = new Map<string, Promise<Loaded>>();

/** A feed shown in a doc (![[feed:…]]), read by the server. */
export function loadFeed(orgId: string, url: string): Promise<Loaded> {
  const key = `${orgId}/${url}`;
  let found = known.get(key);
  if (!found) {
    found = api
      .get("/api/orgs/{orgId}/feed", { params: { path: { orgId }, query: { url } } })
      .then((feed): Loaded => ({ feed }))
      .catch((e: unknown): Loaded => ({ error: e instanceof ApiError ? e.message : "The feed couldn't be read." }));
    known.set(key, found);
    // Asked again after a while, so a doc left open picks up new entries (and a feed that was down comes back).
    void found.then(() => setTimeout(() => known.delete(key), 5 * 60_000));
  }
  return found;
}

/** A link that opens outside Pinmeld. Addresses come from the server, which only ever gives http and https ones. */
function outside(href: string, text: string, className?: string): HTMLAnchorElement {
  const a = document.createElement("a");
  a.href = href;
  a.target = "_blank";
  a.rel = "noopener noreferrer";
  a.textContent = text;
  if (className) a.className = className;
  return a;
}

const dateFormat = new Intl.DateTimeFormat(undefined, { day: "numeric", month: "short", year: "numeric" });

function item(entry: FeedItemResponse): HTMLLIElement {
  const li = document.createElement("li");
  const title = entry.title ?? entry.summary?.slice(0, 80) ?? "Untitled";
  if (entry.link) li.append(outside(entry.link, title, "doc-feed-title"));
  else {
    const span = document.createElement("span");
    span.className = "doc-feed-title";
    span.textContent = title;
    li.append(span);
  }
  if (entry.published) {
    const time = document.createElement("time");
    time.className = "doc-feed-date";
    time.dateTime = entry.published;
    time.textContent = dateFormat.format(new Date(entry.published));
    li.append(time);
  }
  if (entry.summary && entry.title) {
    const summary = document.createElement("span");
    summary.className = "doc-feed-summary";
    summary.textContent = entry.summary;
    li.append(summary);
  }
  return li;
}

/**
 * Fills a ![[feed:…]] placeholder (reading.ts) with the feed's newest entries: its name (leading to its site), then each
 * entry's title (leading to it), date and summary, all as text. When it can't be read, the link to the feed stays, with
 * why in its title.
 */
export function fillFeedEmbed(el: HTMLElement, loaded: Loaded) {
  const link = el.querySelector<HTMLAnchorElement>("a");
  if ("error" in loaded) {
    link?.setAttribute("title", `Not shown: ${loaded.error}`);
    el.classList.add("doc-feed-unavailable");
    return;
  }
  const { feed } = loaded;
  const count = Number(el.dataset.feedCount) || 5;

  const head = document.createElement("div");
  head.className = "doc-feed-head";
  const name = el.dataset.title ?? feed.title ?? new URL(feed.url).hostname;
  head.append(outside(feed.link ?? feed.url, name));
  const kind = document.createElement("span");
  kind.className = "doc-feed-kind";
  kind.textContent = "Feed";
  kind.title = feed.url;
  head.append(kind);

  const box = document.createElement("div");
  box.className = "doc-feed";
  box.append(head);
  const entries = feed.items.slice(0, count);
  if (entries.length) {
    const list = document.createElement("ul");
    list.className = "doc-feed-items";
    list.append(...entries.map(item));
    box.append(list);
  } else {
    const empty = document.createElement("div");
    empty.className = "doc-feed-empty";
    empty.textContent = "No entries yet.";
    box.append(empty);
  }
  el.replaceChildren(box);
}

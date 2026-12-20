import { enhance } from "@pinmeld/docs/enhance";
import { renderMarkdown } from "@pinmeld/docs/reading";
import { docsApi } from "@/lib/docsApi";

/**
 * ![[Doc]] in the reading view: the doc's text, read-only, in a frame with its name (and organisation, for a vault's
 * embeds of your organisations' docs). It's read as the reader, so it shows only what they could open themselves, and
 * read again every so often while the page is showing, so it stays up to date. Inside it, links and embeds are shown
 * as plain text: an embed never shows another, so docs that embed each other can't loop.
 */

const REFRESH_MS = 20_000;

/** Fills one placeholder; keeps the link if the doc can't be read. Returns the text it showed, to skip redrawing it. */
async function fill(el: HTMLElement, last: string | null): Promise<string | null> {
  const id = el.dataset.embedId ?? "";
  const doc = await docsApi.text(id).catch(() => null);
  if (!doc || !el.isConnected) return last;
  if (doc.content === last) return last;
  const link = el.querySelector<HTMLAnchorElement>(":scope > a, :scope > .doc-embed-caption > a");
  const caption = document.createElement("span");
  caption.className = "doc-embed-caption";
  const open = document.createElement("a");
  open.className = "doc-wikilink";
  open.href = link?.getAttribute("href") ?? "#";
  open.textContent = doc.title;
  caption.append(open);
  if (el.dataset.elsewhere) {
    const where = document.createElement("span");
    where.textContent = `in ${el.dataset.elsewhere}`;
    caption.append(where);
  }
  const body = document.createElement("div");
  body.className = "doc-embed-body";
  // renderMarkdown escapes all raw HTML; guest mode shows its links and embeds as plain text.
  body.innerHTML = renderMarkdown(doc.content, { guest: true, doc: () => null, noSources: "" });
  el.replaceChildren(caption, body);
  el.classList.add("filled");
  void enhance(body);
  return doc.content;
}

/** Fills every doc embed under `root` and keeps them up to date until the returned function is called. */
export function showDocEmbeds(root: HTMLElement): () => void {
  const embeds = [...root.querySelectorAll<HTMLElement>("[data-embed-id]")];
  if (embeds.length === 0) return () => undefined;
  const shown = new Map<HTMLElement, string | null>();
  const refresh = () => {
    if (document.visibilityState !== "visible") return;
    for (const el of embeds) void fill(el, shown.get(el) ?? null).then((text) => shown.set(el, text));
  };
  refresh();
  const timer = window.setInterval(refresh, REFRESH_MS);
  return () => window.clearInterval(timer);
}

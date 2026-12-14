import type { Anchor } from "@pinmeld/overlay";
import { capPage, type PageForImprove } from "../lib/claude-helper";
import type { PageAnnotation } from "./context";
import { pageForImprove } from "./improve-context";

/**
 * What the panel attaches to a chat with Claude, as text in tags: a comment thread (from "Ask Claude" on it) and the
 * page around it. Claude's instructions (the helper's system prompt) treat all of it as data.
 */

const attr = (value: unknown) => String(value ?? "").replace(/["<>\n]/g, " ");

function tag(name: string, value: string | undefined, attrs = ""): string {
  return value?.trim() ? `<${name}${attrs}>\n${value.trim()}\n</${name}>` : "";
}

/** The page: its address, title, headings, and the part around `anchor` (the commented element), if given. */
export function pageContext(url: string, page: PageForImprove | undefined): string {
  const p = capPage(page);
  const element = p?.element;
  return [
    "<page>",
    tag("url", url),
    tag("title", p?.title),
    tag("description", p?.description),
    tag("headings", p?.outline?.join("\n")),
    tag("section_text", p?.section),
    element &&
      tag(
        "element",
        [`tag: ${element.tag}`, `selector: ${element.selector}`, element.label && `label: ${element.label}`]
          .filter(Boolean)
          .join("\n"),
      ),
    tag("element_text", element?.text),
    tag("element_html", element?.html),
    tag("highlighted_text", p?.quote),
    "</page>",
  ]
    .filter(Boolean)
    .join("\n");
}

/** A comment's thread: the comment and its replies, oldest first, with the id Claude uses to propose a reply. */
export function threadContext(a: PageAnnotation, number: number): string {
  const lines = [
    `<thread id="${attr(a.id)}" number="${number}" status="${attr(a.status)}">`,
    tag("comment", a.body, ` author="${attr(a.author.displayName || "Someone")}" at="${attr(a.createdAt)}"`),
    ...(a.replies ?? []).map((r) =>
      tag("reply", r.body, ` author="${attr(r.author.displayName || "Someone")}" at="${attr(r.createdAt)}"`),
    ),
    "</thread>",
  ];
  const onThisPage = a.pageUrl ? sameAddress(a.pageUrl, location.href) : true;
  const page = pageContext(a.pageUrl || location.href, onThisPage ? pageForImprove(a.anchor as Anchor) : undefined);
  return `${lines.filter(Boolean).join("\n")}\n${page}`;
}

/** The chip for a thread: its number on the page and the start of what it says. */
export function threadLabel(a: PageAnnotation, number: number): string {
  const text = (a.body || "").replace(/\s+/g, " ").trim();
  const start = text.length > 48 ? `${text.slice(0, 47)}…` : text;
  return `${number > 0 ? `#${number} ` : ""}${a.author.displayName || "Someone"}${start ? `: ${start}` : ""}`;
}

function sameAddress(a: string, b: string): boolean {
  try {
    const x = new URL(a);
    const y = new URL(b);
    return x.origin === y.origin && x.pathname === y.pathname;
  } catch {
    return false;
  }
}

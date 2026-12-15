/**
 * "Go to" from a site map's problem: the page was opened to show one element (by its CSS selector). It's found (waiting a
 * while for pages that draw late), scrolled to and outlined for a few seconds, or a note says why it couldn't be.
 * Drawn in a shadow root of its own, so the page's styles don't reach it, and never in the way of the page's clicks.
 */
import goToCss from "./styles/go-to.css?inline";

/** How long to wait for the element: pages built by script draw some time after they load. */
const WAIT_MS = 15_000;
const POLL_MS = 250;
/** How long the outline stays. */
const SHOW_MS = 8_000;

/**
 * Finds the element: a site map writes one inside a shadow root as the host's selector, " >>> ", then the element's
 * within the root (open roots only).
 */
export function findElement(selector: string): Element | null {
  let scope: Document | ShadowRoot | null = document;
  let found: Element | null = null;
  for (const part of selector.split(" >>> ")) {
    if (!scope) return null;
    found = scope.querySelector(part);
    scope = found?.shadowRoot ?? null;
  }
  return found;
}

export async function showElement(selector: string): Promise<void> {
  let element: Element | null;
  try {
    element = findElement(selector);
  } catch {
    note(`Pinmeld can't look for this element: “${shorten(selector)}” isn't a selector this browser understands.`);
    return;
  }
  for (let waited = 0; !element && waited < WAIT_MS; waited += POLL_MS) {
    await new Promise((resolve) => setTimeout(resolve, POLL_MS));
    element = findElement(selector);
  }
  if (!element) {
    note(
      `Pinmeld couldn't find this element on the page: ${shorten(selector)}. The page may have changed since it was mapped, or show it only after you do something.`,
    );
    return;
  }
  element.scrollIntoView({ block: "center", inline: "nearest", behavior: "smooth" });
  const box = element.getBoundingClientRect();
  if (box.width === 0 && box.height === 0) {
    note(`Pinmeld found this element, but it's hidden right now: ${shorten(selector)}.`);
    return;
  }
  outline(element, selector);
}

/** An outline that follows the element (it may move as the page scrolls or lays out) until it fades. */
function outline(element: Element, selector: string): void {
  const { host, root } = layer();
  const frame = document.createElement("div");
  frame.className = "frame";
  const label = document.createElement("div");
  label.className = "label";
  label.textContent = shorten(selector);
  root.append(frame, label);

  const started = performance.now();
  const follow = () => {
    if (!host.isConnected) return;
    const r = element.getBoundingClientRect();
    frame.style.transform = `translate(${r.left - 4}px, ${r.top - 4}px)`;
    frame.style.width = `${r.width + 8}px`;
    frame.style.height = `${r.height + 8}px`;
    const above = r.top > 28;
    label.style.transform = `translate(${Math.max(4, r.left - 4)}px, ${above ? r.top - 28 : r.bottom + 8}px)`;
    if (performance.now() - started < SHOW_MS) requestAnimationFrame(follow);
    else {
      host.classList.add("gone");
      setTimeout(() => host.remove(), 400);
    }
  };
  requestAnimationFrame(follow);
  addEventListener("keydown", (e) => e.key === "Escape" && host.remove(), { once: true });
}

/** A note in the corner, for a few seconds. */
function note(text: string): void {
  const { host, root } = layer();
  const box = document.createElement("div");
  box.className = "note";
  box.setAttribute("role", "status");
  box.textContent = text;
  root.append(box);
  setTimeout(() => host.remove(), 8_000);
}

function layer(): { host: HTMLElement; root: ShadowRoot } {
  document.querySelector("pinmeld-go-to")?.remove();
  const host = document.createElement("pinmeld-go-to");
  host.style.cssText = "all: initial; position: fixed; inset: 0; z-index: 2147483647; pointer-events: none;";
  const root = host.attachShadow({ mode: "closed" });
  const style = document.createElement("style");
  style.textContent = goToCss;
  root.append(style);
  document.documentElement.append(host);
  return { host, root };
}

function shorten(text: string): string {
  return text.length > 120 ? `${text.slice(0, 117)}…` : text;
}

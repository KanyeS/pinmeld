import { hidePopups, type PageShot } from "@pinmeld/sitemap";

/**
 * A full-page screenshot of the crawl's tab, for site maps that take them. Browsers only capture what's on screen, so the
 * page is scrolled a screen at a time and the pieces drawn one below the other, as comments' full-page captures are.
 * Pop-ups (cookie banners, chat bubbles, sign-up boxes, and the map's own list) are hidden first (see hidePopups).
 * Other things fixed to the screen (a header) would show in every piece: after the first, they're hidden.
 * Pinmeld's own things on the page (its button, comment pins, outlines) are hidden from the start.
 * Capturing needs access to all sites ("<all_urls>"), which browsers require for screenshots.
 */

/** The image is at most this wide (shrunk to fit) and this tall (longer pages are cut off). */
const MAX_WIDTH = 1280;
const MAX_HEIGHT = 12_000;
/** Chrome takes at most two screenshots a second. */
const CAPTURE_GAP_MS = 550;
/** For the page to draw what scrolled into view. */
const PAINT_MS = 150;

interface Measure {
  height: number;
  width: number;
  view: number;
}

/**
 * In the page: its size, with Pinmeld's own elements hidden (`null`, before the first piece), fixed things hidden too
 * (`true`), or everything shown again (`false`). Like any injected function, it can't use anything outside its body.
 */
function prepare(hide: boolean | null): Measure {
  const key = "data-pinmeld-shot-hidden";
  const conceal = (el: HTMLElement) => {
    if (el.hasAttribute(key) || el.style.visibility === "hidden") return;
    el.setAttribute(key, el.style.visibility);
    el.style.setProperty("visibility", "hidden", "important");
  };
  if (hide === null) {
    // Its hosts hang off <html> or <body>; their insides are in shadow roots, hidden with them.
    for (const el of document.querySelectorAll<HTMLElement>("*")) if (el.localName.startsWith("pinmeld-")) conceal(el);
  } else if (hide === true) {
    for (const el of document.querySelectorAll<HTMLElement>("body *")) {
      const position = getComputedStyle(el).position;
      if (position === "fixed" || position === "sticky") conceal(el);
    }
  } else {
    for (const el of document.querySelectorAll<HTMLElement>(`[${key}]`)) {
      el.style.visibility = el.getAttribute(key) ?? "";
      el.removeAttribute(key);
    }
    window.scrollTo(0, 0);
  }
  return {
    height: Math.max(document.documentElement.scrollHeight, document.body?.scrollHeight ?? 0),
    width: document.documentElement.clientWidth || window.innerWidth,
    view: window.innerHeight,
  };
}

/** In the page: scrolls to `y` and says where it ended up (the last screen stops at the bottom). */
function scrollTo(y: number): number {
  window.scrollTo(0, y);
  return window.scrollY;
}

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

async function run<A extends unknown[], R>(tabId: number, func: (...args: A) => R, ...args: A): Promise<R> {
  const [result] = await chrome.scripting.executeScript({ target: { tabId }, func, args });
  return result?.result as R;
}

/** The tab's whole page as WebP (JPEG where WebP can't be made); null when it can't be taken. */
export async function fullPageShot(tabId: number, windowId: number, hide: string[] = []): Promise<PageShot | null> {
  let hidden = false;
  try {
    // The page has been read already: what's hidden here only leaves the screenshot (and isn't shown again).
    await run(tabId, hidePopups, hide).catch(() => 0);
    // Shown again (and scrolled back to the top) in finally, whatever happens.
    const size = await run(tabId, prepare, null);
    if (!size?.width || !size.view) return null;
    const scale = Math.min(1, MAX_WIDTH / size.width);
    const cssHeight = Math.min(size.height, MAX_HEIGHT);
    const canvas = new OffscreenCanvas(Math.round(size.width * scale), Math.max(1, Math.round(cssHeight * scale)));
    const context = canvas.getContext("2d");
    if (!context) return null;
    let last = 0;
    for (let y = 0; y < cssHeight; y += size.view) {
      const at = await run(tabId, scrollTo, y);
      if (y > 0 && !hidden) {
        await run(tabId, prepare, true);
        hidden = true;
      }
      await sleep(Math.max(PAINT_MS, last + CAPTURE_GAP_MS - Date.now()));
      const shot = await chrome.tabs.captureVisibleTab(windowId, { format: "png" });
      last = Date.now();
      const frame = await createImageBitmap(await (await fetch(shot)).blob());
      // The screen spans the image's width; its height follows in proportion.
      context.drawImage(
        frame,
        0,
        Math.round(at * scale),
        canvas.width,
        Math.round(frame.height * (canvas.width / frame.width)),
      );
      frame.close();
      if (at + size.view >= size.height) break; // reached the bottom
    }
    let image = await canvas.convertToBlob({ type: "image/webp", quality: 0.8 });
    if (image.type !== "image/webp") image = await canvas.convertToBlob({ type: "image/jpeg", quality: 0.8 });
    return { image, width: canvas.width, height: canvas.height };
  } catch {
    return null; // the page is still mapped, without one
  } finally {
    await run(tabId, prepare, false).catch(() => undefined);
  }
}

/** Whether screenshots can be taken: browsers require access to all sites for them. */
export function canTakeScreenshots(): Promise<boolean> {
  return chrome.permissions.contains({ origins: ["<all_urls>"] });
}

/** A picture as a data: URL, to send in a message (messages carry text, not files). */
export function asDataUrl(image: Blob): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result));
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(image);
  });
}

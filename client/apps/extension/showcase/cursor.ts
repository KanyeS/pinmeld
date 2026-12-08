import type { BrowserContext, Locator, Page } from "playwright-core";

/**
 * A visible mouse pointer for the recording (headless Chromium draws none): an arrow that follows the page's real mouse
 * events, with a ripple on each click. It sits in the top layer (a popover), above Pinmeld's own UI, and never takes
 * clicks.
 */
const CURSOR_SCRIPT = `(() => {
  if (window.top !== window) return;
  const install = () => {
    if (document.getElementById("showcase-cursor")) return;
    const cursor = document.createElement("div");
    cursor.id = "showcase-cursor";
    cursor.popover = "manual";
    cursor.style.cssText = "all:initial;position:fixed;inset:auto;left:0;top:0;width:26px;height:30px;margin:0;padding:0;border:0;background:transparent;pointer-events:none;overflow:visible;transform:translate(-100px,-100px);z-index:2147483647;";
    cursor.innerHTML = '<svg width="26" height="30" viewBox="0 0 26 30" style="filter:drop-shadow(0 2px 3px rgb(0 0 0/.45))"><path d="M3 2 L3 24 L9 18.5 L13 27.5 L16.5 26 L12.6 17 L21 17 Z" fill="#fff" stroke="#111" stroke-width="1.6" stroke-linejoin="round"/></svg>';
    document.documentElement.append(cursor);
    cursor.showPopover();
    // Stay on top of anything else that later enters the top layer.
    const raise = () => { if (cursor.matches(":popover-open")) { cursor.hidePopover(); } cursor.showPopover(); };
    new MutationObserver(() => { if (document.documentElement.lastElementChild !== cursor) { document.documentElement.append(cursor); raise(); } })
      .observe(document.documentElement, { childList: true });
    addEventListener("mousemove", (e) => { cursor.style.transform = "translate(" + (e.clientX - 3) + "px," + (e.clientY - 2) + "px)"; }, true);
    addEventListener("mousedown", (e) => {
      const ring = document.createElement("div");
      ring.style.cssText = "position:fixed;pointer-events:none;left:" + (e.clientX - 22) + "px;top:" + (e.clientY - 22) + "px;width:44px;height:44px;border-radius:50%;background:rgb(124 58 237/.35);border:2px solid rgb(167 139 250/.9);transform:scale(.3);opacity:1;transition:transform .45s ease-out,opacity .45s ease-out;";
      ring.popover = "manual";
      ring.style.margin = "0";
      document.documentElement.append(ring);
      ring.showPopover();
      raise();
      requestAnimationFrame(() => { ring.style.transform = "scale(1.2)"; ring.style.opacity = "0"; });
      setTimeout(() => ring.remove(), 600);
    }, true);
  };
  if (document.documentElement) install();
  addEventListener("DOMContentLoaded", install);
})();`;

export async function addCursor(context: BrowserContext): Promise<void> {
  await context.addInitScript(CURSOR_SCRIPT);
}

/** Where the pointer is, per page, so each move starts from where the last one ended. */
const positions = new WeakMap<Page, { x: number; y: number }>();

const ease = (t: number) => (t < 0.5 ? 4 * t * t * t : 1 - (-2 * t + 2) ** 3 / 2);

/** Glides the pointer to a point, the way a person moves a mouse: quick in the middle, slow at the ends. */
export async function glide(page: Page, x: number, y: number, ms = 700): Promise<void> {
  const from = positions.get(page) ?? { x: x - 220, y: y + 160 };
  const steps = Math.max(8, Math.round(ms / 16));
  for (let i = 1; i <= steps; i++) {
    const t = ease(i / steps);
    await page.mouse.move(from.x + (x - from.x) * t, from.y + (y - from.y) * t);
    await page.waitForTimeout(ms / steps);
  }
  positions.set(page, { x, y });
}

/** The centre of an element (or a point inside it, as fractions of its box). */
async function pointIn(target: Locator, fx = 0.5, fy = 0.5): Promise<{ x: number; y: number }> {
  await target.scrollIntoViewIfNeeded();
  const box = await target.boundingBox();
  if (!box) throw new Error(`Not on screen: ${target}`);
  return { x: box.x + box.width * fx, y: box.y + box.height * fy };
}

export async function hover(page: Page, target: Locator, options: { fx?: number; fy?: number; ms?: number } = {}) {
  const { x, y } = await pointIn(target, options.fx, options.fy);
  await glide(page, x, y, options.ms);
}

/** Glides to an element, pauses as a person would, and clicks it. */
export async function click(page: Page, target: Locator, options: { fx?: number; fy?: number; ms?: number } = {}) {
  await hover(page, target, options);
  await page.waitForTimeout(220);
  await page.mouse.down();
  await page.waitForTimeout(70);
  await page.mouse.up();
  await page.waitForTimeout(250);
}

/** Types at a natural pace. */
export async function type(page: Page, text: string, perKeyMs = 38): Promise<void> {
  for (const char of text) {
    await page.keyboard.type(char);
    await page.waitForTimeout(perKeyMs + (char === " " ? 25 : 0) + (/[.,!?]/.test(char) ? 120 : 0));
  }
}

/** Puts the pointer somewhere without showing the move (at the start of a clip). */
export async function placePointer(page: Page, x: number, y: number): Promise<void> {
  await page.mouse.move(x, y);
  positions.set(page, { x, y });
}

/** Drags one element onto another, gliding like a person would (for kanban cards and the like). */
export async function dragTo(page: Page, source: Locator, target: Locator): Promise<void> {
  await hover(page, source, { ms: 800 });
  await page.waitForTimeout(250);
  await page.mouse.down();
  const from = positions.get(page)!;
  // A small first move, so drag-and-drop libraries notice the drag starting.
  await page.mouse.move(from.x + 6, from.y + 4, { steps: 3 });
  positions.set(page, { x: from.x + 6, y: from.y + 4 });
  const box = await target.boundingBox();
  if (!box) throw new Error(`Not on screen: ${target}`);
  await glide(page, box.x + box.width / 2, box.y + box.height + 30, 1100);
  await page.waitForTimeout(250);
  await page.mouse.up();
}

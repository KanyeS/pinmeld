/** The most selectors a map can name to hide from its screenshots, and the longest one. */
export const MAX_HIDE_SELECTORS = 30;
export const MAX_HIDE_SELECTOR_LENGTH = 300;

/**
 * In the page, before it's read for a screenshot-enabled map it hides automatically detected pop-ups, then before its
 * screenshot it also hides what `extra` names (a map's own list, CSS selectors), so the map and its screenshots show
 * the page and not the same cookie banner on every one. It hides
 * - the elements `extra` names;
 * - the consent banners and chat bubbles of the common tools, by their known ids and classes;
 * - dialogs and overlays fixed to the screen: open modal dialogs, anything fixed that talks about cookies, consent or
 *   newsletters, and large fixed layers stacked above the page (a backdrop, a sign-up box). A header or toolbar fixed
 *   along the top and a full-height side panel are kept, and so is anything holding much of the page's own content
 *   (a fixed app shell);
 * and lets the page scroll again where a dialog had locked it. Hidden elements get `display: none`; the page isn't
 * shown again afterwards, as the crawl moves on from it. Like any injected function it can't use anything outside its
 * body. Gives how many elements it hid.
 */
export function hidePopups(extra: string[]): number {
  const KNOWN = [
    "#onetrust-consent-sdk",
    "#onetrust-banner-sdk",
    "#CybotCookiebotDialog",
    "#CybotCookiebotDialogBodyUnderlay",
    "#usercentrics-root",
    "#usercentrics-cmp-ui",
    "#qc-cmp2-container",
    ".qc-cmp2-container",
    "#didomi-host",
    ".fc-consent-root",
    "#truste-consent-track",
    ".truste_overlay",
    ".truste_box_overlay",
    "#cmpbox",
    "#cmpbox2",
    ".cc-window",
    ".cc-banner",
    "#cookie-law-info-bar",
    ".cky-consent-container",
    ".cky-overlay",
    "#hs-eu-cookie-confirmation",
    "#cookiescript_injected",
    ".osano-cm-window",
    "#termly-code-snippet-support",
    "[id^='sp_message_container']",
    "#credential_picker_container",
    "#credential_picker_iframe",
    "#attentive_overlay",
    "#intercom-container",
    ".intercom-lightweight-app",
    "#hubspot-messages-iframe-container",
    ".drift-frame-controller",
    ".drift-frame-chat",
    "#crisp-chatbox",
    ".tawk-min-container",
    "#launcher",
    "#zsiq_float",
    "#fc_frame",
  ];
  const WORDS =
    /cookie|consent|gdpr|privacy (settings|preferences|choices)|accept all|reject all|newsletter|subscribe|sign up for|% off|discount code/i;
  const mark = "data-pinmeld-popup-hidden";
  let hidden = 0;
  const hide = (el: Element) => {
    if (!(el instanceof HTMLElement || el instanceof SVGElement) || el.hasAttribute(mark)) return;
    el.setAttribute(mark, "");
    el.style.setProperty("display", "none", "important");
    hidden++;
  };
  const all = (selector: string) => {
    try {
      return [...document.querySelectorAll(selector)];
    } catch {
      return []; // not a selector this browser reads
    }
  };

  for (const selector of [...KNOWN, ...extra.map((s) => s.trim()).filter(Boolean)])
    for (const el of all(selector)) hide(el);
  for (const dialog of all("dialog[open]")) hide(dialog);

  const viewW = window.innerWidth || document.documentElement.clientWidth;
  const viewH = window.innerHeight || document.documentElement.clientHeight;
  const viewArea = Math.max(1, viewW * viewH);
  const links = Math.max(1, document.querySelectorAll("a[href]").length);

  /** Whether a fixed element is laid over the page rather than part of it. */
  const popsUp = (el: HTMLElement, style: CSSStyleDeclaration): boolean => {
    const box = el.getBoundingClientRect();
    if (box.width < 2 || box.height < 2) return false;
    // A fixed app shell or sidebar holding the page itself: never a pop-up.
    if (el.querySelector("main, [role=main]") || el.querySelectorAll("a[href]").length > links * 0.4) return false;
    // A bar along the top (a header, a toolbar) or a full-height side panel (navigation) is part of the page.
    const bar = box.top <= 1 && box.height <= 160 && box.width >= viewW * 0.9;
    const side = box.height >= viewH * 0.8 && box.width <= viewW * 0.35;
    if (bar || side) return false;
    if (el.getAttribute("aria-modal") === "true" || /^(alert)?dialog$/.test(el.getAttribute("role") ?? "")) return true;
    const text = el.textContent ?? "";
    if (text.length < 4000 && WORDS.test(text)) return true;
    const area =
      (Math.min(box.right, viewW) - Math.max(box.left, 0)) * (Math.min(box.bottom, viewH) - Math.max(box.top, 0));
    const z = Number.parseInt(style.zIndex, 10);
    return Math.max(0, area) / viewArea >= 0.25 && Number.isFinite(z) && z >= 100;
  };

  for (const el of document.querySelectorAll<HTMLElement>("body *")) {
    if (el.closest(`[${mark}]`)) continue;
    const style = getComputedStyle(el);
    if (style.position !== "fixed" || style.display === "none" || style.visibility === "hidden") continue;
    if (popsUp(el, style)) hide(el);
  }

  // Dialogs lock scrolling with overflow: hidden (or by pinning the body); a full-page screenshot needs it back.
  for (const el of [document.documentElement, document.body]) {
    if (!el) continue;
    const style = getComputedStyle(el);
    if (style.overflow === "hidden" || style.overflowY === "hidden")
      el.style.setProperty("overflow", "visible", "important");
    if (el === document.body && style.position === "fixed") {
      el.style.setProperty("position", "static", "important");
      el.style.setProperty("top", "auto", "important");
    }
  }
  return hidden;
}

/**
 * In the page, before it's read: clicks the button that closes each of a site's own pop-ups, as the map names them (CSS
 * selectors: a consent box's Accept, a newsletter box's close). For each selector, the first match that's showing is
 * clicked; one that isn't on the page is skipped. Most sites remember the choice in a cookie, so the pop-up stays away
 * for the rest of the crawl. Then waits a moment (at most `waitMs`) for what was clicked to go. Like any injected
 * function it can't use anything outside its body. Gives how many it clicked.
 */
export async function dismissPopups(selectors: string[], waitMs = 1500): Promise<number> {
  const showing = (el: Element) => {
    if (!(el instanceof HTMLElement)) return false;
    if (el.getClientRects().length === 0) return false;
    const style = getComputedStyle(el);
    return style.visibility !== "hidden" && style.display !== "none" && !el.closest("[inert]");
  };
  const find = (selector: string) => {
    try {
      return [...document.querySelectorAll(selector)].find(showing) as HTMLElement | undefined;
    } catch {
      return undefined; // not a selector this browser reads
    }
  };
  // Pop-ups often come up a moment after the page loads: look again for a while before giving up on them.
  const wanted = selectors.map((s) => s.trim()).filter(Boolean);
  if (wanted.length === 0) return 0;
  const clicked: HTMLElement[] = [];
  const left = new Set(wanted);
  const until = Date.now() + waitMs;
  for (;;) {
    for (const selector of [...left]) {
      const el = find(selector);
      if (!el) continue;
      left.delete(selector);
      clicked.push(el);
      el.click();
    }
    if (left.size === 0 || Date.now() >= until) break;
    await new Promise((r) => setTimeout(r, 150));
  }
  // Give what was clicked a moment to close (and any closing animation to finish).
  const closedBy = Date.now() + Math.min(waitMs, 1000);
  while (clicked.some((el) => el.isConnected && showing(el)) && Date.now() < closedBy)
    await new Promise((r) => setTimeout(r, 100));
  return clicked.length;
}

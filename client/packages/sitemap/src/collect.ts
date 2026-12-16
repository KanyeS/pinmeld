/**
 * One box of a page's skeleton: what it is and where it was, in document pixels. No styles and no text beyond short
 * labels (headings, buttons, links, field labels); paragraphs are just their boxes, and form fields never their values.
 */
export interface SkeletonBlock {
  /** landmark, heading, text, image, media, button, link, form, field or clickable. */
  k: string;
  /** x, y, width, height. */
  r: [number, number, number, number];
  /** A short label: the landmark's name, the heading's or button's text, the field's label and type. */
  t?: string;
  /** A heading's level. */
  l?: number;
  /** Problems with it (see SKELETON_ISSUES in the viewer). */
  i?: string[];
  /** A CSS selector for it, so a comment or a checklist can be pinned to it. */
  s?: string;
}

/**
 * One thing on a page a person can use: a link, a button, a field, a tab, a menu item, anything focusable, or something
 * that looks clickable. Unlike the skeleton's boxes these aren't capped per kind and include hidden ones (a closed menu's
 * items) and those far down the page.
 */
export interface PageControl {
  /**
   * Its role: link, button, textbox, searchbox, spinbutton, checkbox, radio, switch, combobox, listbox, option, slider,
   * tab, menuitem, menuitemcheckbox, menuitemradio, treeitem, file, disclosure (a summary), editable (contenteditable),
   * media (a video or audio with controls), focusable (only a tabindex) or clickable (looks clickable, not focusable).
   */
  k: string;
  /** Its accessible name, or a field's label. */
  n: string;
  /** The element: its tag, or an input's type. */
  t?: string;
  /** A CSS selector for it; inside a shadow root, the host's selector, " >>> ", then its own. */
  s: string;
  /** Where it was, when it was showing. */
  r?: [number, number, number, number];
  /** disabled, hidden, expanded, collapsed, checked, mixed, pressed, selected, required, readonly. */
  st?: string[];
  /** Problems: no-name, no-label, placeholder-label, keyboard (can't be reached), positive-tabindex. */
  i?: string[];
}

export interface Skeleton {
  /** The page's width and (cut-off) height. */
  w: number;
  h: number;
  blocks: SkeletonBlock[];
  /** Problems with the page as a whole: no-h1, many-h1, no-main, no-lang, no-title. */
  issues: string[];
  /** Everything on the page a person can use, in page order (at most MAX_CONTROLS). */
  controls?: PageControl[];
  /** Whether there were more than that. */
  controlsCapped?: boolean;
}

export interface Timing {
  /** Milliseconds to the first byte, to DOMContentLoaded and to load; bytes transferred; resources loaded. */
  ttfb: number | null;
  dcl: number | null;
  load: number | null;
  bytes: number | null;
  requests: number;
}

/** What a crawled page says about itself. */
export interface CollectedPage {
  url: string;
  title: string;
  /** The HTTP status of the page's own load, when the browser tells (Chrome does; Firefox may not). */
  status: number | null;
  links: { href: string; text: string }[];
  clickables: { text: string; element: string }[];
  skeleton?: Skeleton;
  timing?: Timing;
  /** What axe-core found, or why it couldn't run. */
  axe?: AxeViolation[] | string;
  /** The page shows a password field: with a redirect, a sign of a sign-in page (see looksLikeSignIn). */
  passwordField?: boolean;
}

/**
 * Runs in the crawled page (through `chrome.scripting.executeScript`), so it must not use anything from outside its own
 * body. Waits for the page to settle (apps draw their links after loading), then reads its links, its skeleton and the
 * problems with its structure.
 */
export async function collectPage(settleMs: number, maxWaitMs: number): Promise<CollectedPage> {
  const MAX_LINKS = 500;
  const MAX_CLICKABLES = 20;
  const MAX_ELEMENTS = 6000;
  const MAX_HEIGHT = 8000;
  const MAX_CONTROLS = 1000;
  const MAX_BLOCKS = {
    landmark: 40,
    heading: 60,
    form: 10,
    field: 60,
    button: 60,
    clickable: 20,
    image: 40,
    media: 10,
    link: 120,
    text: 120,
  };
  const short = (s: string, n: number) => {
    const t = s.replace(/\s+/g, " ").trim();
    return t.length > n ? `${t.slice(0, n - 1)}…` : t;
  };

  // Wait until the page stops changing: its links, its number of elements and its height (apps draw their content after
  // loading, often after fetching it) stay the same for settleMs, after a short first wait, or maxWaitMs passes.
  const settle = async () => {
    const started = Date.now();
    const shape = () =>
      `${document.links.length}/${document.getElementsByTagName("*").length}/${document.documentElement.scrollHeight}`;
    let last = shape();
    let stableSince = Date.now();
    while (Date.now() - started < maxWaitMs) {
      await new Promise((r) => setTimeout(r, 100));
      const now = shape();
      if (now !== last) {
        last = now;
        stableSince = Date.now();
      } else if (Date.now() - stableSince >= settleMs && Date.now() - started >= settleMs * 2) break;
    }
  };
  await settle();

  // Content that loads when it comes into view (lazy images, lists drawn as you scroll) is missing until it's scrolled
  // to: go down a screen at a time, as far as the skeleton reaches, then back to the top and wait for it to settle.
  const scrollThrough = async () => {
    const step = Math.max(innerHeight * 0.9, 300);
    const until = Date.now() + 6000;
    let y = 0;
    while (Date.now() < until && y + innerHeight < Math.min(document.documentElement.scrollHeight, MAX_HEIGHT)) {
      y += step;
      scrollTo({ top: y, behavior: "instant" });
      await new Promise((r) => setTimeout(r, 200));
    }
    if (y === 0) return;
    scrollTo({ top: 0, behavior: "instant" });
    await settle();
  };
  await scrollThrough();

  /** The element's accessible name, roughly: what a screen reader would announce. */
  const nameOf = (el: Element): string => {
    const labelledBy = el.getAttribute("aria-labelledby");
    if (labelledBy) {
      const root = el.getRootNode() as Document | ShadowRoot;
      const text = labelledBy
        .split(/\s+/)
        .map((id) => root.getElementById(id)?.textContent ?? "")
        .join(" ");
      if (text.trim()) return short(text, 80);
    }
    const aria = el.getAttribute("aria-label");
    if (aria?.trim()) return short(aria, 80);
    const alts = Array.from(el.querySelectorAll("img[alt]"))
      .map((i) => i.getAttribute("alt") ?? "")
      .join(" ");
    const text = (el.textContent ?? "").trim() || alts.trim();
    if (text) return short(text, 80);
    if (el instanceof HTMLInputElement && ["submit", "button", "reset"].includes(el.type)) return short(el.value, 80);
    return short(el.getAttribute("title") ?? "", 80);
  };

  /** A form field's label: its <label>, aria label or title. Placeholder alone doesn't count. */
  const labelOf = (el: HTMLElement): string => {
    const aria = el.getAttribute("aria-label") || el.getAttribute("aria-labelledby");
    if (aria) return nameOf(el);
    const id = el.id;
    const root = el.getRootNode() as Document | ShadowRoot;
    const label = (id && root.querySelector(`label[for="${CSS.escape(id)}"]`)) || el.closest("label");
    if (label?.textContent?.trim()) return short(label.textContent, 80);
    return short(el.getAttribute("title") ?? "", 80);
  };

  /**
   * A selector that finds the element again, ending with its tag: its id if unique, else a path of nth-of-type steps.
   * Inside a shadow root it's the host's selector, " >>> ", then the element's within the root.
   */
  const selectorOf = (el: Element): string => {
    const root = el.getRootNode();
    if (root instanceof ShadowRoot) return `${selectorOf(root.host)} >>> ${selectorIn(el, root)}`;
    return selectorIn(el, document);
  };
  const selectorIn = (el: Element, root: Document | ShadowRoot): string => {
    const steps: string[] = [];
    let current: Element | null = el;
    while (current && current !== document.documentElement && steps.length < 12) {
      if (current.id && root.querySelectorAll(`#${CSS.escape(current.id)}`).length === 1) {
        steps.unshift(`${current.localName}#${CSS.escape(current.id)}`);
        return steps.join(" > ");
      }
      const tag = current.localName;
      const parent: Element | null = current.parentElement;
      const same = parent ? Array.from(parent.children).filter((c) => c.localName === tag) : [];
      steps.unshift(same.length > 1 ? `${tag}:nth-of-type(${same.indexOf(current) + 1})` : tag);
      current = parent;
    }
    return steps.join(" > ");
  };

  const rectOf = (el: Element): [number, number, number, number] | null => {
    const b = el.getBoundingClientRect();
    if (b.width < 1 || b.height < 1) return null;
    const y = Math.round(b.top + scrollY);
    if (y > MAX_HEIGHT) return null;
    return [Math.round(b.left + scrollX), y, Math.round(b.width), Math.round(Math.min(b.height, MAX_HEIGHT - y))];
  };

  const visible = (el: Element) => {
    const style = getComputedStyle(el);
    return style.display !== "none" && style.visibility !== "hidden" && Number(style.opacity) !== 0;
  };
  const removedWithPopup = (el: Element) => el.closest("[data-pinmeld-popup-hidden]") !== null;

  const blocks: SkeletonBlock[] = [];
  const counts: Record<string, number> = {};
  const add = (el: Element, k: keyof typeof MAX_BLOCKS, extra: Omit<SkeletonBlock, "k" | "r"> = {}) => {
    if ((counts[k] ?? 0) >= MAX_BLOCKS[k]) return;
    const r = rectOf(el);
    if (!r || !visible(el)) return;
    counts[k] = (counts[k] ?? 0) + 1;
    const block: SkeletonBlock = { k, r, ...extra };
    // Every box can be found again: to pin a comment or a checklist to it, and to show it on the live page.
    block.s = selectorOf(el);
    if (!block.i?.length) delete block.i;
    blocks.push(block);
  };

  // Landmarks: the page's regions.
  const LANDMARKS =
    "header, nav, main, aside, footer, [role=banner], [role=navigation], [role=main], [role=complementary], [role=contentinfo], [role=search], section[aria-label], section[aria-labelledby]";
  for (const el of Array.from(document.querySelectorAll(LANDMARKS))) {
    const role = el.getAttribute("role") ?? el.localName;
    const name = el.getAttribute("aria-label") ? nameOf(el) : "";
    add(el, "landmark", { t: name ? `${role}: ${name}` : role });
  }

  const headings = () => {
    // Headings, in order: a level skipped going down (h2 to h4) is a problem.
    let lastLevel = 0;
    let h1s = 0;
    for (const el of Array.from(document.querySelectorAll("h1, h2, h3, h4, h5, h6, [role=heading]"))) {
      if (!visible(el)) continue;
      const level = el.getAttribute("aria-level")
        ? Number(el.getAttribute("aria-level"))
        : Number(el.localName.slice(1)) || 2;
      if (level === 1) h1s++;
      const issues = lastLevel > 0 && level > lastLevel + 1 ? ["skipped-level"] : [];
      if (!nameOf(el)) issues.push("empty-heading");
      lastLevel = level;
      add(el, "heading", { t: nameOf(el), l: level, i: issues });
    }
    return h1s;
  };
  const h1s = headings();

  const formsAndFields = () => {
    // Forms and their fields: labels and types, never values.
    for (const form of Array.from(document.querySelectorAll("form"))) {
      const method = (form.getAttribute("method") ?? "get").toUpperCase();
      add(form, "form", { t: short(`${method} ${form.getAttribute("action") ?? ""}`, 80) });
    }
    for (const el of Array.from(document.querySelectorAll<HTMLElement>("input, select, textarea"))) {
      const type = el instanceof HTMLInputElement ? el.type : el.localName;
      if (["hidden", "submit", "button", "reset", "image"].includes(type)) continue;
      const label = labelOf(el);
      const issues: string[] = [];
      if (!label) issues.push(el.getAttribute("placeholder") ? "placeholder-label" : "no-label");
      const required = el.hasAttribute("required") || el.getAttribute("aria-required") === "true";
      add(el, "field", {
        t: short(`${label || el.getAttribute("placeholder") || type} (${type}${required ? ", required" : ""})`, 80),
        i: issues,
      });
    }
  };
  formsAndFields();

  const buttonsAndImages = () => {
    // Buttons.
    for (const el of Array.from(
      document.querySelectorAll("button, [role=button], input[type=submit], input[type=button], input[type=reset]"),
    )) {
      const name = nameOf(el);
      add(el, "button", { t: name, i: name ? [] : ["no-name"] });
    }

    // Images and media.
    for (const el of Array.from(document.querySelectorAll("img, svg[role=img], [role=img]"))) {
      const missing = el.localName === "img" && !el.hasAttribute("alt") && el.getAttribute("role") !== "presentation";
      add(el, "image", { t: short(el.getAttribute("alt") ?? "", 60), i: missing ? ["no-alt"] : [] });
    }
    for (const el of Array.from(document.querySelectorAll("video, audio, iframe, canvas")))
      add(el, "media", { t: el.localName });
  };
  buttonsAndImages();

  const linksOf = () => {
    // Links: the links collected below, as boxes.
    const links: { href: string; text: string }[] = [];
    const seen = new Set<string>();
    for (const a of Array.from(document.querySelectorAll<HTMLAnchorElement | HTMLAreaElement>("a[href], area[href]"))) {
      if (removedWithPopup(a)) continue;
      const name = nameOf(a);
      if (a instanceof HTMLAnchorElement) add(a, "link", { t: name, i: name ? [] : ["no-text"] });
      if (links.length >= MAX_LINKS) continue;
      const href = a.href;
      if (!href || seen.has(href)) continue;
      seen.add(href);
      links.push({ href, text: short(name, 120) });
    }
    return links;
  };
  const links = linksOf();

  // Text: paragraphs and list items as bars, without their text.
  for (const el of Array.from(document.querySelectorAll("p, li, blockquote, pre, td"))) {
    if (el.querySelector("p, li, h1, h2, h3, h4, h5, h6, form")) continue;
    add(el, "text");
  }

  const unreachables = () => {
    // Clickable-looking things a keyboard can't reach: a pointer cursor or a click handler, but not a link, button, form
    // control or summary, no tabindex, and not inside or wrapping one. Only the outermost of nested ones counts.
    const INTERACTIVE =
      "a[href], button, input, select, textarea, summary, label, [tabindex], [contenteditable='true']";
    const looksClickable = (el: HTMLElement) => {
      const role = el.getAttribute("role");
      if (el.hasAttribute("onclick") || role === "link" || role === "button") return true;
      if (getComputedStyle(el).cursor !== "pointer") return false;
      return !el.parentElement || getComputedStyle(el.parentElement).cursor !== "pointer";
    };
    const unreachable = (el: HTMLElement) =>
      looksClickable(el) && !el.matches(INTERACTIVE) && !el.closest(INTERACTIVE) && !el.querySelector(INTERACTIVE);
    const clickables: { text: string; element: string }[] = [];
    const counted: HTMLElement[] = [];
    const all = Array.from(document.body?.querySelectorAll("*") ?? []).slice(0, MAX_ELEMENTS);
    for (const el of all) {
      if (counted.length >= MAX_CONTROLS) break;
      if (!(el instanceof HTMLElement) || !unreachable(el) || counted.some((c) => c.contains(el))) continue;
      const box = el.getBoundingClientRect();
      if (box.width === 0 || box.height === 0) continue;
      counted.push(el);
      if (clickables.length >= MAX_CLICKABLES) continue;
      const cls = typeof el.className === "string" ? el.className.trim().split(/\s+/)[0] : "";
      const text = short(el.textContent ?? el.getAttribute("aria-label") ?? "", 80);
      clickables.push({ text, element: el.tagName.toLowerCase() + (cls ? `.${short(cls, 40)}` : "") });
      add(el, "clickable", { t: text, i: ["keyboard"] });
    }
    return { clickables, unreachable: counted };
  };
  const { clickables, unreachable } = unreachables();

  const controlsOf = () => {
    // Everything a person can use, in the page and in open shadow roots: what's native, what has an interactive role,
    // what only has a tabindex, and (last) what looks clickable but can't be reached.
    const ROLES = new Set([
      "link",
      "button",
      "textbox",
      "searchbox",
      "spinbutton",
      "checkbox",
      "radio",
      "switch",
      "combobox",
      "listbox",
      "option",
      "slider",
      "tab",
      "menuitem",
      "menuitemcheckbox",
      "menuitemradio",
      "treeitem",
    ]);
    const CANDIDATES =
      "a[href], area[href], button, input, select, textarea, summary, [contenteditable], video[controls], audio[controls], [role], [tabindex]";
    const INPUT_ROLES: Record<string, string> = {
      button: "button",
      submit: "button",
      reset: "button",
      image: "button",
      checkbox: "checkbox",
      radio: "radio",
      range: "slider",
      number: "spinbutton",
      search: "searchbox",
      file: "file",
    };
    // The role an element has without an ARIA one, for each kind of element that has one.
    const NATIVE: [string, (el: Element) => string | null][] = [
      ["a[href], area[href]", () => "link"],
      ["button", () => "button"],
      [
        "input",
        (el) =>
          (el as HTMLInputElement).type === "hidden" ? null : (INPUT_ROLES[(el as HTMLInputElement).type] ?? "textbox"),
      ],
      [
        "select",
        (el) => ((el as HTMLSelectElement).multiple || (el as HTMLSelectElement).size > 1 ? "listbox" : "combobox"),
      ],
      ["textarea", () => "textbox"],
      ["details > summary", () => "disclosure"],
      ["video[controls], audio[controls]", () => "media"],
      [
        "[contenteditable]",
        (el) => ((el as HTMLElement).isContentEditable && !el.parentElement?.isContentEditable ? "editable" : null),
      ],
    ];
    const roleOf = (el: Element): string | null => {
      const role = el.getAttribute("role")?.trim().split(/\s+/)[0] ?? "";
      if (ROLES.has(role)) return role;
      const native = NATIVE.find(([selector]) => el.matches(selector));
      if (native) return native[1](el);
      const tabindex = Number(el.getAttribute("tabindex") ?? Number.NaN);
      return tabindex >= 0 ? "focusable" : null;
    };
    const shows = (el: Element) => {
      const check = (el as Element & { checkVisibility?: (o: object) => boolean }).checkVisibility;
      if (check) return check.call(el, { visibilityProperty: true, opacityProperty: true });
      return el.getClientRects().length > 0 && visible(el);
    };
    const boxOf = (el: Element): [number, number, number, number] | undefined => {
      const b = el.getBoundingClientRect();
      if (b.width < 1 || b.height < 1) return undefined;
      return [Math.round(b.left + scrollX), Math.round(b.top + scrollY), Math.round(b.width), Math.round(b.height)];
    };
    const checkedOf = (el: Element) => {
      if (!(el instanceof HTMLInputElement && (el.type === "checkbox" || el.type === "radio")))
        return el.getAttribute("aria-checked");
      return el.indeterminate ? "mixed" : String(el.checked);
    };
    const statesOf = (el: Element, role: string) => {
      const aria = (name: string) => el.getAttribute(`aria-${name}`) === "true";
      const expanded =
        role === "disclosure"
          ? String((el.parentElement as HTMLDetailsElement).open)
          : el.getAttribute("aria-expanded");
      const checked = checkedOf(el);
      const readOnly = (el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement) && el.readOnly;
      const states: [string, boolean][] = [
        ["disabled", el.matches(":disabled") || aria("disabled")],
        ["expanded", expanded === "true"],
        ["collapsed", expanded === "false"],
        ["checked", checked === "true"],
        ["mixed", checked === "mixed"],
        ["pressed", aria("pressed")],
        ["selected", aria("selected")],
        ["required", el.hasAttribute("required") || aria("required")],
        ["readonly", readOnly || aria("readonly")],
      ];
      return states.filter(([, on]) => on).map(([state]) => state);
    };
    const FIELDS = new Set(["textbox", "searchbox", "spinbutton", "combobox", "listbox", "slider", "file"]);
    const controls: PageControl[] = [];
    let capped = false;
    /** Its name, and the problem with it when it has none. */
    const named = (el: Element, k: string): [string, string | null] => {
      const field =
        el instanceof HTMLInputElement || el instanceof HTMLSelectElement || el instanceof HTMLTextAreaElement;
      if (el instanceof HTMLInputElement && ["submit", "button", "reset", "image"].includes(el.type)) {
        const n = short(el.getAttribute("aria-label") || el.value || el.getAttribute("alt") || "", 80);
        return [n, n ? null : "no-name"];
      }
      if (!field && !FIELDS.has(k)) {
        const n = nameOf(el);
        return [n, n ? null : "no-name"];
      }
      const n = labelOf(el as HTMLElement);
      if (n) return [n, null];
      const placeholder = el.getAttribute("placeholder");
      return placeholder ? [short(placeholder, 80), "placeholder-label"] : ["", "no-label"];
    };
    const controlOf = (el: Element, k: string, issues: string[]): PageControl => {
      const [n, problem] = named(el, k);
      const i = [...issues, ...(problem && k !== "clickable" ? [problem] : [])];
      if (Number(el.getAttribute("tabindex")) > 0) i.push("positive-tabindex");
      const r = shows(el) ? boxOf(el) : undefined;
      const st = [...statesOf(el, k), ...(r ? [] : ["hidden"])];
      const t = el instanceof HTMLInputElement ? el.type : el.localName;
      return { k, n, t, s: selectorOf(el), ...(r && { r }), ...(st.length > 0 && { st }), ...(i.length > 0 && { i }) };
    };
    const push = (el: Element, k: string, issues: string[] = []) => {
      if (controls.length < MAX_CONTROLS) controls.push(controlOf(el, k, issues));
      else capped = true;
    };
    let walked = 0;
    const walk = (root: Document | ShadowRoot) => {
      for (const el of Array.from(root.querySelectorAll("*"))) {
        if (++walked > MAX_ELEMENTS * 5) return;
        if (removedWithPopup(el)) continue;
        if (el.matches(CANDIDATES)) {
          const role = roleOf(el);
          const presentational = ["presentation", "none"].includes(el.getAttribute("role") ?? "");
          if (role && !(presentational && role === "focusable")) push(el, role);
        }
        if (el.shadowRoot) walk(el.shadowRoot);
      }
    };
    walk(document);
    for (const el of unreachable) push(el, "clickable", ["keyboard"]);
    return { controls, capped };
  };
  const controls = controlsOf();

  const pageProblems = () => {
    const pageIssues: string[] = [];
    if (h1s === 0) pageIssues.push("no-h1");
    if (h1s > 1) pageIssues.push("many-h1");
    if (!document.querySelector("main, [role=main]")) pageIssues.push("no-main");
    if (!document.documentElement.getAttribute("lang")) pageIssues.push("no-lang");
    if (!document.title.trim()) pageIssues.push("no-title");
    return pageIssues;
  };
  const pageIssues = pageProblems();

  const nav = performance.getEntriesByType("navigation")[0] as
    | (PerformanceNavigationTiming & { responseStatus?: number })
    | undefined;
  const resources = performance.getEntriesByType("resource") as PerformanceResourceTiming[];
  const ms = (v: number | undefined) => (v && v > 0 ? Math.round(v) : null);
  const bytes = (nav?.transferSize ?? 0) + resources.reduce((sum, r) => sum + (r.transferSize ?? 0), 0);
  const passwordField = [...document.querySelectorAll("input[type=password]")].some(
    (el) => el.getClientRects().length > 0 && getComputedStyle(el).visibility !== "hidden",
  );
  return {
    url: location.href,
    passwordField,
    title: short(document.title, 300),
    status: nav?.responseStatus ? nav.responseStatus : null,
    links,
    clickables,
    skeleton: {
      w: Math.max(document.documentElement.scrollWidth, innerWidth),
      h: Math.min(document.documentElement.scrollHeight, MAX_HEIGHT),
      blocks,
      issues: pageIssues,
      controls: controls.controls,
      controlsCapped: controls.capped,
    },
    timing: {
      ttfb: ms(nav?.responseStart),
      dcl: ms(nav?.domContentLoadedEventEnd),
      load: ms(nav?.loadEventEnd),
      bytes: bytes > 0 ? bytes : null,
      requests: resources.length + 1,
    },
  };
}

/** One accessibility rule axe-core found broken on a page, with up to five of the elements. */
export interface AxeViolation {
  id: string;
  /** minor, moderate, serious or critical. */
  impact: string;
  help: string;
  url: string;
  /** How many elements break it in all. */
  count: number;
  nodes: { s: string; html: string; r: [number, number, number, number] | null }[];
}

/**
 * Runs axe-core in the crawled page, after its script has been injected: WCAG 2 A and AA rules and best practices. Like
 * collectPage, it must not use anything from outside its own body.
 */
export async function runAxe(): Promise<AxeViolation[] | string> {
  const axe = (globalThis as unknown as { axe?: { run: (ctx: unknown, options: unknown) => Promise<unknown> } }).axe;
  if (!axe) return "axe-core didn't load in the page.";
  const short = (s: string, n: number) => {
    const t = s.replace(/\s+/g, " ").trim();
    return t.length > n ? `${t.slice(0, n - 1)}…` : t;
  };
  try {
    const results = (await axe.run(document, {
      runOnly: { type: "tag", values: ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa", "best-practice"] },
      resultTypes: ["violations"],
    })) as {
      violations: {
        id: string;
        impact: string | null;
        help: string;
        helpUrl: string;
        nodes: { target: unknown[]; html: string }[];
      }[];
    };
    return results.violations.slice(0, 40).map((v) => ({
      id: v.id,
      impact: v.impact ?? "minor",
      help: short(v.help, 200),
      url: v.helpUrl,
      count: v.nodes.length,
      nodes: v.nodes.slice(0, 5).map((n) => {
        const selector = n.target.filter((t): t is string => typeof t === "string").at(-1) ?? "";
        let r: [number, number, number, number] | null = null;
        try {
          const b = selector ? document.querySelector(selector)?.getBoundingClientRect() : null;
          if (b && b.width > 0 && b.height > 0) {
            r = [Math.round(b.left + scrollX), Math.round(b.top + scrollY), Math.round(b.width), Math.round(b.height)];
          }
        } catch {
          // A selector this document can't parse (inside a shadow root): no box.
        }
        return { s: short(selector, 300), html: short(n.html, 200), r };
      }),
    }));
  } catch (error) {
    return error instanceof Error ? error.message : String(error);
  }
}

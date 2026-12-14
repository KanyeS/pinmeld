import type { SiteMapCheckResponse, SkeletonBlock } from "@pinmeld/api";

/** The selector of a page's own checklist, not an element's (as the server keeps it). */
export const PAGE_SELECTOR = "body";

/** The most items one element's checklist keeps (as the server allows). */
export const MAX_PER_ELEMENT = 40;

/** What an element is called in a checklist's heading. */
export const KIND_LABELS: Record<string, string> = {
  page: "Page",
  landmark: "Region",
  heading: "Heading",
  text: "Text",
  image: "Image",
  media: "Video or audio",
  button: "Button",
  link: "Link",
  form: "Form",
  field: "Field",
  clickable: "Clickable",
};

/**
 * Checks people often keep on each kind of element: what a crawl can't tell, mostly how it works with a keyboard or a
 * screen reader, and how forms behave when they're filled in wrong. Offered when an element's checklist is started.
 */
export const SUGGESTED_CHECKS: Record<string, string[]> = {
  page: [
    "Tab order follows the page's reading order",
    "A skip link jumps past the navigation",
    "Zooming to 200% loses no content or functions",
    "Content reflows at 320 px wide without scrolling sideways",
    "Nothing moves, flashes or plays sound by itself",
    "The page title says where you are",
  ],
  field: [
    "The label stays visible while typing",
    "Required is shown in text, not by colour alone",
    "A wrong value shows an error next to the field",
    "The error is read out by a screen reader",
    "The error says how to fix it",
    "Autocomplete fills it in (name, email, address…)",
    "Pasting into it works",
    "The keyboard on a phone suits it (email, number, tel)",
    "Focus is clearly visible",
  ],
  form: [
    "Can be filled in and sent with the keyboard alone",
    "Enter sends it",
    "Sending with errors moves focus to the first error",
    "Errors are summed up at the top",
    "What was typed is kept after an error",
    "Success is announced, not only shown",
    "It can't be sent twice by double-clicking",
  ],
  button: [
    "Reachable with Tab",
    "Enter and Space both press it",
    "Focus is clearly visible",
    "Its name says what it does",
    "Its target is at least 24 × 24 px",
    "Shows it's busy while it works",
  ],
  link: [
    "Its text makes sense out of context",
    "Goes where it says",
    "Says when it opens a new tab or a file",
    "Focus is clearly visible",
  ],
  heading: ["Describes the section below it", "Its level fits the outline of the page"],
  image: [
    "Its alt text says what it shows, or it's decorative and has empty alt",
    "Any text in it is also on the page",
  ],
  media: [
    "Has captions",
    "Has a transcript or audio description",
    "Doesn't play by itself, or can be paused",
    "Its controls work with the keyboard",
  ],
  landmark: ["Its contents belong together", "Has a name if there's more than one of its kind"],
  text: [
    "Contrast is enough (4.5:1, or 3:1 for large text)",
    "Reads well with text spacing increased",
    "Plain language",
  ],
  clickable: [
    "Can be reached and used with the keyboard",
    "Has a role a screen reader announces",
    "Focus is clearly visible",
  ],
};

/** An element a checklist can be kept on: a skeleton box, or the page as a whole. */
export interface CheckTarget {
  selector: string;
  kind: string;
  label: string | null;
}

export function targetOf(block: SkeletonBlock): CheckTarget | null {
  return block.s ? { selector: block.s, kind: block.k, label: block.t ?? null } : null;
}

export const PAGE_TARGET: CheckTarget = { selector: PAGE_SELECTOR, kind: "page", label: null };

/** How far a checklist has got. */
export interface CheckCount {
  done: number;
  total: number;
}

function add(map: Map<string, CheckCount>, key: string, done: boolean) {
  const c = map.get(key) ?? { done: 0, total: 0 };
  c.total++;
  if (done) c.done++;
  map.set(key, c);
}

/** Counts per route, for the diagram's cards. */
export function countByRoute(checks: readonly SiteMapCheckResponse[]): Map<string, CheckCount> {
  const counts = new Map<string, CheckCount>();
  for (const c of checks) add(counts, c.route, c.done !== null);
  return counts;
}

/** A route's checks, by element selector. */
export function bySelector(
  checks: readonly SiteMapCheckResponse[],
  route: string,
): Map<string, SiteMapCheckResponse[]> {
  const out = new Map<string, SiteMapCheckResponse[]>();
  for (const c of checks) {
    if (c.route !== route) continue;
    const list = out.get(c.selector) ?? [];
    list.push(c);
    out.set(c.selector, list);
  }
  for (const list of out.values()) list.sort((a, b) => a.position - b.position);
  return out;
}

/** Counts per selector, for the skeleton's markers. */
export function countBySelector(checks: Map<string, SiteMapCheckResponse[]>): Map<string, CheckCount> {
  const out = new Map<string, CheckCount>();
  for (const [selector, list] of checks)
    out.set(selector, { total: list.length, done: list.filter((c) => c.done !== null).length });
  return out;
}

/** How an element is named in lists: its kind and label, or its selector. */
export function elementName(kind: string, label: string | null | undefined, selector: string): string {
  if (selector === PAGE_SELECTOR) return "The whole page";
  const what = KIND_LABELS[kind] ?? "Element";
  return label ? `${what}: ${label}` : `${what} (${selector})`;
}

/** The suggestions not yet on the checklist. */
export function suggestionsFor(kind: string, existing: readonly SiteMapCheckResponse[]): string[] {
  const have = new Set(existing.map((c) => c.text.trim().toLowerCase()));
  return (SUGGESTED_CHECKS[kind] ?? []).filter((s) => !have.has(s.toLowerCase()));
}

/** The open items, grouped by route then element, for the report. */
export interface OpenElement {
  route: string;
  selector: string;
  name: string;
  items: SiteMapCheckResponse[];
  total: number;
}

export function openItems(checks: readonly SiteMapCheckResponse[]): OpenElement[] {
  const groups = new Map<string, OpenElement>();
  for (const c of checks) {
    const key = `${c.route}\u0000${c.selector}`;
    const g = groups.get(key) ?? {
      route: c.route,
      selector: c.selector,
      name: elementName(c.kind, c.label, c.selector),
      items: [],
      total: 0,
    };
    g.total++;
    if (c.done === null) g.items.push(c);
    groups.set(key, g);
  }
  return [...groups.values()]
    .filter((g) => g.items.length > 0)
    .sort((a, b) => a.route.localeCompare(b.route) || a.name.localeCompare(b.name));
}

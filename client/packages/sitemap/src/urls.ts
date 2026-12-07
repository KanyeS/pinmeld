/**
 * Which addresses a site map's crawl visits, and how it groups them: pure, and tested in test/sitemap.test.ts.
 *
 * Pages are kept by address without the query or fragment (a `#/` or `#!/` route stays, for apps that route by
 * fragment), so filters and pagination don't turn one page into hundreds. A page is still opened at the full address
 * it was first linked by (see {@link openUrl}): some need their query to show anything (`/watch?v=…`). Addresses that differ only by an id share a
 * route (`/docs/8f2a…` and `/docs/91bc…` are both `/docs/:id`), and only a few pages of each route are visited.
 */

/** Links whose address looks like it does something rather than show a page: never followed. */
const ACTION =
  /(^|[/_.-])(log-?out|sign-?out|logoff|delete|remove|destroy|unsubscribe|deactivate|revoke|cancel-subscription)([/_.?-]|$)/i;
const ACTION_QUERY = /[?&](action|do|op|delete|remove|logout)=/i;

/** Files that aren't web pages. */
const FILE =
  /\.(pdf|zip|gz|tgz|rar|7z|dmg|exe|msi|pkg|deb|rpm|apk|iso|png|jpe?g|gif|webp|avif|svg|ico|bmp|tiff?|mp3|wav|ogg|flac|m4a|mp4|m4v|mov|avi|mkv|webm|docx?|xlsx?|pptx?|odt|ods|csv|json|xml|txt|rss|atom|css|js|mjs|map|woff2?|ttf|otf|eot)$/i;

/** A path segment that is an id rather than a name: numbers, UUIDs, long hex, long random-looking tokens, dates. */
function isId(segment: string): boolean {
  if (/^\d+$/.test(segment)) return true;
  if (/^[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}$/i.test(segment)) return true;
  if (/^[0-9a-f]{12,}$/i.test(segment)) return true;
  if (/^\d{4}-\d{2}(-\d{2})?$/.test(segment)) return true;
  // Random tokens (ULIDs, nanoids, base64): long, mixing letters and digits, without word separators.
  if (segment.length >= 16 && /^[A-Za-z0-9_-]+$/.test(segment) && /\d/.test(segment) && /[A-Za-z]/.test(segment)) {
    return !/[-_]/.test(segment) || (segment.match(/\d/g)?.length ?? 0) >= 4;
  }
  // A slug ending in an id: "blue-widget-1234".
  return /^[a-z0-9]+(-[a-z0-9]+)*-\d{3,}$/i.test(segment);
}

/** A route's path: ids replaced by `:id`, handles (`@name`, `~name`) by `@:handle`. */
function routePath(path: string): string {
  const segments = path.split("/").map((s) => {
    if (!s) return s;
    const decoded = decode(s);
    if (/^[@~][\p{L}\p{N}._-]+$/u.test(decoded)) return `${decoded[0]}:handle`;
    return isId(decoded) ? ":id" : s;
  });
  const joined = segments.join("/");
  return joined.length > 1 ? joined.replace(/\/$/, "") : joined;
}

/** The fragment kept with an address: a `#/` or `#!/` route, else nothing. */
function routeFragment(hash: string): string {
  return hash.startsWith("#/") || hash.startsWith("#!/") ? hash : "";
}

/**
 * The address a link leads to, as pages are kept, when the crawl may follow it: on `origin`, http or https, not a file,
 * not an action. Null otherwise.
 */
export function pageUrl(href: string, base: string, origin: string): string | null {
  const url = followable(href, base, origin);
  return url && url.origin + url.pathname + routeFragment(url.hash);
}

/**
 * The address to open a link at: as {@link pageUrl}, but with its query (less tracking parameters), since some pages
 * show nothing without it. Null when the link isn't followed.
 */
export function openUrl(href: string, base: string, origin: string): string | null {
  const url = followable(href, base, origin);
  if (!url) return null;
  for (const name of [...url.searchParams.keys()]) if (TRACKING.test(name)) url.searchParams.delete(name);
  return url.origin + url.pathname + url.search + routeFragment(url.hash);
}

/** Query parameters that only say where a visitor came from. */
const TRACKING = /^(utm_\w+|fbclid|gclid|dclid|msclkid|mc_cid|mc_eid|_ga|_gl|igshid|si)$/i;

function followable(href: string, base: string, origin: string): URL | null {
  let url: URL;
  try {
    url = new URL(href, base);
  } catch {
    return null;
  }
  if (url.protocol !== "http:" && url.protocol !== "https:") return null;
  if (url.origin !== origin) return null;
  if (url.username || url.password) return null;
  if (FILE.test(url.pathname)) return null;
  if (isAction(url)) return null;
  return url;
}

/** Whether an address looks like it does something (signs out, deletes) rather than show a page. */
export function isAction(url: URL): boolean {
  return ACTION.test(url.pathname) || ACTION_QUERY.test(url.search) || ACTION.test(url.hash);
}

/** The route of a kept address: its path (and fragment route) with ids as `:id`. */
export function routeOf(url: string): string {
  const parsed = new URL(url);
  const fragment = routeFragment(parsed.hash);
  return routePath(parsed.pathname) + (fragment ? `#${routePath(fragment.slice(1))}` : "");
}

/** An address compared without a trailing slash. */
export function sameKey(url: string): string {
  return url.length > 1 && url.endsWith("/") && !url.endsWith("://") ? url.slice(0, -1) : url;
}

function decode(segment: string): string {
  try {
    return decodeURIComponent(segment);
  } catch {
    return segment;
  }
}

/**
 * A rule for one part of a site's addresses: whether what comes after `parent` (a route, like `/c`) is a slug, so the
 * pages under it are one route (`/c/:slug`), or a name, so each is its own route. Set by people in the site map, and
 * learned by {@link RouteLearner}.
 */
export interface RouteRule {
  parent: string;
  group: boolean;
}

/** What a learned or chosen slug is drawn as. */
export const SLUG = ":slug";

/** The fewest different values under one parent before they can be slugs… */
const GROUP_AT = 4;
/** …and how many make them slugs whatever they look like. */
const GROUP_ANY_AT = 12;
/** Concrete parents remembered per value: enough to tell a value that repeats under several. */
const PARENTS_KEPT = 3;

/** Whether a route segment is already a placeholder (`:id`, `:slug`, `@:handle`). */
const isParam = (segment: string) => segment.includes(":");

/**
 * Learns which parts of a site's addresses are slugs from the addresses themselves, as the crawl finds them. Ids are
 * easy to spot alone (`/products/1234`); slugs aren't (`/c/ThinkSchool` could be a section). What gives a slug away is
 * its siblings: many different values in the same place (`/c/ThinkSchool`, `/c/Veritasium`, `/c/Kurzgesagt`…), each
 * under one parent, and mostly looking like names rather than sections (mixed case, several words, digits). A section's
 * pages under a slug (`/c/:slug/videos`, `/c/:slug/about`) repeat under every parent, so they stay names. Nothing
 * directly under the root is learned (`/about`, `/pricing` and `/blog` are siblings too): only `@handles` and people's
 * rules make those slugs.
 */
export class RouteLearner {
  /** Parent route → value → the concrete parents it was seen under. */
  private readonly values = new Map<string, Map<string, Set<string>>>();
  /** Parent route → the concrete parents seen (a few). */
  private readonly parents = new Map<string, Set<string>>();
  private readonly learned = new Set<string>();
  private readonly rules: Map<string, boolean>;
  /** Goes up whenever something is learned, so routes worked out before can be worked out again. */
  version = 0;

  constructor(rules: readonly RouteRule[] = []) {
    this.rules = new Map(rules.map((r) => [r.parent, r.group]));
  }

  /** The parents whose next part was learned to be a slug. */
  get groups(): string[] {
    return [...this.learned].sort();
  }

  /** Takes an address the crawl found into account. */
  observe(url: string): void {
    this.walk(url, true);
  }

  /** The route of an address kept by the crawl: its path with ids, handles and slugs as placeholders. */
  route(url: string): string {
    return this.walk(url, false);
  }

  private walk(url: string, learn: boolean): string {
    const base = routeOf(url);
    const hash = base.indexOf("#");
    const path = hash < 0 ? base : base.slice(0, hash);
    const segments = path.split("/");
    const raw = new URL(url).pathname.split("/");
    for (let i = 1; i < segments.length; i++) {
      if (!segments[i]) continue;
      const parent = i === 1 ? "/" : segments.slice(0, i).join("/");
      const rule = this.rules.get(parent);
      if (rule === false) {
        segments[i] = raw[i] ?? segments[i]!;
        continue;
      }
      if (isParam(segments[i]!)) continue;
      if (rule === true || this.learned.has(parent)) {
        segments[i] = SLUG;
        continue;
      }
      if (learn && parent !== "/" && this.see(parent, segments[i]!, raw.slice(0, i).join("/"))) segments[i] = SLUG;
    }
    return segments.join("/") + (hash < 0 ? "" : base.slice(hash));
  }

  /** Notes `value` under `parent`; whether that made the parent's values slugs. */
  private see(parent: string, value: string, concrete: string): boolean {
    let values = this.values.get(parent);
    if (!values) {
      values = new Map();
      this.values.set(parent, values);
    }
    let parents = values.get(value);
    if (!parents) {
      parents = new Set();
      values.set(value, parents);
    }
    if (parents.size < PARENTS_KEPT) parents.add(concrete);
    let seenUnder = this.parents.get(parent);
    if (!seenUnder) {
      seenUnder = new Set();
      this.parents.set(parent, seenUnder);
    }
    if (seenUnder.size < PARENTS_KEPT) seenUnder.add(concrete);
    // Under a slug (`/c/:slug/…`), one channel's tabs look like slugs until another channel repeats them: wait for two.
    if (isParam(parent) && seenUnder.size < 2) return false;
    if (!slugs(values, isParam(parent))) return false;
    this.learned.add(parent);
    this.values.delete(parent);
    this.parents.delete(parent);
    this.version++;
    return true;
  }
}

/**
 * Whether the values seen in one place are slugs rather than names: few repeat under more than one parent (fewer still
 * under a slug, where repeating is what a section's pages do).
 */
function slugs(values: Map<string, Set<string>>, underSlug: boolean): boolean {
  if (values.size < GROUP_AT) return false;
  let repeated = 0;
  let sluggy = 0;
  for (const [value, parents] of values) {
    if (parents.size > 1) repeated++;
    if (looksLikeSlug(decode(value))) sluggy++;
  }
  if (repeated * (underSlug ? 8 : 4) > values.size) return false;
  return values.size >= GROUP_ANY_AT || sluggy * 2 >= values.size;
}

/** A name like a title or a handle rather than a section: mixed case, three or more words, digits, or long. */
function looksLikeSlug(value: string): boolean {
  if (/\p{Lu}/u.test(value) && /\p{Ll}/u.test(value)) return true;
  if (value.split(/[-_.+ ]+/).filter(Boolean).length >= 3) return true;
  if (/\d/.test(value) && /\p{L}/u.test(value)) return true;
  return value.length >= 24;
}

/**
 * The folder a crawl keeps to: a site hosted by Pinmeld lives at `/sites/{slug}/` on Pinmeld's own host, and the rest of
 * that host is Pinmeld, not the site. Null for any other site.
 */
export function hostedScope(startUrl: string, serverUrl: string | null): string | null {
  if (!serverUrl) return null;
  let end = serverUrl.length;
  while (end > 0 && serverUrl[end - 1] === "/") end--;
  const server = serverUrl.slice(0, end);
  const match = startUrl.startsWith(`${server}/sites/`)
    ? /^\/sites\/([^/?#]+)\//.exec(startUrl.slice(server.length))
    : null;
  return match ? `${server}/sites/${match[1]}/` : null;
}

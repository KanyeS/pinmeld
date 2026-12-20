/**
 * robots.txt, as a site map's crawl reads it: the rules for its own name ("PinmeldSiteMap") if there are any, else
 * those for every crawler ("*"). The longest matching rule wins, and Allow wins a tie, as in RFC 9309; `*` matches any
 * run of characters and a final `$` the end of the path. Pure, and tested in test/sitemap.test.ts.
 */

export const CRAWLER_NAME = "PinmeldSiteMap";

interface Rule {
  allow: boolean;
  pattern: string;
}

export interface Robots {
  /** Whether the crawl may visit `pathAndQuery` (like `/docs/1?x=2`). */
  allows(pathAndQuery: string): boolean;
  /** The sitemaps it names. */
  sitemaps: string[];
}

export function parseRobots(text: string): Robots {
  const groups: { agents: string[]; rules: Rule[] }[] = [];
  const sitemaps: string[] = [];
  let current: { agents: string[]; rules: Rule[] } | null = null;
  let lastWasAgent = false;
  for (const raw of text.split(/\r?\n/)) {
    const hash = raw.indexOf("#");
    const line = (hash < 0 ? raw : raw.slice(0, hash)).trim();
    const colon = line.indexOf(":");
    if (colon < 0) continue;
    const key = line.slice(0, colon).trim().toLowerCase();
    const value = line.slice(colon + 1).trim();
    if (key === "user-agent") {
      if (!current || !lastWasAgent) {
        current = { agents: [], rules: [] };
        groups.push(current);
      }
      current.agents.push(value.toLowerCase());
      lastWasAgent = true;
      continue;
    }
    lastWasAgent = false;
    if (key === "sitemap") {
      if (value) sitemaps.push(value);
    } else if ((key === "allow" || key === "disallow") && current) {
      // An empty Disallow allows everything: no rule.
      if (value) current.rules.push({ allow: key === "allow", pattern: value });
    }
  }

  const mine = groups.filter((g) => g.agents.includes(CRAWLER_NAME.toLowerCase()));
  const rules = (mine.length > 0 ? mine : groups.filter((g) => g.agents.includes("*"))).flatMap((g) => g.rules);
  return {
    sitemaps,
    allows(path) {
      let best: Rule | null = null;
      for (const rule of rules) {
        if (!matches(rule.pattern, path)) continue;
        if (
          !best ||
          rule.pattern.length > best.pattern.length ||
          (rule.pattern.length === best.pattern.length && rule.allow)
        ) {
          best = rule;
        }
      }
      return best?.allow ?? true;
    },
  };
}

/**
 * Whether a rule matches a path. Not a regex: the rules come from the site, and a few `*` in one can keep a regex busy
 * for minutes. Taking the first place each part fits is enough, as a later one never leaves more room for the next.
 */
function matches(pattern: string, path: string): boolean {
  const anchored = pattern.endsWith("$");
  const parts = (anchored ? pattern.slice(0, -1) : pattern).split("*");
  const first = parts.shift() ?? "";
  if (!path.startsWith(first)) return false;
  let at = first.length;
  const last = anchored ? parts.pop() : undefined;
  for (const part of parts) {
    const found = path.indexOf(part, at);
    if (found < 0) return false;
    at = found + part.length;
  }
  if (!anchored) return true;
  // The part before `$` has to be the path's end; without a `*`, the first part is all of it.
  return last === undefined ? at === path.length : path.length - last.length >= at && path.endsWith(last);
}

/** The page addresses in a sitemap.xml, and the other sitemaps it lists when it's a sitemap index. */
export function parseSitemap(xml: string): { pages: string[]; sitemaps: string[] } {
  // Found with indexOf rather than one regex, which backtracks badly on a sitemap of `<loc>` and spaces.
  const locs = (block: string) => {
    const found: string[] = [];
    const lower = block.toLowerCase();
    let at = 0;
    for (;;) {
      const open = lower.indexOf("<loc>", at);
      if (open < 0) break;
      const close = lower.indexOf("</loc>", open + 5);
      if (close < 0) break;
      at = close + 6;
      let value = block.slice(open + 5, close).trim();
      if (value.startsWith("<![CDATA[")) value = value.slice(9);
      if (value.endsWith("]]>")) value = value.slice(0, -3);
      value = value.trim();
      if (value && !/[<\]\s]/.test(value)) found.push(value.replace(/&amp;/g, "&"));
    }
    return found;
  };
  if (/<sitemapindex[\s>]/i.test(xml)) return { pages: [], sitemaps: locs(xml) };
  return { pages: locs(xml), sitemaps: [] };
}

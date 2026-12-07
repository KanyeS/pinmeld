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
    const line = raw.replace(/#.*$/, "").trim();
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

function matches(pattern: string, path: string): boolean {
  const anchored = pattern.endsWith("$");
  const body = anchored ? pattern.slice(0, -1) : pattern;
  const regex = body
    .split("*")
    .map((part) => part.replace(/[.+?^${}()|[\]\\]/g, "\\$&"))
    .join(".*");
  return new RegExp(`^${regex}${anchored ? "$" : ""}`).test(path);
}

/** The page addresses in a sitemap.xml, and the other sitemaps it lists when it's a sitemap index. */
export function parseSitemap(xml: string): { pages: string[]; sitemaps: string[] } {
  const locs = (block: string) =>
    [...block.matchAll(/<loc>\s*(?:<!\[CDATA\[)?\s*([^<\]\s]+)\s*(?:\]\]>)?\s*<\/loc>/gi)].map((m) =>
      (m[1] ?? "").replace(/&amp;/g, "&"),
    );
  if (/<sitemapindex[\s>]/i.test(xml)) return { pages: [], sitemaps: locs(xml) };
  return { pages: locs(xml), sitemaps: [] };
}

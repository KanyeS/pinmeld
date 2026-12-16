import type { SiteMapRunDetailResponse } from "@pinmeld/api";
import { describe, expect, it } from "vitest";
import { csvCell, findingsCsv, mermaid, pagesCsv, sitemapXml } from "../src/sitemaps/siteMapExport";
import { buildRoutes } from "../src/sitemaps/siteMapModel";

const SITE = "https://shop.example.com";
const p = (path: string, route: string, depth: number, extra: object = {}) => ({
  url: SITE + path,
  route,
  finalUrl: null,
  status: 200,
  title: `Page ${path}`,
  depth,
  error: null,
  links: [] as { url: string; route: string; text: string }[],
  clickables: [],
  ...extra,
});
const home = p("/", "/", 0);
home.links = [{ url: `${SITE}/a?x=1&y=2`, route: "/a", text: "A" }];
const detail = {
  run: { startUrl: `${SITE}/`, startedAt: "2026-12-16T10:00:00Z", finishedAt: "2026-12-16T10:05:00Z" },
  pages: [
    home,
    p("/a?x=1&y=2", "/a", 1),
    p("/broken", "/broken", 1, { status: 500 }),
    p("/away", "/away", 1, { finalUrl: "https://elsewhere.example.net/" }),
  ],
  findings: [
    {
      kind: "broken",
      severity: "error",
      title: "=HYPERLINK(1)",
      detail: 'Says "no"',
      url: null,
      pages: [`${SITE}/broken`],
    },
  ],
} as unknown as SiteMapRunDetailResponse;

describe("exporting a site map", () => {
  it("lists only pages that loaded on the site in sitemap.xml, escaped", () => {
    const x = sitemapXml(detail);
    expect(x).toContain(`<loc>${SITE}/</loc>`);
    expect(x).toContain("/a?x=1&amp;y=2");
    expect(x).not.toContain("/broken");
    expect(x).not.toContain("elsewhere");
    expect(x).toContain("<lastmod>2026-12-16</lastmod>");
  });

  it("writes CSV that spreadsheets read safely", () => {
    expect(csvCell('a,"b"')).toBe('"a,""b"""');
    expect(csvCell("=1+1")).toBe("'=1+1");
    expect(pagesCsv(detail).split("\r\n")[0]).toMatch(/^url,route,title,clicks,status/);
    expect(findingsCsv(detail)).toContain(`'=HYPERLINK(1)`);
    expect(findingsCsv(detail)).toContain('"Says ""no"""');
  });

  it("draws the shortest paths as a Mermaid flowchart", () => {
    const m = mermaid(buildRoutes(detail));
    expect(m.startsWith("flowchart LR")).toBe(true);
    expect(m).toMatch(/r\d+ --> r\d+/);
  });
});

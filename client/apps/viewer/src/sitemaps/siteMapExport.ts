import type { SiteMapRunDetailResponse } from "@pinmeld/api";
import { layoutRoutes, routeEdges } from "./siteMapLayout";
import { countIssues, type Route } from "./siteMapModel";

export type SiteMapExportFormat = "sitemap-xml" | "pages-csv" | "findings-csv" | "json" | "mermaid";

export const SITE_MAP_EXPORTS: { format: SiteMapExportFormat; label: string; hint: string }[] = [
  { format: "sitemap-xml", label: "sitemap.xml", hint: "The pages that loaded, for search engines" },
  { format: "pages-csv", label: "Pages (CSV)", hint: "Every page with its route, clicks, status and problems" },
  { format: "findings-csv", label: "Problems (CSV)", hint: "The report's findings and the pages they're on" },
  { format: "mermaid", label: "Diagram (Mermaid)", hint: "The routes and their shortest paths, to paste into a doc" },
  { format: "json", label: "Everything (JSON)", hint: "The run as Pinmeld stores it" },
];

const xml = (s: string) =>
  s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&apos;");

/** A CSV cell: quoted when it needs to be, and never starting like a formula a spreadsheet would run. */
export function csvCell(value: string | number | null | undefined): string {
  let s = value === null || value === undefined ? "" : String(value);
  if (/^[=+\-@\t\r]/.test(s)) s = `'${s}`;
  return /[",\n\r]/.test(s) ? `"${s.replace(/"/g, '""')}"` : s;
}

const csv = (rows: (string | number | null | undefined)[][]) =>
  `${rows.map((r) => r.map(csvCell).join(",")).join("\r\n")}\r\n`;

/** The pages of the run that loaded on the site itself (not broken, not sent elsewhere), as a sitemap.xml. */
export function sitemapXml(detail: SiteMapRunDetailResponse): string {
  const origin = new URL(detail.run.startUrl).origin;
  const seen = new Set<string>();
  const urls = detail.pages
    .filter((p) => !p.error && (p.status ?? 200) < 400)
    .map((p) => p.finalUrl ?? p.url)
    .filter((u) => (u === origin || u.startsWith(`${origin}/`)) && !seen.has(u) && seen.add(u));
  const lastmod = (detail.run.finishedAt ?? detail.run.startedAt).slice(0, 10);
  return [
    '<?xml version="1.0" encoding="UTF-8"?>',
    '<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">',
    ...urls.map((u) => `  <url><loc>${xml(u)}</loc><lastmod>${lastmod}</lastmod></url>`),
    "</urlset>",
    "",
  ].join("\n");
}

export function pagesCsv(detail: SiteMapRunDetailResponse): string {
  return csv([
    ["url", "route", "title", "clicks", "status", "error", "final_url", "errors", "warnings", "load_ms", "links"],
    ...detail.pages.map((p) => {
      const c = countIssues(p);
      return [
        p.url,
        p.route,
        p.title,
        p.depth,
        p.status,
        p.error,
        p.finalUrl,
        c.error,
        c.warning,
        typeof p.timing?.load === "number" ? Math.round(p.timing.load) : null,
        p.links.length,
      ];
    }),
  ]);
}

export function findingsCsv(detail: SiteMapRunDetailResponse): string {
  return csv([
    ["severity", "kind", "title", "detail", "rule", "url", "pages"],
    ...detail.findings.map((f) => [f.severity, f.kind, f.title, f.detail, f.rule, f.url, f.pages.join(" ")]),
  ]);
}

/** The routes as a Mermaid flowchart along their shortest paths, which a Pinmeld doc draws. */
export function mermaid(routes: Map<string, Route>): string {
  const ids = new Map([...routes.keys()].map((r, i) => [r, `r${i}`]));
  const label = (s: string) => s.replace(/"/g, "#quot;");
  const lines = ["flowchart LR"];
  for (const r of routes.values()) lines.push(`  ${ids.get(r.route)}["${label(r.route)}"]`);
  for (const e of routeEdges(routes, layoutRoutes(routes), false))
    lines.push(`  ${ids.get(e.source)} --> ${ids.get(e.target)}`);
  return `${lines.join("\n")}\n`;
}

/** The file for a format: its text, type and name. */
export function siteMapFile(
  format: SiteMapExportFormat,
  detail: SiteMapRunDetailResponse,
  routes: Map<string, Route>,
  title: string,
): { text: string; type: string; name: string } {
  const base = (title.trim() || "site-map").replace(/[\\/:*?"<>|]+/g, "-");
  const day = detail.run.startedAt.slice(0, 10);
  switch (format) {
    case "sitemap-xml":
      return { text: sitemapXml(detail), type: "application/xml", name: "sitemap.xml" };
    case "pages-csv":
      return { text: pagesCsv(detail), type: "text/csv", name: `${base} pages ${day}.csv` };
    case "findings-csv":
      return { text: findingsCsv(detail), type: "text/csv", name: `${base} problems ${day}.csv` };
    case "mermaid":
      return { text: mermaid(routes), type: "text/plain", name: `${base} ${day}.mmd` };
    case "json":
      return { text: JSON.stringify(detail, null, 2), type: "application/json", name: `${base} ${day}.json` };
  }
}

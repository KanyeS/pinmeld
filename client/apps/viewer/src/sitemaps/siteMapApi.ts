import type { AddSiteMapChecksRequest, SetSiteMapServerRequest, SiteMapRouteRule } from "@pinmeld/api";
import { queryOptions } from "@tanstack/react-query";
import { api } from "@/lib/api";

const map = (docId: string) => ({ params: { path: { docId } } });

export const siteMapApi = {
  get: (docId: string) => api.get("/api/docs/{docId}/sitemap", map(docId)),
  run: (docId: string, runId: string) =>
    api.get("/api/docs/{docId}/sitemap/runs/{runId}", { params: { path: { docId, runId } } }),
  /** One page in full: its skeleton and every element axe-core reported. */
  page: (docId: string, runId: string, url: string) =>
    api.get("/api/docs/{docId}/sitemap/runs/{runId}/page", { params: { path: { docId, runId }, query: { url } } }),
  /** People's rules for which parts of the site's addresses are slugs: all of them, replacing those before. */
  setRouteRules: (docId: string, rules: SiteMapRouteRule[]) =>
    api.put("/api/docs/{docId}/sitemap/route-rules", { ...map(docId), body: { rules } }),
  /** How the map runs on Pinmeld's server (Commenter and above). */
  server: (docId: string) => api.get("/api/docs/{docId}/sitemap/server", map(docId)),
  setServer: (docId: string, body: SetSiteMapServerRequest) =>
    api.put("/api/docs/{docId}/sitemap/server", { ...map(docId), body }),
  runOnServer: (docId: string, maxPages: number) =>
    api.post("/api/docs/{docId}/sitemap/server-runs", { ...map(docId), body: { maxPages } }),
  stop: (docId: string, runId: string) =>
    api.post("/api/docs/{docId}/sitemap/runs/{runId}/stop", { params: { path: { docId, runId } } }),
  audits: (docId: string) => api.get("/api/docs/{docId}/sitemap/audits", map(docId)),
  search: (docId: string, url: string) =>
    api.get("/api/docs/{docId}/sitemap/search", { params: { path: { docId }, query: { url } } }),
  audit: (docId: string, url: string, strategy: "mobile" | "desktop") =>
    api.post("/api/docs/{docId}/sitemap/audits", { ...map(docId), body: { url, strategy } }),
  /** The map's checklists, with the ticks for a run. */
  checks: (docId: string, runId: string | null) =>
    api.get("/api/docs/{docId}/sitemap/checks", { params: { path: { docId }, query: { runId: runId ?? undefined } } }),
  addChecks: (docId: string, body: AddSiteMapChecksRequest) =>
    api.post("/api/docs/{docId}/sitemap/checks", { ...map(docId), body }),
  updateCheck: (docId: string, checkId: string, text: string) =>
    api.patch("/api/docs/{docId}/sitemap/checks/{checkId}", { params: { path: { docId, checkId } }, body: { text } }),
  deleteCheck: (docId: string, checkId: string) =>
    api.delete("/api/docs/{docId}/sitemap/checks/{checkId}", { params: { path: { docId, checkId } } }),
  setCheckDone: (docId: string, checkId: string, done: boolean, runId: string | null) =>
    api.put("/api/docs/{docId}/sitemap/checks/{checkId}/done", {
      params: { path: { docId, checkId } },
      body: { done, runId },
    }),
  /** Full-page screenshots of the map's pages, for its next runs. */
  setScreenshots: (docId: string, takeScreenshots: boolean, hide?: string[]) =>
    api.put("/api/docs/{docId}/sitemap/screenshots", { ...map(docId), body: { takeScreenshots, hide: hide ?? null } }),
  /** The site's pop-up buttons the map's runs click before reading each page. */
  setDismiss: (docId: string, selectors: string[]) =>
    api.put("/api/docs/{docId}/sitemap/dismiss", { ...map(docId), body: { selectors } }),
  setCheckSettings: (docId: string, resetEachRun: boolean) =>
    api.put("/api/docs/{docId}/sitemap/check-settings", { ...map(docId), body: { resetEachRun } }),
};

/** While a run is still going, its pages arrive every few seconds: look again this often. */
const RUNNING_REFRESH_MS = 5_000;

export const siteMapQueries = {
  map: (docId: string) =>
    queryOptions({
      queryKey: ["sitemaps", docId],
      queryFn: () => siteMapApi.get(docId),
      refetchInterval: (q) =>
        q.state.data?.runs.some((r) => r.status === "running" || r.status === "queued") ? RUNNING_REFRESH_MS : false,
    }),
  run: (docId: string, runId: string) =>
    queryOptions({
      queryKey: ["sitemaps", docId, "runs", runId],
      queryFn: () => siteMapApi.run(docId, runId),
      refetchInterval: (q) =>
        q.state.data?.run.status === "running" || q.state.data?.run.status === "queued" ? RUNNING_REFRESH_MS : false,
    }),
  page: (docId: string, runId: string, url: string) =>
    queryOptions({
      queryKey: ["sitemaps", docId, "runs", runId, "page", url],
      queryFn: () => siteMapApi.page(docId, runId, url),
      staleTime: Number.POSITIVE_INFINITY,
    }),
  audits: (docId: string) =>
    queryOptions({ queryKey: ["sitemaps", docId, "audits"], queryFn: () => siteMapApi.audits(docId) }),
  /** A page's Google search numbers; 404 (an error here) when no Search Console property covers the site. */
  search: (docId: string, url: string) =>
    queryOptions({
      queryKey: ["sitemaps", docId, "search", url],
      queryFn: () => siteMapApi.search(docId, url),
      staleTime: 15 * 60_000,
      retry: false,
    }),
  server: (docId: string) =>
    queryOptions({ queryKey: ["sitemaps", docId, "server"], queryFn: () => siteMapApi.server(docId) }),
  /** Under ["sitemaps", docId, "checks"]: invalidate that after changing a checklist. */
  checks: (docId: string, runId: string | null) =>
    queryOptions({
      queryKey: ["sitemaps", docId, "checks", runId],
      queryFn: () => siteMapApi.checks(docId, runId),
    }),
};

import { ApiError, api, putBytes } from "../api";
import type { Request, ResponseMap, SiteMapSpace } from "../messages";

/**
 * The site map page's requests to Pinmeld, made by the background worker: it holds the sign-in, and refreshing it from
 * two places at once could sign the person out.
 */

type SiteMapRequest = Extract<Request, { type: `siteMap.${string}` }>;

export function isSiteMapRequest(request: Request): request is SiteMapRequest {
  return request.type.startsWith("siteMap.");
}

export async function handleSiteMap(request: SiteMapRequest): Promise<ResponseMap[SiteMapRequest["type"]]> {
  switch (request.type) {
    case "siteMap.find":
      return api.get("/api/sitemaps", { params: { query: { origin: request.origin } } });
    case "siteMap.spaces":
      return spaces();
    case "siteMap.create":
      return createMap(request.orgId, request.projectId, request.title);
    case "siteMap.start": {
      if (request.screenshots !== undefined)
        await api.put("/api/docs/{docId}/sitemap/screenshots", {
          params: { path: { docId: request.docId } },
          body: { takeScreenshots: request.screenshots },
        });
      const run = await api.post("/api/docs/{docId}/sitemap/runs", {
        params: { path: { docId: request.docId } },
        body: { startUrl: request.startUrl, maxPages: request.maxPages },
      });
      const map = await api.get("/api/docs/{docId}/sitemap", { params: { path: { docId: request.docId } } });
      return { run, rules: map.routeRules, hide: map.screenshotHide ?? [], dismiss: map.dismissSelectors ?? [] };
    }
    case "siteMap.pages":
      return api.post("/api/docs/{docId}/sitemap/runs/{runId}/pages", {
        params: { path: { docId: request.docId, runId: request.runId } },
        body: { pages: request.pages, groups: request.groups },
      });
    case "siteMap.finish":
      return api.post("/api/docs/{docId}/sitemap/runs/{runId}/finish", {
        params: { path: { docId: request.docId, runId: request.runId } },
        body: request.finish,
      });
    case "siteMap.screenshot": {
      const query = new URLSearchParams({
        url: request.url,
        width: String(request.width),
        height: String(request.height),
      });
      const image = await (await fetch(request.image)).blob();
      await putBytes(`/api/docs/${request.docId}/sitemap/runs/${request.runId}/screenshot?${query}`, image);
      return null;
    }
  }
}

/** The spaces the person can make docs in, in every organisation where site maps are possible. */
async function spaces(): Promise<SiteMapSpace[]> {
  const me = await api.get("/api/me");
  const lists = await Promise.all(
    me.organizations.map(async (org) => {
      const tree = await api.get("/api/orgs/{orgId}/docs", { params: { path: { orgId: org.id } } });
      return (tree.spaces ?? [])
        .filter((s) => s.canEdit)
        .map((s) => ({ orgId: org.id, orgName: org.name, projectId: s.projectId, name: s.name }));
    }),
  );
  return lists.flat();
}

/**
 * A new site map titled `title`, or "title 2", "title 3"… when a doc there already has the name (often a map of the
 * same site made before, whose first run never started, so it isn't found by its site).
 */
async function createMap(orgId: string, projectId: string | null, title: string): Promise<string> {
  for (let n = 1; ; n++) {
    try {
      const doc = await api.post("/api/orgs/{orgId}/docs", {
        params: { path: { orgId } },
        body: { title: n === 1 ? title : `${title} ${n}`, kind: "sitemap", projectId, folder: "" },
      });
      return doc.id;
    } catch (e) {
      if (n >= 20 || !(e instanceof ApiError && e.status === 409)) throw e;
    }
  }
}

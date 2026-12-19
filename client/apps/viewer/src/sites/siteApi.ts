import type {
  HostedSiteSummaryResponse,
  SiteFindingResponse,
  SiteResponse,
  SiteUploadResponse,
  SiteVersionResponse,
} from "@pinmeld/api";
import { asNumber, asObject, asString, isString, readJson } from "@pinmeld/json";
import { queryOptions } from "@tanstack/react-query";
import { api } from "@/lib/api";

export type Site = SiteResponse;
export type SiteVersion = SiteVersionResponse;
export type SiteFinding = SiteFindingResponse;
export type SiteSummary = HostedSiteSummaryResponse;

/** The longest description the server takes. */
export const MAX_SITE_DESCRIPTION = 2000;

/** The largest zip the server takes (it checks too). */
export const MAX_SITE_ZIP_BYTES = 100 * 1024 * 1024;

const site = (docId: string) => ({ params: { path: { docId } } });

export const siteApi = {
  get: (docId: string) => api.get("/api/docs/{docId}/site", site(docId)),
  makeLive: (docId: string, number: number) =>
    api.post("/api/docs/{docId}/site/versions/{number}/live", { params: { path: { docId, number } } }),
  setDescription: (docId: string, description: string) =>
    api.put("/api/docs/{docId}/site/description", { ...site(docId), body: { description } }),
  /** Every hosted site the signed-in person can see, in every organisation. */
  list: () => api.get("/api/sites"),
};

export const siteQueries = {
  site: (docId: string) => queryOptions({ queryKey: ["sites", docId], queryFn: () => siteApi.get(docId) }),
  list: () => queryOptions({ queryKey: ["sites", "list"], queryFn: () => siteApi.list() }),
};

/** Thrown when the checks refuse an upload: what they found, to show. */
export class SiteRefusedError extends Error {
  constructor(readonly findings: SiteFinding[]) {
    super(findings[0]?.title ?? "The upload was refused.");
  }
}

/** Whether an answer is an upload's outcome, rather than a problem or a proxy's error page. */
function isUpload(value: unknown): value is SiteUploadResponse {
  const { version, findings } = asObject(value);
  return (
    (version === null || asNumber(asObject(version).number) !== undefined) &&
    Array.isArray(findings) &&
    findings.every((f) => isString(asObject(f).title) && isString(asObject(f).severity))
  );
}

/**
 * Uploads a new version: the zip as the body. Resolves with the version and what the checks found (it may have been
 * blocked from going live); throws SiteRefusedError when nothing was stored.
 */
export async function uploadSite(docId: string, zip: File): Promise<SiteUploadResponse> {
  if (zip.size > MAX_SITE_ZIP_BYTES) throw new Error("Sites can be at most 100 MB zipped.");
  const response = await fetch(`/api/docs/${docId}/site`, {
    method: "POST",
    credentials: "same-origin",
    headers: { "Content-Type": "application/zip", "X-Pinmeld-Csrf": "1" },
    body: zip,
  });
  const body = await readJson(response);
  const upload = isUpload(body) ? body : null;
  if (response.status === 422 && upload) throw new SiteRefusedError(upload.findings);
  if (!response.ok || !upload?.version) {
    const problem = asObject(body);
    throw new Error(asString(problem.detail) ?? asString(problem.title) ?? `Upload failed (${response.status}).`);
  }
  return upload;
}

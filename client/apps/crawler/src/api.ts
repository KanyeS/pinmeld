import type { CrawlerJobResponse, FinishSiteMapRunRequest } from "@pinmeld/api";
import { asNumber, asObject, isString, readJson } from "@pinmeld/json";
import type { PageReport, PageShot } from "@pinmeld/sitemap";

export type CrawlerJob = CrawlerJobResponse;
export type FinishRequest = FinishSiteMapRunRequest;

/** Pinmeld didn't accept a request; `status` is its answer's. */
export class PinmeldError extends Error {
  constructor(
    message: string,
    readonly status: number,
  ) {
    super(message);
  }
}

/** Whether an answer has what a crawl can't do without (the rest is as the API types say). */
function isJob(value: unknown): value is CrawlerJob {
  const job = asObject(value);
  return (
    isString(job.runId) &&
    isString(job.docId) &&
    isString(job.startUrl) &&
    asNumber(job.maxPages) !== undefined &&
    Array.isArray(job.rules) &&
    Array.isArray(job.cookies)
  );
}

/** The Pinmeld server's crawler API: take a run, send its pages, finish it. Authenticated by the crawler key alone. */
export class PinmeldApi {
  constructor(
    private readonly baseUrl: string,
    private readonly key: string,
  ) {}

  /** The next queued run, or null when there's none. */
  async claim(): Promise<CrawlerJob | null> {
    const response = await this.post("/api/crawler/claim", {});
    if (response.status === 204) return null;
    const job = await readJson(response);
    if (!isJob(job)) throw new PinmeldError("Pinmeld's answer isn't a run to crawl", response.status);
    return job;
  }

  /** Sends a batch of pages; whether to stop (someone asked, or the run was ended elsewhere). */
  async pages(runId: string, pages: PageReport[], groups: string[]): Promise<boolean> {
    const response = await this.post(`/api/crawler/runs/${runId}/pages`, { pages, groups });
    return asObject(await readJson(response)).stop === true;
  }

  /** Sends a page's full-page screenshot, after the page. */
  async screenshot(runId: string, url: string, shot: PageShot): Promise<void> {
    const query = new URLSearchParams({ url, width: String(shot.width), height: String(shot.height) });
    const path = `/api/crawler/runs/${runId}/screenshot?${query}`;
    const response = await fetch(new URL(path, this.baseUrl), {
      method: "PUT",
      headers: { "content-type": shot.image.type, "x-pinmeld-crawler-key": this.key, "x-pinmeld-csrf": "1" },
      body: shot.image,
      signal: AbortSignal.timeout(60_000),
    });
    if (!response.ok) throw new PinmeldError(`Pinmeld answered ${response.status} to ${path}`, response.status);
  }

  async finish(runId: string, finish: FinishRequest): Promise<void> {
    await this.post(`/api/crawler/runs/${runId}/finish`, finish);
  }

  private async post(path: string, body: unknown): Promise<Response> {
    const response = await fetch(new URL(path, this.baseUrl), {
      method: "POST",
      headers: { "content-type": "application/json", "x-pinmeld-crawler-key": this.key, "x-pinmeld-csrf": "1" },
      body: JSON.stringify(body),
      signal: AbortSignal.timeout(60_000),
    });
    if (!response.ok) {
      const detail = await response.text().catch(() => "");
      throw new PinmeldError(
        `Pinmeld answered ${response.status} to ${path}${detail ? `: ${detail.slice(0, 300)}` : ""}`,
        response.status,
      );
    }
    return response;
  }
}

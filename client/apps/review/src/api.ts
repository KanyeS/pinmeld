import { asList, asObject, isString, problemText, readJson } from "@pinmeld/json";
import type { Auth } from "./auth";

/**
 * Pinmeld's API as the signed-in person. A 401 renews the token once (refresh, or sign in again) and retries.
 * Unit-tested: test/api.test.ts.
 */

export interface LiveProject {
  id: string;
  name: string;
  organizationId: string;
  organizationName: string;
  myRole: string;
  canComment: boolean;
}

function isProject(value: unknown): value is LiveProject {
  const p = asObject(value);
  return (
    [p.id, p.name, p.organizationId, p.organizationName, p.myRole].every(isString) && typeof p.canComment === "boolean"
  );
}

export class Api {
  readonly #auth: Auth;
  readonly #fetch: typeof fetch;

  constructor(auth: Auth, fetchImpl: typeof fetch = fetch) {
    this.#auth = auth;
    this.#fetch = fetchImpl;
  }

  get serverUrl(): string {
    return this.#auth.serverUrl;
  }

  /** The answer's JSON, for the caller to check (visibleProjects, or asObject and friends); undefined when it has none. */
  async json(method: string, path: string, body?: unknown): Promise<unknown> {
    const response = await this.#send(path, {
      method,
      headers: body === undefined ? {} : { "Content-Type": "application/json" },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    return readJson(response);
  }

  /** Uploads a file's bytes (a screenshot or video). */
  async put(path: string, bytes: Uint8Array, contentType: string): Promise<void> {
    await this.#send(path, { method: "PUT", headers: { "Content-Type": contentType }, body: new Uint8Array(bytes) });
  }

  /** Sends a file's bytes and returns the answer (a doc's video). */
  async post(path: string, bytes: Uint8Array, contentType: string): Promise<unknown> {
    const body = new Uint8Array(bytes);
    return readJson(await this.#send(path, { method: "POST", headers: { "Content-Type": contentType }, body }));
  }

  /** A file's bytes (a doc's video). */
  async bytes(path: string): Promise<Uint8Array> {
    return new Uint8Array(await (await this.#send(path, { method: "GET" })).arrayBuffer());
  }

  async #send(path: string, init: RequestInit): Promise<Response> {
    const url = new URL(path, this.#auth.serverUrl);
    const attempt = (token: string) =>
      this.#fetch(url, { ...init, headers: { ...init.headers, Authorization: `Bearer ${token}` } });
    let response = await attempt(await this.#auth.accessToken());
    if (response.status === 401) response = await attempt(await this.#auth.renew());
    if (!response.ok) throw new Error(`${init.method} ${path}: ${await problem(response)}`);
    return response;
  }
}

/** The server's problem title or message, else the status. */
async function problem(response: Response): Promise<string> {
  const detail = await problemText(response);
  return detail ? `${response.status} ${detail}` : `${response.status} ${response.statusText}`;
}

/** The projects the person can see. */
export async function visibleProjects(api: Pick<Api, "json">): Promise<LiveProject[]> {
  return asList(await api.json("GET", "/api/live/projects"), isProject);
}

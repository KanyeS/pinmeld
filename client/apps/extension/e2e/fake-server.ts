import { createServer, type Server } from "node:http";
import type { AddressInfo } from "node:net";

/** A fake Pinmeld server: just the requests the extension makes on pages and in the popup, all answered as one user. */

const FEATURES = { docs: true, liveCursors: true, mcp: true, bugContext: true, issueTrackers: true, sharing: true };
const PROJECT = {
  id: "p1",
  name: "Website",
  organizationId: "o1",
  organizationName: "Acme",
  myRole: "Commenter",
  canComment: true,
};
const ME = {
  id: "u1",
  email: "e2e@pinmeld.test",
  displayName: "E2E",
  fullName: "E2E Tester",
  preferredName: null,
  avatarUrl: null,
  isSystemAdmin: false,
  emailNotifications: false,
  organizations: [{ id: "o1", name: "Acme", role: "Commenter" }],
  features: FEATURES,
};

export class FakeServer {
  /** The sites the server says have comments; the launcher shows by itself only on these. */
  originsWithComments: string[] = [];
  /** Number of upcoming origin lookups to fail, for testing transient request failures. */
  failLiveOrigins = 0;
  /** Answers requests before the built-in answers do (undefined: not handled), with the request's JSON body. */
  handle: ((method: string, pathname: string, body: unknown) => unknown) | null = null;
  #server: Server | null = null;

  get url(): string {
    return `http://localhost:${(this.#server!.address() as AddressInfo).port}`;
  }

  start(): Promise<void> {
    this.#server = createServer((req, res) => {
      const chunks: Buffer[] = [];
      req.on("data", (chunk: Buffer) => chunks.push(chunk));
      req.on("end", () => {
        const pathname = new URL(req.url ?? "/", "http://localhost").pathname;
        const text = Buffer.concat(chunks).toString("utf8");
        const sent = text ? (JSON.parse(text) as unknown) : null;
        if (pathname === "/api/live/origins" && this.failLiveOrigins > 0) {
          this.failLiveOrigins--;
          res.writeHead(503, { "Content-Type": "application/json" });
          res.end(JSON.stringify({ error: "Try again." }));
          return;
        }
        const body = this.handle?.(req.method ?? "GET", pathname, sent) ?? this.#answer(pathname);
        res.writeHead(body === undefined ? 404 : 200, { "Content-Type": "application/json" });
        res.end(body === undefined ? "{}" : JSON.stringify(body));
      });
    });
    return new Promise((resolve) => this.#server!.listen(0, "127.0.0.1", () => resolve()));
  }

  stop(): void {
    this.#server?.close();
  }

  #answer(pathname: string): unknown {
    switch (pathname) {
      case "/api/me":
        return ME;
      case "/api/features":
        return FEATURES;
      case "/api/live/origins":
        return this.originsWithComments;
      case "/api/live/projects":
        return [PROJECT];
      case "/api/live/pull-requests":
      case "/api/live/annotations":
      case "/api/me/apps":
        return [];
      case "/api/notifications":
        return { unread: 0, items: [] };
      default:
        return undefined;
    }
  }
}

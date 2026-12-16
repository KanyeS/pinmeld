import type {
  FinishSiteMapRunRequest,
  SiteMapPageRequest,
  SiteMapRouteRule,
  SiteMapRunResponse,
  SiteMapSummaryResponse,
} from "@pinmeld/api";
import type { Me } from "./api";
import type { HelperStatus } from "./claude-helper";
import type { Inbox } from "./notifications";
import type { AssistantKind, OpenModel } from "./settings";

/** Messages from the popup to the background worker, and what each one returns. */
export type Request =
  | { type: "state" }
  | { type: "signIn" }
  | { type: "signOut" }
  | { type: "openLive"; tabId: number; view?: "comments" | "activity" }
  | { type: "presenceState"; tabId: number }
  | { type: "setPresence"; tabId: number; on: boolean }
  | { type: "notifications" }
  | { type: "notificationsRead"; ids?: string[] }
  | { type: "connectedApps" }
  | { type: "claudeStatus" }
  | { type: "setClaudeImprove"; on: boolean }
  | { type: "setAssistant"; kind: AssistantKind; openModel?: OpenModel }
  | { type: "setPaused"; on: boolean }
  | { type: "siteMap.find"; origin: string }
  | { type: "siteMap.spaces" }
  | { type: "siteMap.create"; orgId: string; projectId: string | null; title: string }
  /** Starts a run; screenshots, when given, first saves whether the map takes them (the run goes by the map's setting). */
  | { type: "siteMap.start"; docId: string; startUrl: string; maxPages: number; screenshots?: boolean }
  | { type: "siteMap.pages"; docId: string; runId: string; pages: SiteMapPageRequest[]; groups: string[] }
  | { type: "siteMap.finish"; docId: string; runId: string; finish: FinishSiteMapRunRequest }
  /** A page's full-page screenshot, as a data: URL (messages carry text). */
  | {
      type: "siteMap.screenshot";
      docId: string;
      runId: string;
      url: string;
      width: number;
      height: number;
      image: string;
    };

/** Where a site map can be made: an organisation's General space, or one of its products' spaces. */
export interface SiteMapSpace {
  orgId: string;
  orgName: string;
  projectId: string | null;
  name: string;
}

export interface StateResponse {
  serverUrl: string | null;
  signedIn: boolean;
  me: Me | null;
  redirectUri: string;
  /** Paused from the popup: nothing runs on pages until it's resumed. */
  paused: boolean;
}

export type Response<T> = { ok: true; value: T } | { ok: false; error: string; notSignedIn?: boolean };

export interface ResponseMap {
  state: StateResponse;
  signIn: null;
  signOut: null;
  openLive: null;
  presenceState: boolean;
  setPresence: null;
  notifications: Inbox;
  notificationsRead: null;
  /** How many AI assistants (MCP clients) the person has connected; the extension itself isn't one. */
  connectedApps: number;
  /** The AI features: turned on, allowed, and the picked model (through the helper, or the server's) answers. */
  claudeStatus: HelperStatus;
  setClaudeImprove: HelperStatus;
  setAssistant: HelperStatus;
  setPaused: null;
  "siteMap.screenshot": null;
  "siteMap.find": SiteMapSummaryResponse[];
  "siteMap.spaces": SiteMapSpace[];
  /** The new site map's doc id. */
  "siteMap.create": string;
  /** The run, and the map's rules for which parts of the site's addresses are slugs. */
  "siteMap.start": { run: SiteMapRunResponse; rules: SiteMapRouteRule[]; hide: string[]; dismiss: string[] };
  "siteMap.pages": SiteMapRunResponse;
  "siteMap.finish": SiteMapRunResponse;
}

/**
 * The extension's pages that send these requests, also when open in a tab (where the background would otherwise take
 * them for a web page's content script). A content script's sender is always its web page, never one of these.
 */
const OWN_PAGES = ["popup.html", "improve.html", "sitemap.html"];

export function isOwnPage(senderUrl: string | undefined, extensionRoot: string): boolean {
  return OWN_PAGES.some((page) => senderUrl?.startsWith(extensionRoot + page) === true);
}

export async function send<K extends Request["type"]>(request: Extract<Request, { type: K }>): Promise<ResponseMap[K]> {
  const response = (await chrome.runtime.sendMessage(request)) as Response<ResponseMap[K]> | undefined;
  if (!response) throw new Error("Pinmeld didn't answer. Close this and try again.");
  if (!response.ok) throw Object.assign(new Error(response.error), { notSignedIn: response.notSignedIn ?? false });
  return response.value;
}

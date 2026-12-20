import type {
  ActivityItemResponse,
  ActivityResponse,
  DocSummaryResponse,
  FeatureMatchResponse,
  LivePageAnnotationsResponse,
  LiveProjectResponse,
  PullRequestPageResponse,
  SiteMapCheckResponse,
  TrackerChoiceResponse,
  TrackerPlaceResponse,
} from "@pinmeld/api";
import type { AnnotationKind, Rect } from "@pinmeld/overlay";
import type { Features } from "./api";
import type { PageForImprove } from "./claude-helper";
import type { CarriedDraft } from "./recorder-protocol";

/**
 * The data live mode passes between the background, the server and the content script on web pages, and the requests
 * the content script can make (LiveRequest). Shared by both sides; lib/live.ts handles the requests.
 */

export type {
  AnnotationResponse as LiveAnnotation,
  CommentDesignResponse as CommentDesign,
  FigmaDesignResponse as PageDesign,
  FoundIssue,
  IssueCommentResponse as IssueComment,
  IssueResponse as LinkedIssue,
  LivePageAnnotationsResponse as LivePage,
  LiveProjectResponse as LiveProject,
  PersonResponse as PersonLookup,
  PullRequestPageResponse as PullRequestPage,
  ReplyResponse as LiveReply,
  TrackerAccountResponse as TrackerAccount,
  TrackerChoiceResponse as TrackerChoice,
  TrackerPlaceResponse as TrackerPlace,
  TrackerPlacesResponse as TrackerPlaces,
} from "@pinmeld/api";

/** A doc suggested while typing [[ in a comment. */
export type DocLookup = Pick<DocSummaryResponse, "id" | "folder" | "title">;
export type ActivityPage = ActivityResponse;
export type ActivityItem = ActivityItemResponse;

export interface LiveInit {
  projects: LiveProjectResponse[];
  pages: LivePageAnnotationsResponse[];
  /** The project new comments went into last time, if the user can still comment there. */
  lastProjectId: string | null;
  /** The products whose comments this site shows (the user's last pick here); empty for all products. */
  siteProjectIds?: string[];
  /** The product (one they can comment in) and feature whose page addresses match this page, if any. */
  match?: FeatureMatchResponse | null;
  /** The Pinmeld server, for links to docs and comments. */
  serverUrl: string;
  /** Which major features are on for this server. */
  features: Features;
  /** The server's accent colour (#rrggbb), chosen by its administrators; null for the built-in violet. */
  accent?: string | null;
  /** On a pull request's page: the Pinmeld comments linked to it. */
  pullRequest: PullRequestPageResponse | null;
  /** Whether the Improve button shows: the person turned on the local Claude helper and it's installed. */
  claudeImprove?: boolean;
  /** The AI model picked (popup → Settings): its name and where it runs. Missing: Claude Code. */
  assistant?: { name: string; where: string };
  /** Offer to set the helper up, under the comment box: it isn't set up, this browser can use it, and it wasn't hidden. */
  claudeImproveHint?: boolean;
}

/** Messages from the live content script. The background checks each one against the sender's actual origin. */
export type LiveRequest =
  | { type: "live.check"; url: string }
  | { type: "live.open"; url: string }
  | { type: "live.list"; url: string }
  | { type: "live.pullRequest"; url: string }
  | {
      type: "live.create";
      projectId: string;
      url: string;
      kind: AnnotationKind;
      body: string;
      color: string;
      anchor: unknown;
      geometry: unknown;
      viewportWidth: number;
      includeQuery: boolean;
      includeHash: boolean;
      /** The feature picked; left out to let the server pick by the page's address. */
      featureId?: string;
    }
  | { type: "live.features"; projectId: string }
  /** A product in the user's vault, for comments only they see: made (with the vault) the first time. */
  | { type: "live.vault" }
  | { type: "live.update"; id: string; version: number; status?: "Open" | "Resolved"; body?: string }
  | { type: "live.delete"; id: string; version: number }
  | { type: "live.activity"; thisSite: boolean; kind?: ActivityItem["kind"]; before?: string }
  | { type: "live.font" }
  | { type: "live.docs"; orgId: string; q: string }
  | { type: "live.people"; orgId: string; q: string }
  | { type: "live.context"; annotationId: string; context: PageContext }
  | { type: "live.capture"; annotationId: string; area: Rect; viewportWidth: number }
  | { type: "live.captureResult"; annotationId: string }
  | { type: "live.fullPageStart"; annotationId: string; width: number; height: number }
  | { type: "live.fullPageFrame"; annotationId: string; y: number }
  | { type: "live.fullPageEnd"; annotationId: string }
  | { type: "live.fullPageCancel"; annotationId: string }
  | { type: "live.recordStart" }
  | { type: "live.recordInWindow" }
  | { type: "live.recorder" }
  | { type: "live.recorderDraft"; draft: CarriedDraft | null }
  | { type: "live.recorderStop" }
  | { type: "live.recorderClear" }
  | { type: "live.recordingUpload"; annotationId: string; recordingId: string }
  | { type: "live.recordingDiscard"; recordingId: string }
  | { type: "live.screenshot"; annotationId: string }
  /** via: the chat tab drafted it (the background names the model). */
  | { type: "live.reply"; annotationId: string; body: string; via?: boolean }
  | { type: "live.replyDelete"; id: string; version: number }
  | { type: "live.trackers"; projectId: string }
  | {
      type: "live.issue";
      annotationId: string;
      connectionId: string;
      parent?: string | undefined;
      issueType?: string | undefined;
    }
  | { type: "live.issueTypes"; projectId: string; connectionId: string }
  | { type: "live.trackerAccounts" }
  /* Figma designs of the page, to compare it with. */
  | { type: "live.designs"; projectId: string; url: string }
  | { type: "live.designImage"; frameId: string }
  | { type: "live.commentDesign"; annotationId: string; frameId: string; x: number; y: number }
  | { type: "live.trackerPlaces"; kind: TrackerChoiceResponse["kind"]; q: string; site?: string | undefined }
  | {
      type: "live.issuePersonal";
      annotationId: string;
      kind: TrackerChoiceResponse["kind"];
      place: TrackerPlaceResponse;
    }
  | { type: "live.issueSearch"; projectId: string; connectionId: string; q: string; pullRequests?: boolean }
  | {
      type: "live.issueLink";
      annotationId: string;
      connectionId: string;
      reference: string;
      addComment: boolean;
      pullRequest?: boolean;
    }
  | { type: "live.share"; projectId: string; url: string }
  | { type: "live.matchSize"; width: number; height?: number; left?: number; top?: number }
  | { type: "live.restoreSize" }
  | { type: "live.getZoom" }
  | { type: "live.setZoom"; zoom: number }
  | { type: "live.sizeSaved" }
  | { type: "live.inbox" }
  | { type: "live.inboxRead"; ids?: string[] }
  | { type: "live.improve"; url: string; text: string; page?: PageForImprove }
  | { type: "live.improveSetup" }
  | { type: "live.claudeAttach"; commentId: string; label: string; context: string }
  | { type: "live.claudeSend"; text: string; page?: string }
  | { type: "live.claudeRetry" }
  | { type: "live.claudeNew" }
  | { type: "live.claudeOpen"; id: string }
  | { type: "live.claudeDelete"; id: string }
  | { type: "live.claudeAction"; messageId: string; index: number; state: "done" | "skipped" }
  | { type: "live.siteMapChecks"; docId: string; route: string; selector: string }
  | { type: "live.siteMapCheckDone"; docId: string; checkId: string; done: boolean };

/** A site map's checklist for one element (or the whole page), as "Check on the page" shows it. */
export interface PageChecklist {
  checks: SiteMapCheckResponse[];
  canEdit: boolean;
  resetEachRun: boolean;
}

/** What the page looked like when a comment was made: see capture-main.ts and pageDetails.ts. */
export interface PageContext {
  browser: string;
  os: string;
  userAgent: string;
  viewportWidth: number;
  viewportHeight: number;
  devicePixelRatio: number;
  /** The tab's zoom (1 = 100%); added by the background, null for older comments. */
  zoom?: number | null;
  selector: string;
  elementHtml: string;
  console: { level: string; message: string; at: string }[];
  network: { method: string; url: string; status: number; ms: number; at: string }[];
  /** The commenter's time zone (IANA) and offset from UTC in minutes. */
  timeZone?: string;
  utcOffsetMinutes?: number;
  /** The page's script file names: which build of the site it was. */
  scripts?: string[];
}

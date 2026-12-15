import { queryOptions } from "@tanstack/react-query";
import { docsApi } from "@/docs/docsApi";
import { api, type Role } from "./api";

/**
 * Everything the viewer reads from the server, as TanStack Query options: one place for each query's key and request,
 * so components that show the same data share it. Keys start with what the data belongs to (an organisation, a
 * project, a doc), so related data can be refreshed together.
 */
const org = (orgId: string) => ({ params: { path: { orgId } } });
const project = (projectId: string) => ({ params: { path: { projectId } } });

export const queries = {
  me: () => queryOptions({ queryKey: ["me"], queryFn: () => api.get("/api/me") }),
  /** The accent colour and the instance's default docs look; readable before signing in. */
  appearance: () => queryOptions({ queryKey: ["appearance"], queryFn: () => api.get("/api/appearance") }),
  /** An organisation's own docs look (null when it uses the instance's). */
  docTheme: (orgId: string) =>
    queryOptions({
      queryKey: ["orgs", orgId, "doc-theme"],
      queryFn: () => api.get("/api/orgs/{orgId}/doc-theme", org(orgId)),
    }),
  /** Your notifications and live announcements; checked every minute while the tab is visible (by the bell and the banners). */
  inbox: () =>
    queryOptions({
      queryKey: ["me", "inbox"],
      queryFn: () => api.get("/api/notifications", { params: { query: { limit: 20 } } }),
      refetchInterval: 60_000,
    }),
  connectedApps: () => queryOptions({ queryKey: ["me", "apps"], queryFn: () => api.get("/api/me/apps") }),
  trackerAccounts: () =>
    queryOptions({ queryKey: ["me", "tracker-accounts"], queryFn: () => api.get("/api/me/tracker-accounts") }),
  /** Where your own account can create issues (repositories, projects, teams), narrowed by `q`; Azure DevOps in `site`. */
  trackerPlaces: (kind: string, q: string, site: string) =>
    queryOptions({
      queryKey: ["me", "tracker-accounts", kind, "places", q, site],
      queryFn: () =>
        api.get("/api/me/tracker-accounts/{kind}/places", {
          params: { path: { kind }, query: { q: q || undefined, site: site || undefined } },
        }),
      staleTime: 60_000,
      retry: false,
    }),
  livePages: () => queryOptions({ queryKey: ["live", "pages"], queryFn: () => api.get("/api/live/pages") }),

  org: (orgId: string) =>
    queryOptions({ queryKey: ["orgs", orgId], queryFn: () => api.get("/api/orgs/{orgId}", org(orgId)) }),
  orgProjects: (orgId: string) =>
    queryOptions({
      queryKey: ["orgs", orgId, "projects"],
      queryFn: () => api.get("/api/orgs/{orgId}/projects", org(orgId)),
    }),
  orgMembers: (orgId: string) =>
    queryOptions({
      queryKey: ["orgs", orgId, "members"],
      queryFn: () => api.get("/api/orgs/{orgId}/members", org(orgId)),
    }),
  orgInvitations: (orgId: string) =>
    queryOptions({
      queryKey: ["orgs", orgId, "invitations"],
      queryFn: () => api.get("/api/orgs/{orgId}/invitations", org(orgId)),
    }),
  orgTeams: (orgId: string) =>
    queryOptions({
      queryKey: ["orgs", orgId, "teams"],
      queryFn: () => api.get("/api/orgs/{orgId}/teams", org(orgId)),
    }),
  teamMembers: (teamId: string) =>
    queryOptions({
      queryKey: ["teams", teamId, "members"],
      queryFn: () => api.get("/api/teams/{teamId}/members", { params: { path: { teamId } } }),
    }),
  /** Who has access to a product (`project`), feature or doc. */
  access: (resourceType: "project" | "feature" | "doc", resourceId: string) =>
    queryOptions({
      queryKey: ["access", resourceType, resourceId],
      queryFn: () =>
        api.get("/api/access/{resourceType}/{resourceId}", { params: { path: { resourceType, resourceId } } }),
    }),
  accessPeople: (resourceType: "project" | "feature" | "doc", resourceId: string) =>
    queryOptions({
      queryKey: ["access", resourceType, resourceId, "people"],
      queryFn: () =>
        api.get("/api/access/{resourceType}/{resourceId}/people", { params: { path: { resourceType, resourceId } } }),
    }),
  accessRequests: (resourceType: "project" | "feature" | "doc", resourceId: string) =>
    queryOptions({
      queryKey: ["access", resourceType, resourceId, "requests"],
      queryFn: () =>
        api.get("/api/access/{resourceType}/{resourceId}/requests", { params: { path: { resourceType, resourceId } } }),
    }),
  /** What a person (`user`) or team can reach and how; `preview` shows a change before it's made. */
  accessMap: (
    orgId: string,
    principalType: "user" | "team",
    principalId: string,
    preview?: { addProjectId: string; addRole: Role } | { addTeamId: string },
  ) =>
    queryOptions({
      queryKey: ["access", "map", orgId, principalType, principalId, preview ?? null],
      queryFn: () =>
        api.get("/api/orgs/{orgId}/access-map/{principalType}/{principalId}", {
          params: { path: { orgId, principalType, principalId }, query: preview ?? {} },
        }),
    }),
  /** Announcements an Admin or product Manager can change in an organisation: scheduled, live and recently ended. */
  orgAnnouncements: (orgId: string) =>
    queryOptions({
      queryKey: ["orgs", orgId, "announcements"],
      queryFn: () => api.get("/api/orgs/{orgId}/announcements", org(orgId)),
    }),
  orgIntegrations: (orgId: string) =>
    queryOptions({
      queryKey: ["orgs", orgId, "integrations"],
      queryFn: () => api.get("/api/orgs/{orgId}/integrations", org(orgId)),
    }),

  project: (projectId: string) =>
    queryOptions({
      queryKey: ["projects", projectId],
      queryFn: () => api.get("/api/projects/{projectId}", project(projectId)),
    }),
  /** A product's features: named parts of it, with the page addresses that belong to each. */
  features: (projectId: string) =>
    queryOptions({
      queryKey: ["projects", projectId, "features"],
      queryFn: () => api.get("/api/projects/{projectId}/features", project(projectId)),
    }),
  projectPages: (projectId: string) =>
    queryOptions({
      queryKey: ["projects", projectId, "pages"],
      queryFn: () => api.get("/api/projects/{projectId}/live/pages", project(projectId)),
    }),
  projectShares: (projectId: string) =>
    queryOptions({
      queryKey: ["projects", projectId, "shares"],
      queryFn: () => api.get("/api/shares", { params: { query: { projectId } } }),
    }),
  issueTrackers: (projectId: string) =>
    queryOptions({
      queryKey: ["projects", projectId, "issue-trackers"],
      queryFn: () => api.get("/api/projects/{projectId}/issue-trackers", project(projectId)),
    }),
  /** The organisation's Figma settings: the account frames are rendered with, and the projects that can link files. */
  figmaConnection: (orgId: string) =>
    queryOptions({
      queryKey: ["orgs", orgId, "figma"],
      queryFn: () => api.get("/api/orgs/{orgId}/figma", org(orgId)),
    }),
  /** The Figma files linked to a project, with the frames shown. */
  figmaFiles: (projectId: string) =>
    queryOptions({
      queryKey: ["projects", projectId, "figma", "files"],
      queryFn: () => api.get("/api/projects/{projectId}/figma/files", project(projectId)),
    }),
  /** The frames a linked file has now (asks Figma), to choose from. */
  figmaAvailable: (projectId: string, fileId: string) =>
    queryOptions({
      queryKey: ["projects", projectId, "figma", "files", fileId, "available"],
      queryFn: () =>
        api.get("/api/projects/{projectId}/figma/files/{fileId}/available", {
          params: { path: { projectId, fileId } },
        }),
      staleTime: 5 * 60_000,
    }),
  issueTrackerChoices: (projectId: string) =>
    queryOptions({
      queryKey: ["projects", projectId, "issue-trackers", "choices"],
      queryFn: () => api.get("/api/projects/{projectId}/issue-trackers/choices", project(projectId)),
    }),

  comment: (commentId: string) =>
    queryOptions({
      queryKey: ["comments", commentId],
      queryFn: () => api.get("/api/annotations/{annotationId}", { params: { path: { annotationId: commentId } } }),
    }),
  publicShare: (token: string) =>
    queryOptions({
      queryKey: ["public-shares", token],
      queryFn: () => api.get("/api/public/shares/{token}", { params: { path: { token } } }),
    }),

  docTree: (orgId: string) => queryOptions({ queryKey: ["orgs", orgId, "docs"], queryFn: () => docsApi.tree(orgId) }),
  deletedDocs: (orgId: string) =>
    queryOptions({ queryKey: ["orgs", orgId, "docs", "deleted"], queryFn: () => docsApi.deleted(orgId) }),
  docGraph: (orgId: string) =>
    queryOptions({ queryKey: ["orgs", orgId, "docs", "graph"], queryFn: () => docsApi.graph(orgId) }),
  doc: (docId: string) => queryOptions({ queryKey: ["docs", docId], queryFn: () => docsApi.doc(docId) }),
  docHistory: (docId: string) =>
    queryOptions({ queryKey: ["docs", docId, "history"], queryFn: () => docsApi.history(docId) }),
  docShares: (docId: string) =>
    queryOptions({
      queryKey: ["docs", docId, "shares"],
      queryFn: () => api.get("/api/shares", { params: { query: { docId } } }),
    }),

  admin: {
    users: () => queryOptions({ queryKey: ["admin", "users"], queryFn: () => api.get("/api/admin/users") }),
    shares: () => queryOptions({ queryKey: ["admin", "shares"], queryFn: () => api.get("/api/admin/shares") }),
    network: () => queryOptions({ queryKey: ["admin", "network"], queryFn: () => api.get("/api/admin/network") }),
    features: () => queryOptions({ queryKey: ["admin", "features"], queryFn: () => api.get("/api/admin/features") }),
    setup: () => queryOptions({ queryKey: ["admin", "setup"], queryFn: () => api.get("/api/admin/setup") }),
    featurePresets: () =>
      queryOptions({
        queryKey: ["admin", "features", "presets"],
        queryFn: () => api.get("/api/admin/features/presets"),
      }),
    /** Where the server's time went over the last `minutes`; refreshed every 30 seconds while shown. */
    performance: (minutes: number) =>
      queryOptions({
        queryKey: ["admin", "performance", minutes],
        queryFn: () => api.get("/api/admin/performance", { params: { query: { minutes } } }),
        refetchInterval: 30_000,
      }),
    email: () => queryOptions({ queryKey: ["admin", "email"], queryFn: () => api.get("/api/admin/email") }),
    assistant: () => queryOptions({ queryKey: ["admin", "assistant"], queryFn: () => api.get("/api/admin/assistant") }),
    /** Pinmeld's own updates: the running version, the newest release, automatic installs and the updater. */
    updates: () => queryOptions({ queryKey: ["admin", "updates"], queryFn: () => api.get("/api/admin/updates") }),
    signInProviders: () =>
      queryOptions({
        queryKey: ["admin", "sign-in-providers"],
        queryFn: () => api.get("/api/admin/sign-in-providers"),
      }),
    trackerApps: () =>
      queryOptions({ queryKey: ["admin", "tracker-apps"], queryFn: () => api.get("/api/admin/tracker-apps") }),
    /**
     * Whether a tracker app or sign-in provider works: the server tries its client ID and secret on the provider, so the
     * answer is kept for a few minutes. Under the list's key, so saving or removing one checks again.
     */
    oauthCheck: (what: "tracker" | "provider", id: string) =>
      queryOptions({
        queryKey: ["admin", what === "tracker" ? "tracker-apps" : "sign-in-providers", id, "check"],
        queryFn: () =>
          what === "tracker"
            ? api.post("/api/admin/tracker-apps/{kind}/check", { params: { path: { kind: id } } })
            : api.post("/api/admin/sign-in-providers/{id}/check", { params: { path: { id } } }),
        staleTime: 5 * 60_000,
        retry: false,
      }),
  },
};

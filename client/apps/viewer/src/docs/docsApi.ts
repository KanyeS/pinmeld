import type { DocGraphResponse, DocResponse, DocSummaryResponse, DocTagCountResponse } from "@pinmeld/api";
import { api } from "@/lib/api";

export type {
  AnnotationDetailResponse as CommentInfo,
  DeletedDocResponse as DeletedDoc,
  DocActivityResponse as DocActivity,
  DocActor,
  DocCommentLinkResponse as DocCommentLink,
  DocGraphResponse as DocGraph,
  DocLinkResponse as DocLinkInfo,
  DocOrgShareResponse as DocOrgShare,
  DocResponse as DocInfo,
  DocRevisionResponse as DocRevision,
  DocSearchResultResponse as DocSearchResult,
  DocSpaceResponse as DocSpace,
  DocSummaryResponse as DocSummary,
  DocTagCountResponse as DocTagInfo,
  DocTreeResponse as DocTree,
  SharedDocResponse as SharedDoc,
} from "@pinmeld/api";

/** How a doc or tag looks in the graph and lists: a Lucide icon name and a #rrggbb colour, either null for the default. */
export type DocAppearance = Pick<DocSummaryResponse, "icon" | "color">;
export type DocGraphNode = DocGraphResponse["nodes"][number];

const org = (orgId: string) => ({ params: { path: { orgId } } });
const doc = (docId: string) => ({ params: { path: { docId } } });

export const docsApi = {
  tree: (orgId: string) => api.get("/api/orgs/{orgId}/docs", org(orgId)),
  /** `projectId` is the product whose space it goes in; null or left out for General. */
  create: (
    orgId: string,
    title: string,
    folder = "",
    kind: "doc" | "board" | "kanban" | "site" = "doc",
    projectId: string | null = null,
  ) => api.post("/api/orgs/{orgId}/docs", { ...org(orgId), body: { title, folder, kind, projectId } }),
  createFolder: (orgId: string, path: string, projectId: string | null = null) =>
    api.post("/api/orgs/{orgId}/docs/folders", { ...org(orgId), body: { path, projectId } }),
  /** Moves a folder within its space (`projectId`, null for General), or to `toProjectId`'s space when it's given. */
  moveFolder: (orgId: string, from: string, to: string, projectId: string | null = null, toProjectId?: string | null) =>
    api.patch("/api/orgs/{orgId}/docs/folders", {
      ...org(orgId),
      body:
        toProjectId === undefined ? { from, to, projectId } : { from, to, projectId, acrossSpaces: true, toProjectId },
    }),
  deleteFolder: (orgId: string, path: string, projectId: string | null = null) =>
    api.delete("/api/orgs/{orgId}/docs/folders", {
      params: { path: { orgId }, query: projectId ? { path, projectId } : { path } },
    }),
  /** Deleted docs, most recently deleted first. */
  deleted: (orgId: string) => api.get("/api/orgs/{orgId}/docs/deleted", org(orgId)),
  /** A doc's current text, for showing it inside another doc (![[Doc]]). */
  text: (docId: string) => api.get("/api/docs/{docId}/text", doc(docId)),
  /** What moving a doc from your vault to an organisation (and a space there) would do, to warn about it first. */
  moveToOrganizationPreview: (docId: string, organizationId: string, projectId: string | null) =>
    api.get("/api/docs/{docId}/move-to-organization", {
      params: { path: { docId }, query: projectId ? { organizationId, projectId } : { organizationId } },
    }),
  /** Moves a doc from your vault to an organisation, once the warning was read. */
  moveToOrganization: (docId: string, organizationId: string, projectId: string | null, version: number) =>
    api.post("/api/docs/{docId}/move-to-organization", {
      ...doc(docId),
      body: { organizationId, projectId, version, acknowledged: true },
    }),
  search: (orgId: string, q: string) =>
    api.get("/api/orgs/{orgId}/docs/search", { params: { path: { orgId }, query: { q } } }),
  tags: (orgId: string) => api.get("/api/orgs/{orgId}/docs/tags", org(orgId)),
  /** Sets a tag's icon and colour for the whole organisation (both null for the defaults). */
  setTagStyle: (orgId: string, tag: string, appearance: { icon: string | null; color: string | null }) =>
    api.put("/api/orgs/{orgId}/docs/tags/{tag}", {
      params: { path: { orgId, tag } },
      body: appearance,
    }) as Promise<DocTagCountResponse>,
  graph: (orgId: string) => api.get("/api/orgs/{orgId}/docs/graph", org(orgId)),
  doc: (docId: string) => api.get("/api/docs/{docId}", doc(docId)),
  /** Counts this open of the doc (once a person a day, anonymously) and returns how busy it's been this week. */
  visit: (docId: string) => api.post("/api/docs/{docId}/visit", doc(docId)),
  update: (docId: string, body: { version: number; title?: string; folder?: string }) =>
    api.patch("/api/docs/{docId}", { ...doc(docId), body }),
  /**
   * Moves a doc to another space (a product, or General with null), keeping its folder and title, and/or puts it in a
   * feature of that product (null for none).
   */
  moveSpace: (docId: string, version: number, projectId: string | null, featureId: string | null = null) =>
    api.put("/api/docs/{docId}/space", { ...doc(docId), body: { version, projectId, featureId } }),
  delete: (docId: string, version: number) =>
    api.delete("/api/docs/{docId}", { params: { path: { docId }, query: { version } } }),
  /** Brings a deleted doc back where it was, with its text, tags and links. */
  restore: (docId: string) => api.post("/api/docs/{docId}/restore", doc(docId)),
  /** Sets the doc's icon and colour (null for the defaults). Not a change to the doc: no version needed. */
  setAppearance: (docId: string, appearance: { icon: string | null; color: string | null }) =>
    api.put("/api/docs/{docId}/appearance", { ...doc(docId), body: appearance }) as Promise<DocResponse>,
  /**
   * Copies a doc or board into a new one in `projectId`'s space (null for General): to duplicate it, or to start a doc from a
   * template. Without a title: the original's, with "(copy)" after it unless it's a template. Clashing titles get a number.
   */
  copy: (docId: string, target: { title?: string; folder: string; projectId: string | null }) =>
    api.post("/api/docs/{docId}/copy", { ...doc(docId), body: target }),
  /** Makes the doc a template (offered when adding a doc), or an ordinary doc again. */
  setTemplate: (docId: string, isTemplate: boolean) =>
    api.put("/api/docs/{docId}/template", { ...doc(docId), body: { isTemplate } }) as Promise<DocResponse>,
  /** Locks or unlocks the doc (Managers and above): locked, everyone else only reads it. */
  setLocked: (docId: string, locked: boolean) =>
    api.put("/api/docs/{docId}/lock", { ...doc(docId), body: { locked } }) as Promise<DocResponse>,
  /** Shares the doc with another organisation (the same doc, not a copy), or changes whether it can edit the text. */
  shareWithOrg: (docId: string, orgId: string, canEdit: boolean) =>
    api.put("/api/docs/{docId}/organizations/{orgId}", { params: { path: { docId, orgId } }, body: { canEdit } }),
  unshareWithOrg: (docId: string, orgId: string) =>
    api.delete("/api/docs/{docId}/organizations/{orgId}", { params: { path: { docId, orgId } } }),
  history: (docId: string) => api.get("/api/docs/{docId}/history", doc(docId)),
  revision: (docId: string, revisionId: string) =>
    api.get("/api/docs/{docId}/history/{revisionId}", { params: { path: { docId, revisionId } } }),
  comment: (id: string) => api.get("/api/annotations/{annotationId}", { params: { path: { annotationId: id } } }),
};

export { docPath } from "./paths";

import type {
  StorageDeletedResponse,
  StorageItemResponse,
  StorageItemsResponse,
  StorageOverviewResponse,
  StoragePreviewResponse,
} from "@pinmeld/api";
import { queryOptions } from "@tanstack/react-query";
import { api } from "./api";

export type { StorageItemResponse as StorageItem, StorageOverviewResponse as StorageOverview };

/**
 * Whose storage the Storage page shows: one organisation's (its admins), or the whole server's (instance
 * administrators). The same calls under /api/orgs/{orgId}/storage or /api/admin/storage.
 */
export type StorageScope = { orgId?: string | undefined };

export const GB = 1024 ** 3;

export const storageApi = {
  overview: (scope: StorageScope): Promise<StorageOverviewResponse> =>
    scope.orgId
      ? api.get("/api/orgs/{orgId}/storage", { params: { path: { orgId: scope.orgId } } })
      : api.get("/api/admin/storage"),
  items: (scope: StorageScope, category: string, offset: number): Promise<StorageItemsResponse> =>
    scope.orgId
      ? api.get("/api/orgs/{orgId}/storage/items", {
          params: { path: { orgId: scope.orgId }, query: { category, offset } },
        })
      : api.get("/api/admin/storage/items", { params: { query: { category, offset } } }),
  preview: (scope: StorageScope, itemIds: string[]): Promise<StoragePreviewResponse> =>
    scope.orgId
      ? api.post("/api/orgs/{orgId}/storage/preview", { params: { path: { orgId: scope.orgId } }, body: { itemIds } })
      : api.post("/api/admin/storage/preview", { body: { itemIds } }),
  delete: (scope: StorageScope, itemIds: string[], confirmToken: string): Promise<StorageDeletedResponse> =>
    scope.orgId
      ? api.post("/api/orgs/{orgId}/storage/delete", {
          params: { path: { orgId: scope.orgId } },
          body: { itemIds, confirmToken },
        })
      : api.post("/api/admin/storage/delete", { body: { itemIds, confirmToken } }),
};

export const storageQueries = {
  overview: (scope: StorageScope) =>
    queryOptions({ queryKey: ["storage", scope.orgId ?? "instance"], queryFn: () => storageApi.overview(scope) }),
  warnings: () =>
    queryOptions({
      queryKey: ["storage", "warnings"],
      queryFn: () => api.get("/api/storage/warnings"),
      staleTime: 5 * 60_000,
    }),
};

/** Where an item lives in the app, for a link to it; null if it has nowhere to go (unattached files, deleted things). */
export function itemLink(item: StorageItemResponse): string | null {
  if (item.annotationId && item.category !== "trash") return `/comments/${item.annotationId}`;
  if (item.docId && item.organizationId)
    return item.category === "trash"
      ? `/orgs/${item.organizationId}/docs/deleted`
      : `/orgs/${item.organizationId}/docs/${item.docId}`;
  return null;
}

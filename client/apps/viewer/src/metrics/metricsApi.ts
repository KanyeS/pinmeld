import type {
  CatalogEntry as CatalogEntryResponse,
  DataSourceKindResponse,
  DataSourceResponse,
  GrafanaDashboardResponse,
  ImportGrafanaResponse,
  MetricResponse,
  MetricSnapshotResponse,
  QueryResultResponse,
  UsableDataSourceResponse,
} from "@pinmeld/api";
import { queryOptions } from "@tanstack/react-query";
import { api } from "@/lib/api";
import { queryClient } from "@/lib/query";

export type CatalogEntry = CatalogEntryResponse;
export type DataSource = DataSourceResponse;
export type DataSourceKind = DataSourceKindResponse;
export type UsableDataSource = UsableDataSourceResponse;
export type Metric = MetricResponse;
export type MetricResult = QueryResultResponse;
export type MetricSnapshot = MetricSnapshotResponse;
export type GrafanaDashboard = GrafanaDashboardResponse;
export type GrafanaImport = ImportGrafanaResponse;

/** A doc space: the organisation's General space (no product) or a product's. */
export interface Space {
  orgId: string;
  projectId: string | null;
}

/** The ranges people pick from, shortest first. */
export const RANGES = ["1h", "6h", "24h", "7d", "30d", "90d", "1y"] as const;

const RANGE_NAMES: Record<string, string> = {
  "1h": "Last hour",
  "6h": "Last 6 hours",
  "24h": "Last 24 hours",
  "7d": "Last 7 days",
  "30d": "Last 30 days",
  "90d": "Last 90 days",
  "1y": "Last year",
};

export const rangeName = (range: string) => RANGE_NAMES[range] ?? range;

const projectQuery = (projectId: string | null) => (projectId ? { projectId } : {});

export const metricsApi = {
  kinds: (orgId: string) => api.get("/api/orgs/{orgId}/data-sources/kinds", { params: { path: { orgId } } }),
  sources: (orgId: string) => api.get("/api/orgs/{orgId}/data-sources", { params: { path: { orgId } } }),
  createSource: (
    orgId: string,
    body: {
      kind: string;
      name: string;
      settings: Record<string, string>;
      secrets: Record<string, string>;
      spaces: { general: boolean; projectIds: string[] };
    },
  ) => api.post("/api/orgs/{orgId}/data-sources", { params: { path: { orgId } }, body }),
  updateSource: (
    orgId: string,
    id: string,
    body: { name?: string; settings?: Record<string, string>; secrets?: Record<string, string> },
  ) => api.patch("/api/orgs/{orgId}/data-sources/{id}", { params: { path: { orgId, id } }, body }),
  deleteSource: (orgId: string, id: string) =>
    api.delete("/api/orgs/{orgId}/data-sources/{id}", { params: { path: { orgId, id } } }),
  testSource: (orgId: string, id: string) =>
    api.post("/api/orgs/{orgId}/data-sources/{id}/test", { params: { path: { orgId, id } } }),
  setSpaces: (orgId: string, id: string, spaces: { general: boolean; projectIds: string[] }) =>
    api.put("/api/orgs/{orgId}/data-sources/{id}/spaces", { params: { path: { orgId, id } }, body: spaces }),

  usable: (space: Space) =>
    api.get("/api/orgs/{orgId}/data-sources/usable", {
      params: { path: { orgId: space.orgId }, query: projectQuery(space.projectId) },
    }),
  catalog: (space: Space, id: string, search: string) =>
    api.get("/api/orgs/{orgId}/data-sources/{id}/catalog", {
      params: { path: { orgId: space.orgId, id }, query: { ...projectQuery(space.projectId), search } },
    }),

  metrics: (space: Space) =>
    api.get("/api/orgs/{orgId}/metrics", {
      params: { path: { orgId: space.orgId }, query: projectQuery(space.projectId) },
    }),
  metric: (id: string) => api.get("/api/metrics/{id}", { params: { path: { id } } }),
  createMetric: (
    space: Space,
    body: {
      dataSourceId: string;
      name: string;
      description?: string;
      query: unknown;
      view: unknown;
      defaultRange?: string;
    },
  ) =>
    api.post("/api/orgs/{orgId}/metrics", {
      params: { path: { orgId: space.orgId } },
      body: { ...body, projectId: space.projectId, query: body.query as never, view: body.view as never },
    }),
  updateMetric: (
    id: string,
    body: { name?: string; description?: string; query?: unknown; view?: unknown; defaultRange?: string },
  ) =>
    api.patch("/api/metrics/{id}", {
      params: { path: { id } },
      body: { ...body, query: body.query as never, view: body.view as never },
    }),
  deleteMetric: (id: string) => api.delete("/api/metrics/{id}", { params: { path: { id } } }),
  query: (id: string, range: string) =>
    api.post("/api/metrics/{id}/query", { params: { path: { id } }, body: { range } }),
  preview: (space: Space, dataSourceId: string, query: unknown, range: string) =>
    api.post("/api/orgs/{orgId}/metrics/preview", {
      params: { path: { orgId: space.orgId } },
      body: { projectId: space.projectId, dataSourceId, query: query as never, range },
    }),
  dashboards: (space: Space, id: string, search: string) =>
    api.get("/api/orgs/{orgId}/data-sources/{id}/dashboards", {
      params: { path: { orgId: space.orgId, id }, query: { ...projectQuery(space.projectId), search } },
    }),
  importDashboard: (space: Space, id: string, uid: string, folder: string) =>
    api.post("/api/orgs/{orgId}/data-sources/{id}/dashboards/{uid}/import", {
      params: { path: { orgId: space.orgId, id, uid } },
      body: { projectId: space.projectId, folder },
    }),
  snapshot: (id: string, range: string) =>
    api.post("/api/metrics/{id}/snapshots", { params: { path: { id } }, body: { range } }),
};

/** The space's charts whose name has `query` in it, for `[[metric:` suggestions. */
export async function docMetrics(space: Space, query: string): Promise<{ name: string; detail?: string }[]> {
  const metrics = await queryClient.fetchQuery({ ...metricQueries.metrics(space), staleTime: 30_000 });
  const q = query.toLowerCase();
  return metrics
    .filter((m) => m.name.toLowerCase().includes(q))
    .map((m) => ({ name: m.name, detail: m.dataSourceName }));
}

/** How often a live chart asks again: about as often as the server keeps answers, and never more than once a minute. */
const REFRESH_MS = 60_000;

export const metricQueries = {
  kinds: (orgId: string) =>
    queryOptions({
      queryKey: ["data-sources", orgId, "kinds"],
      queryFn: () => metricsApi.kinds(orgId),
      staleTime: Infinity,
    }),
  sources: (orgId: string) =>
    queryOptions({ queryKey: ["data-sources", orgId, "all"], queryFn: () => metricsApi.sources(orgId) }),
  usable: (space: Space) =>
    queryOptions({
      queryKey: ["data-sources", space.orgId, "usable", space.projectId],
      queryFn: () => metricsApi.usable(space),
    }),
  catalog: (space: Space, id: string, search: string) =>
    queryOptions({
      queryKey: ["data-sources", space.orgId, "catalog", space.projectId, id, search],
      queryFn: () => metricsApi.catalog(space, id, search),
      staleTime: 5 * 60_000,
      placeholderData: (previous) => previous,
    }),
  metrics: (space: Space) =>
    queryOptions({ queryKey: ["metrics", space.orgId, space.projectId], queryFn: () => metricsApi.metrics(space) }),
  metric: (id: string) =>
    queryOptions({ queryKey: ["metric", id], queryFn: () => metricsApi.metric(id), retry: false }),
  result: (id: string, range: string) =>
    queryOptions({
      queryKey: ["metric", id, "result", range],
      queryFn: () => metricsApi.query(id, range),
      refetchInterval: REFRESH_MS,
      placeholderData: (previous) => previous,
      retry: false,
    }),
};

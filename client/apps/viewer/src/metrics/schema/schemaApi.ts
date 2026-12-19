import type {
  SchemaBoardResponse,
  SchemaColumnResponse,
  SchemaMapResponse,
  SchemaRelationResponse,
  SchemaTableResponse,
} from "@pinmeld/api";
import { queryOptions } from "@tanstack/react-query";
import { api } from "@/lib/api";
import { queryClient } from "@/lib/query";
import type { Space } from "../metricsApi";

export type SchemaMap = SchemaMapResponse;
export type SchemaTable = SchemaTableResponse;
export type SchemaColumn = SchemaColumnResponse;
export type SchemaRelation = SchemaRelationResponse;
export type SchemaBoard = SchemaBoardResponse;

const path = (space: Space, id: string) => ({ path: { orgId: space.orgId, id } });

export const schemaApi = {
  map: (space: Space, id: string) =>
    api.get("/api/orgs/{orgId}/data-sources/{id}/schema", {
      params: { ...path(space, id), query: space.projectId ? { projectId: space.projectId } : {} },
    }),
  refresh: (space: Space, id: string) =>
    api.post("/api/orgs/{orgId}/data-sources/{id}/schema/refresh", { params: path(space, id) }),
  decide: (space: Space, id: string, relation: string, decision: "confirm" | "dismiss" | "clear") =>
    api.put("/api/orgs/{orgId}/data-sources/{id}/schema/relations", {
      params: path(space, id),
      body: { id: relation, decision },
    }),
  hide: (space: Space, id: string, tables: string[], hidden: boolean) =>
    api.put("/api/orgs/{orgId}/data-sources/{id}/schema/hidden", { params: path(space, id), body: { tables, hidden } }),
  note: (space: Space, id: string, table: string, column: string | null, text: string) =>
    api.put("/api/orgs/{orgId}/data-sources/{id}/schema/notes", {
      params: path(space, id),
      body: { projectId: space.projectId, table, column, text },
    }),
  board: (space: Space, id: string, body: { folder: string; table?: string | null; hops?: number | undefined }) =>
    api.post("/api/orgs/{orgId}/data-sources/{id}/schema/board", {
      params: path(space, id),
      body: { projectId: space.projectId, folder: body.folder, table: body.table ?? null, hops: body.hops ?? null },
    }),
};

export const schemaQueries = {
  map: (space: Space, id: string) =>
    queryOptions({
      queryKey: ["data-sources", space.orgId, "schema", space.projectId, id],
      queryFn: () => schemaApi.map(space, id),
      staleTime: 60_000,
      retry: false,
    }),
};

/** Puts an answer that changed the map (a decision, a note) where every view of it reads it. */
export function keepMap(space: Space, id: string, map: SchemaMap): void {
  queryClient.setQueryData(schemaQueries.map(space, id).queryKey, map);
}

/** The kinds of data source that have a schema map: databases, and Power BI's model. */
export const SCHEMA_KINDS = new Set(["postgres", "mysql", "sqlserver", "powerbi"]);

/** The schema map's page. */
export function schemaPath(space: Space, sourceId: string, table?: string): string {
  const query = new URLSearchParams();
  if (space.projectId) query.set("projectId", space.projectId);
  if (table) query.set("table", table);
  const q = query.toString();
  return `/orgs/${space.orgId}/data-sources/${sourceId}/schema${q ? `?${q}` : ""}`;
}

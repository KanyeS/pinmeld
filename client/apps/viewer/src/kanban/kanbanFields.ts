/**
 * What a kanban keeps besides columns, tasks and links, in its Yjs document (the server reads `fields` and the values,
 * in KanbanDoc.cs, for the MCP tools):
 *
 * - `fields`: id → Y.Map of `name`, `type` (see FIELD_TYPES), `options` (a select field's choices) and `rank`: the
 *   kanban's own task fields. The organisation's fields come from the server (/api/kanbans/{id}/org-fields).
 * - a task's value for a field is on the task's map as `f:{fieldId}`, a string, number or boolean, so two people can
 *   fill in different fields of one task at once.
 * - `views`: id → Y.Map of `name`, `filters` (JSON), `groupBy`, `layout` and `rank`: saved filters everyone sees.
 * - `settings`: plain values; `docLinks` false hides "Open as doc" and "Link a doc" on the kanban's tasks.
 */

import { useQuery } from "@tanstack/react-query";
import { useMemo } from "react";
import * as Y from "yjs";
import { api } from "@/lib/api";
import { LOCAL, newId, tasksOf } from "./kanbanModel";
import { byRank, rankBetween } from "./ranks";

export type FieldType = "text" | "number" | "date" | "select" | "checkbox" | "url";
export const FIELD_TYPES: FieldType[] = ["text", "number", "date", "select", "checkbox", "url"];
export const FIELD_TYPE_LABELS: Record<FieldType, string> = {
  text: "Text",
  number: "Number",
  date: "Date",
  select: "Choice",
  checkbox: "Yes / no",
  url: "Link",
};

export type FieldValue = string | number | boolean;

export interface FieldDef {
  id: string;
  name: string;
  type: FieldType;
  options: string[];
  rank: string;
  /** Defined on this kanban, or for the whole organisation (by its Admins). */
  scope: "kanban" | "org";
}

/** A task's value for a field is kept under this prefix, then the field's id. */
export const FIELD_PREFIX = "f:";

export const fieldsOf = (doc: Y.Doc) => doc.getMap<Y.Map<unknown>>("fields");
export const viewsOf = (doc: Y.Doc) => doc.getMap<Y.Map<unknown>>("views");
export const settingsOf = (doc: Y.Doc) => doc.getMap<unknown>("settings");

const str = (v: unknown) => (typeof v === "string" ? v : undefined);

/* ------------------------------------------------------------------ fields */

export function readFields(doc: Y.Doc): FieldDef[] {
  const fields: FieldDef[] = [];
  for (const [id, map] of fieldsOf(doc)) {
    if (!(map instanceof Y.Map)) continue;
    const name = str(map.get("name"));
    if (!name) continue;
    const type = map.get("type");
    const options = map.get("options");
    fields.push({
      id,
      name,
      type: FIELD_TYPES.includes(type as FieldType) ? (type as FieldType) : "text",
      options: Array.isArray(options) ? options.filter((o): o is string => typeof o === "string") : [],
      rank: str(map.get("rank")) ?? "",
      scope: "kanban",
    });
  }
  return fields.sort(byRank);
}

export function addField(doc: Y.Doc, field: { name: string; type: FieldType; options?: string[] }): string {
  const id = newId();
  doc.transact(() => {
    const last = readFields(doc).at(-1);
    const map = new Y.Map<unknown>();
    map.set("name", field.name.trim() || "Field");
    map.set("type", field.type);
    map.set("options", cleanOptions(field.options));
    map.set("rank", rankBetween(last?.rank ?? null, null));
    fieldsOf(doc).set(id, map);
  }, LOCAL);
  return id;
}

export function updateField(doc: Y.Doc, id: string, patch: { name?: string; options?: string[] }): void {
  const map = fieldsOf(doc).get(id);
  if (!map) return;
  doc.transact(() => {
    if (patch.name !== undefined) map.set("name", patch.name.trim() || map.get("name") || "Field");
    if (patch.options !== undefined) map.set("options", cleanOptions(patch.options));
  }, LOCAL);
}

/** Removes a kanban field and every task's value for it. */
export function removeField(doc: Y.Doc, id: string): void {
  doc.transact(() => {
    fieldsOf(doc).delete(id);
    for (const task of tasksOf(doc).values()) task.delete(FIELD_PREFIX + id);
  }, LOCAL);
}

export function cleanOptions(options: string[] | undefined): string[] {
  return [...new Set((options ?? []).map((o) => o.trim()).filter(Boolean))].slice(0, 50);
}

/** A typed-in value as the field keeps it; undefined to clear it. */
export function parseFieldValue(
  field: Pick<FieldDef, "type" | "options">,
  raw: string | boolean,
): FieldValue | undefined {
  if (field.type === "checkbox") return raw === true || raw === "true" ? true : undefined;
  const text = String(raw).trim();
  if (!text) return undefined;
  switch (field.type) {
    case "number": {
      const n = Number(text.replace(/,/g, ""));
      return Number.isFinite(n) ? n : undefined;
    }
    case "date":
      return /^\d{4}-\d{2}-\d{2}$/.test(text) ? text : undefined;
    case "select":
      return field.options.includes(text) ? text : undefined;
    case "url":
      return /^https?:\/\//i.test(text) ? text : `https://${text}`;
    default:
      return text.slice(0, 2000);
  }
}

/** Sets (or, with undefined, clears) a task's value for a field. */
export function setFieldValue(doc: Y.Doc, taskId: string, fieldId: string, value: FieldValue | undefined): void {
  const map = tasksOf(doc).get(taskId);
  if (!map) return;
  doc.transact(() => {
    if (value === undefined) map.delete(FIELD_PREFIX + fieldId);
    else map.set(FIELD_PREFIX + fieldId, value);
    map.set("updatedAt", new Date().toISOString());
  }, LOCAL);
}

/** A field's value as text, for cards, tables and exports. */
export function showFieldValue(field: FieldDef, value: FieldValue | undefined): string {
  if (value === undefined) return "";
  if (field.type === "checkbox") return value ? "Yes" : "";
  if (field.type === "number" && typeof value === "number") return value.toLocaleString();
  return String(value);
}

/** The organisation's task fields (defined by its Admins), for a kanban. */
export function useOrgFields(kanbanId: string): FieldDef[] {
  const query = useQuery({
    queryKey: ["kanbans", kanbanId, "org-fields"],
    queryFn: () => api.get("/api/kanbans/{kanbanId}/org-fields", { params: { path: { kanbanId } } }),
    staleTime: 60_000,
  });
  return useMemo(
    () =>
      (query.data?.fields ?? []).map((f, i) => ({
        id: f.id,
        name: f.name,
        type: FIELD_TYPES.includes(f.type as FieldType) ? (f.type as FieldType) : "text",
        options: [...f.options],
        rank: String(i).padStart(4, "0"),
        scope: "org" as const,
      })),
    [query.data],
  );
}

/** Every field a kanban's tasks have: the organisation's first, then the kanban's own. */
export function useAllFields(kanbanId: string, own: FieldDef[]): FieldDef[] {
  const org = useOrgFields(kanbanId);
  return useMemo(() => [...org, ...own], [org, own]);
}

/* ------------------------------------------------------------------ saved views */

export type KanbanLayout = "board" | "list";

export interface SavedView {
  id: string;
  name: string;
  /** The filters, as the toolbar keeps them (see KanbanView's Filters). */
  filters: Record<string, unknown>;
  groupBy: string;
  layout: KanbanLayout;
  rank: string;
}

export function readViews(doc: Y.Doc): SavedView[] {
  const views: SavedView[] = [];
  for (const [id, map] of viewsOf(doc)) {
    if (!(map instanceof Y.Map)) continue;
    let filters: Record<string, unknown> = {};
    try {
      const parsed = JSON.parse(str(map.get("filters")) ?? "{}");
      if (parsed && typeof parsed === "object") filters = parsed;
    } catch {
      // a view written badly shows everything
    }
    views.push({
      id,
      name: str(map.get("name")) ?? "View",
      filters,
      groupBy: str(map.get("groupBy")) ?? "none",
      layout: map.get("layout") === "list" ? "list" : "board",
      rank: str(map.get("rank")) ?? "",
    });
  }
  return views.sort(byRank);
}

export function saveView(
  doc: Y.Doc,
  view: { id?: string; name: string; filters: Record<string, unknown>; groupBy: string; layout: KanbanLayout },
): string {
  const id = view.id ?? newId();
  doc.transact(() => {
    let map = viewsOf(doc).get(id);
    if (!map) {
      map = new Y.Map<unknown>();
      map.set("rank", rankBetween(readViews(doc).at(-1)?.rank ?? null, null));
      viewsOf(doc).set(id, map);
    }
    map.set("name", view.name.trim().slice(0, 60) || "View");
    map.set("filters", JSON.stringify(view.filters));
    map.set("groupBy", view.groupBy);
    map.set("layout", view.layout);
  }, LOCAL);
  return id;
}

export function removeView(doc: Y.Doc, id: string): void {
  doc.transact(() => viewsOf(doc).delete(id), LOCAL);
}

/* ------------------------------------------------------------------ settings */

export interface KanbanDocSettings {
  /** Whether tasks offer "Open as doc" and "Link a doc". */
  docLinks: boolean;
}

export function readSettings(doc: Y.Doc): KanbanDocSettings {
  return { docLinks: settingsOf(doc).get("docLinks") !== false };
}

export function setDocLinks(doc: Y.Doc, on: boolean): void {
  doc.transact(() => {
    if (on) settingsOf(doc).delete("docLinks");
    else settingsOf(doc).set("docLinks", false);
  }, LOCAL);
}

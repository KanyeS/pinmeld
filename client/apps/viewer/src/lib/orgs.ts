import { useQuery } from "@tanstack/react-query";
import { useEffect, useSyncExternalStore } from "react";
import { useMe } from "@/App";
import { queries } from "./queries";
import { match } from "./router";

/**
 * The organisation you're in, and which organisations the cross-organisation lists (Comments, Sites) show. Both are
 * kept in the browser behind a small store, so the header's switcher and the lists stay in step.
 */

const LAST_ORG_KEY = "pinmeld.lastOrg";
const SCOPE_KEY = "pinmeld.orgScope";
const CHANGED = "pinmeld:orgs";

function subscribe(onChange: () => void) {
  window.addEventListener(CHANGED, onChange);
  window.addEventListener("storage", onChange);
  return () => {
    window.removeEventListener(CHANGED, onChange);
    window.removeEventListener("storage", onChange);
  };
}

function write(key: string, value: string) {
  if (localStorage.getItem(key) === value) return;
  localStorage.setItem(key, value);
  window.dispatchEvent(new Event(CHANGED));
}

const useStored = (key: string) => useSyncExternalStore(subscribe, () => localStorage.getItem(key));

/** Makes `orgId` the organisation you're in, for pages whose address doesn't name one. */
export const setLastOrg = (orgId: string) => write(LAST_ORG_KEY, orgId);

type Org = ReturnType<typeof useMe>["me"]["organizations"][number];

/**
 * The organisation the page belongs to: from the address, or a product's organisation, or else the one you were in
 * last, or your first.
 */
export function useCurrentOrg(path: string): Org | undefined {
  const { me } = useMe();
  const orgInPath = /^\/orgs\/([^/]+)/.exec(path)?.[1];
  const projectId = match("/projects/:projectId", path)?.projectId;
  const project = useQuery({ ...queries.project(projectId ?? ""), enabled: !!projectId });
  const fromPage = orgInPath ?? (projectId ? project.data?.organizationId : undefined);
  const last = useStored(LAST_ORG_KEY);

  useEffect(() => {
    if (fromPage) setLastOrg(fromPage);
  }, [fromPage]);

  const wanted = fromPage ?? last;
  // Without one picked, an organisation rather than the vault.
  return (
    me.organizations.find((o) => o.id === wanted) ?? me.organizations.find((o) => !o.isVault) ?? me.organizations[0]
  );
}

/** Where Home goes: the organisation's graph, or null when there's none to show. */
export function homeGraph(docsOn: boolean, orgId: string | undefined): string | null {
  return docsOn && orgId ? `/orgs/${orgId}/graph` : null;
}

/** Which organisations a list shows: the one you're in (the default), all of them, or the ones picked. */
export type OrgScope = { kind: "current" } | { kind: "all" } | { kind: "some"; ids: string[] };

function parseScope(raw: string | null): OrgScope {
  if (raw === "all") return { kind: "all" };
  if (raw?.startsWith("some:")) {
    const ids = raw.slice(5).split(",").filter(Boolean);
    if (ids.length > 0) return { kind: "some", ids };
  }
  return { kind: "current" };
}

export const setOrgScope = (scope: OrgScope) =>
  write(SCOPE_KEY, scope.kind === "some" ? `some:${scope.ids.join(",")}` : scope.kind);

export interface OrgFilter {
  scope: OrgScope;
  setScope: (scope: OrgScope) => void;
  /** The organisation you're in. */
  current: Org | undefined;
  /** The organisations shown, as ids. */
  ids: Set<string>;
  /**
   * Whether a row from `orgId` is shown; with `projectId` (its product, or null for General), also whether that passes
   * the products picked in the organisation you're in (other organisations' rows aren't filtered by product).
   */
  shows: (orgId: string, projectId?: string | null) => boolean;
  /** "Test", "All organisations" or "3 organisations". */
  label: string;
}

/** The organisations a cross-organisation list shows, and a way to change them. */
export function useOrgFilter(path: string): OrgFilter {
  const { me } = useMe();
  const current = useCurrentOrg(path);
  const scope = parseScope(useStored(SCOPE_KEY));
  const products = useProductFilter(current?.id);
  const all = me.organizations;

  let ids: Set<string>;
  if (scope.kind === "all") ids = new Set(all.map((o) => o.id));
  else if (scope.kind === "some") ids = new Set(scope.ids.filter((id) => all.some((o) => o.id === id)));
  else ids = new Set(current ? [current.id] : []);
  // Picked organisations you've since left: fall back to the one you're in.
  if (ids.size === 0 && current) ids = new Set([current.id]);

  const label =
    ids.size === all.length && all.length > 1
      ? "All organisations"
      : ids.size === 1
        ? (all.find((o) => ids.has(o.id))?.name ?? "")
        : `${ids.size} organisations`;

  return {
    scope,
    setScope: setOrgScope,
    current,
    ids,
    shows: (orgId, projectId) =>
      ids.has(orgId) && (projectId === undefined || orgId !== current?.id || products.shows(projectId)),
    label,
  };
}

const productsKey = (orgId: string) => `pinmeld.products.${orgId}`;

/** Sets the products picked in an organisation (empty for all of them). */
export const setProductFilter = (orgId: string, ids: string[]) => write(productsKey(orgId), ids.join(","));

/**
 * The products picked in an organisation's menu, to show only what's in them: their docs (not General's), comments and
 * sites. Empty means no filter. Kept per organisation in the browser.
 */
export function useProductFilter(orgId: string | undefined): {
  ids: string[];
  set: (ids: string[]) => void;
  /** Whether something in `projectId`'s space (null for General) is shown. */
  shows: (projectId: string | null | undefined) => boolean;
} {
  const raw = useStored(orgId ? productsKey(orgId) : "pinmeld.products.none");
  const ids = raw ? raw.split(",").filter(Boolean) : [];
  return {
    ids,
    set: (next) => orgId && setProductFilter(orgId, next),
    shows: (projectId) => ids.length === 0 || (!!projectId && ids.includes(projectId)),
  };
}

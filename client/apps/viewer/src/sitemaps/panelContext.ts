import type { SiteMapRouteRule } from "@pinmeld/api";

/** What the panel's parts share. */

export interface PanelContext {
  orgId: string;
  docId: string;
  runId: string;
  mapTitle: string;
  /** The map's product, where comments go by default; null when the map is in General. */
  projectId: string | null;
  featureId: string | null;
  /** Commenters and above: they comment and say which pages are one route. */
  canComment: boolean;
  /** Whether they can run the map, and audit its pages (not in the demo). */
  canRun: boolean;
  /** People's rules for which parts of the site's addresses are slugs. */
  rules: SiteMapRouteRule[];
  /** The routes the run learned are followed by a slug. */
  groups: string[];
  /** The run's start address, as it was given (with its query, if it had one). */
  startUrl: string;
}

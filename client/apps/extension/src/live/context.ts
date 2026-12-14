import type { Anchor, AnnotationKind, Geometry, OverlayAnnotation } from "@pinmeld/overlay";
import type { LiveAnnotation, LiveInit } from "../lib/live";

/** A comment on this page, and the project it belongs to. */
export type PageAnnotation = LiveAnnotation & { projectId: string };

/** The panel's tabs. */
export type View = "comments" | "activity" | "inbox" | "claude";

/**
 * What the panel's views need from the session that owns them. Views build DOM from this and the data they're given;
 * all state changes go back through these calls, so the session stays the one place state lives.
 */
export interface PanelContext {
  readonly init: LiveInit;
  /** A change is being saved: buttons that change things are disabled meanwhile. */
  readonly busy: boolean;
  /** Redraws the panel and bubbles. */
  render(): void;
  /** Runs a change (shows "busy", reports errors), then reloads the page's comments. */
  mutate(action: () => Promise<unknown>): void;
  /** Shows a short message under the panel's header for a few seconds. */
  flashNote(text: string): void;
  /** Shows an error in the comments view until the next successful change. */
  showError(message: string): void;
  /** Whether a comment is one of those on this page. */
  isOnThisPage(annotationId: string): boolean;
  /** Selects a comment on this page and switches to the comments list. */
  showOnPage(annotationId: string): void;
  /** A comment on this page, if it's here. */
  annotation(annotationId: string): PageAnnotation | null;
  /** A comment's number on this page (its badge), or 0. */
  labelOf(annotationId: string): number;
  /** Opens the panel on a tab. */
  openView(view: View): void;
}

/** The web viewer's address for a doc. */
export function docUrl(serverUrl: string, organizationId: string, docId: string): string {
  return `${serverUrl}/orgs/${encodeURIComponent(organizationId)}/docs/${encodeURIComponent(docId)}`;
}

/** A comment as the overlay draws its mark, numbered `label`. */
export function overlayAnnotation(a: PageAnnotation, label: number): OverlayAnnotation {
  return {
    id: a.id,
    kind: a.kind as AnnotationKind,
    color: a.color,
    resolved: a.status === "Resolved",
    label,
    anchor: a.anchor as Anchor,
    geometry: a.geometry as Geometry,
  };
}

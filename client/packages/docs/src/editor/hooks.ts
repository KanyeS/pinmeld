import type { EditorView } from "@codemirror/view";
import type { Awareness } from "y-protocols/awareness";
import type * as Y from "yjs";
import type { WikiLink } from "../docMarkdown";

/** What the docs editor needs from the app around it, and what it gives back. */

export interface PersonLookup {
  id: string;
  displayName: string;
  fullName: string;
}

export interface EditorHooks {
  /** People in the organisation whose name matches, for @ suggestions. */
  people?(query: string): Promise<PersonLookup[]>;
  /** Name and real name for a mentioned person, once known. */
  person?(id: string): { displayName: string; fullName: string } | undefined;
  /** Docs that [[ suggests. */
  titles(): { title: string; folder: string }[];
  openLink(link: WikiLink, newTab: boolean): void;
  openComment(id: string): void;
  /** A short label for a linked comment, once known. */
  commentLabel(id: string): string | undefined;
  /** A short label for a linked task ([[task:WEB-12]]), once known. */
  taskLabel?(key: string): string | undefined;
  openTask?(key: string, newTab: boolean): void;
  /** Tasks that [[task: suggests, by key or title. */
  tasks?: ((query: string) => Promise<{ key: string; title: string; detail?: string | undefined }[]>) | undefined;
  /** Charts in the doc's space that [[metric: suggests, by name. */
  metrics?: ((query: string) => Promise<{ name: string; detail?: string | undefined }[]>) | undefined;
  /** Makes a board of a flowchart's boxes and arrows (and opens it). Without it, diagrams have no "Make a board". */
  diagramToBoard?: ((source: string) => Promise<void> | void) | undefined;
  /**
   * Keeps a picture pasted or dropped into the text (or pasted as a data: URL) as a file, and returns its address for
   * `![alt](url)`. Without it, pictures aren't taken: files are ignored and data: URLs stay as they were pasted.
   */
  uploadPicture?(picture: Blob): Promise<string>;
  /** Keeps a video file dropped or pasted into the text, and returns its address for `![[video:url]]`. */
  uploadVideo?(video: Blob): Promise<string>;
  /** Where this person's pointer is in the text, for others to see; null when it leaves. */
  onPointer(pointer: { pos: number; dx: number; dy: number } | null): void;
}

export interface DocEditor {
  view: EditorView;
  setEditable(editable: boolean): void;
  /** Redraws comment chips after their labels load. */
  refreshChips(): void;
  destroy(): void;
}

/**
 * What the editor needs from a doc session: the shared text, everyone's carets (awareness), and whether this person may
 * edit. A live DocSession (the viewer's collab.ts) provides them; so can a local Y.Doc, as on the showcase site.
 */
export interface EditorSession {
  text: Y.Text;
  awareness: Awareness;
  canEdit: boolean;
}

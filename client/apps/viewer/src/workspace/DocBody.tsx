import { createEditor, type DocEditor } from "@pinmeld/docs/editor";
import { type RefObject, useCallback, useEffect, useRef } from "react";
import { boardFromDiagram } from "@/boards/fromDiagram";
import type { DocSession } from "@/docs/collab";
import { loadComment } from "@/docs/doc-view/comments";
import type { Mode } from "@/docs/doc-view/DocHeader";
import { commentChipLabel } from "@/docs/doc-view/docViewText";
import { taskHooks } from "@/docs/doc-view/taskLinks";
import { usePresence } from "@/docs/doc-view/usePresence";
import { createFromLink, type LinkTarget, linkTarget, linkTitles, spaceOf } from "@/docs/links";
import { uploadDocPicture, uploadDocVideo } from "@/docs/pictures";
import { lookupPeople } from "@/lib/api";
import { type DocTree, docPath } from "@/lib/docsApi";
import { useMe } from "@/lib/me";
import { refreshAll } from "@/lib/query";
import { navigate } from "@/lib/router";
import { docMetrics } from "@/metrics/metricsApi";
import { DocReading } from "./DocReading";
import { FormatToolbar } from "./FormatToolbar";

type PersonName = { displayName: string; fullName: string };
type PersonLookup = PersonName & { id: string };

export interface DocBodyProps {
  orgId: string;
  session: DocSession;
  tree: DocTree;
  mode: Mode;
  canEdit: boolean;
  /** Comments the doc links to, for their chips' labels. */
  commentLinks: string[];
  onTag: (tag: string) => void;
  liveCursors: boolean;
  /** People @mentioned in the doc. */
  people: PersonLookup[];
  /** Set to the editor while editing, for the formatting toolbar and the cheat sheet. */
  editorRef: RefObject<DocEditor | null>;
  /** Set to the rendered doc while reading. */
  readingRef: RefObject<HTMLDivElement | null>;
  onGuide: () => void;
}

/**
 * The doc's text: the live editor (with the formatting toolbar) while editing, the same editor read-only while reviewing
 * a locked doc (its Markdown as written), or the reading view.
 */
export function DocBody(props: DocBodyProps) {
  const { orgId, session, tree, mode, canEdit, commentLinks, editorRef } = props;
  const host = useRef<HTMLDivElement>(null);
  // Names for <@id> mentions: those in the doc, plus anyone picked from @ suggestions here.
  const names = useRef(new Map<string, PersonName>());
  for (const p of props.people) names.current.set(p.id.toLowerCase(), p);
  const treeRef = useRef(tree);
  treeRef.current = tree;
  const labels = useRef(new Map<string, string>());

  /** Opens a [[link]]: creates the doc first if it doesn't exist yet (and the user may). */
  const openLink = useCallback(
    async (target: string | null, resolved: LinkTarget | null, newTab: boolean) => {
      let place = resolved && { id: resolved.id, orgId: resolved.orgId };
      if (!place && target && canEdit) {
        place = { id: (await createFromLink(orgId, target, spaceOf(treeRef.current, session.docId))).id, orgId };
        await refreshAll();
      }
      if (!place) return;
      if (newTab) window.open(docPath(place.orgId, place.id), "_blank", "noopener");
      else navigate(docPath(place.orgId, place.id));
    },
    [orgId, canEdit, session.docId],
  );

  // A flowchart in the doc can become a board next to it, for whoever may make boards here.
  const { me } = useMe();
  const boardsOn = me.features.boards && canEdit;
  const chartsOn = me.features.dataSources;
  const diagramToBoard = useCallback(
    async (source: string) => {
      const doc = treeRef.current.docs.find((d) => d.id === session.docId);
      const id = await boardFromDiagram(orgId, treeRef.current, source, {
        title: doc?.title ?? "Diagram",
        folder: doc?.folder ?? "",
        projectId: doc?.projectId ?? null,
      });
      await refreshAll();
      navigate(docPath(orgId, id));
    },
    [orgId, session],
  );

  // Labels for comment chips.
  useEffect(() => {
    for (const id of commentLinks) {
      void loadComment(id).then((c) => {
        labels.current.set(id, commentChipLabel(c));
        editorRef.current?.refreshChips();
      });
    }
  }, [commentLinks, editorRef]);

  // The editor, with others' carets and pointers.
  useEffect(() => {
    if (mode === "read" || !host.current) return;
    const editor = createEditor(host.current, session, {
      titles: () => linkTitles(treeRef.current),
      openLink: (link, newTab) =>
        void openLink(
          link.target,
          linkTarget(treeRef.current, orgId, link, spaceOf(treeRef.current, session.docId)),
          newTab,
        ),
      openComment: (id) => navigate(`/comments/${id}`),
      commentLabel: (id) => labels.current.get(id),
      people: async (q) => {
        const found = await lookupPeople(orgId, q).catch(() => []);
        for (const p of found) names.current.set(p.id.toLowerCase(), p);
        return found;
      },
      person: (id) => names.current.get(id),
      onPointer: (pointer) => session.awareness.setLocalStateField("pointer", pointer),
      ...taskHooks(orgId, () => editorRef.current?.refreshChips()),
      metrics: chartsOn
        ? (q) => docMetrics({ orgId, projectId: spaceOf(treeRef.current, session.docId) }, q)
        : undefined,
      diagramToBoard: boardsOn ? diagramToBoard : undefined,
      uploadPicture: (picture) => uploadDocPicture(session.docId, picture),
      uploadVideo: (video) => uploadDocVideo(session.docId, video),
    });
    editorRef.current = editor;
    return () => {
      session.awareness.setLocalStateField("pointer", null);
      editor.destroy();
      editorRef.current = null;
    };
  }, [mode, session, openLink, orgId, editorRef, boardsOn, chartsOn, diagramToBoard]);

  useEffect(() => editorRef.current?.setEditable(canEdit), [canEdit, editorRef]);

  usePresence(session, editorRef, props.readingRef, mode, props.liveCursors);
  const sharePointer = useCallback(
    (pointer: { pos: number; dx: number; dy: number } | null) =>
      session.awareness.setLocalStateField("pointer", pointer),
    [session],
  );

  if (mode === "read") {
    return (
      <DocReading
        orgId={orgId}
        session={session}
        tree={tree}
        canEdit={canEdit}
        onTag={props.onTag}
        openLink={openLink}
        person={(id) => names.current.get(id)}
        diagramToBoard={boardsOn ? diagramToBoard : undefined}
        rootRef={props.readingRef}
        onPointer={props.liveCursors ? sharePointer : undefined}
      />
    );
  }
  return (
    <>
      {canEdit && <FormatToolbar view={() => editorRef.current?.view} onGuide={props.onGuide} />}
      <div ref={host} className="doc-editor min-h-[50vh]" />
    </>
  );
}

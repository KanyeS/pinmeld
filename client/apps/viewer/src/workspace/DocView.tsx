import type { DocEditor } from "@pinmeld/docs/editor";
import { applyFormat } from "@pinmeld/docs/formatting";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";
import { ErrorText, Loading } from "@/components/Layout";
import { usePageTour } from "@/components/tour/usePageTour";
import { DocSession } from "@/docs/collab";
import { DocHeader, type Mode } from "@/docs/doc-view/DocHeader";
import { DocInfoPanel, useInfoPanelOpen } from "@/docs/doc-view/DocInfoPanel";
import { useDemoPeers } from "@/docs/doc-view/demoPeers";
import { HistoryDialog } from "@/docs/doc-view/HistoryDialog";
import { scrollToPointer } from "@/docs/doc-view/usePresence";
import { useSessionState } from "@/docs/doc-view/useSessionState";
import type { DocTree } from "@/lib/docsApi";
import { useMe } from "@/lib/me";
import { queries } from "@/lib/queries";
import { DocBody } from "./DocBody";
import { MarkdownGuide } from "./MarkdownGuide";

export { loadComment } from "@/docs/doc-view/comments";

/** Links, backlinks and tags are worked out by the server from saved text: refresh them this often. */
const INFO_REFRESH_MS = 15_000;

export interface DocViewProps {
  orgId: string;
  docId: string;
  tree: DocTree;
  onTag: (tag: string) => void;
}

/** One live session per doc view: opened on mount, saved and left on unmount. */
function useDocSession(docId: string, shareAwareness: boolean): DocSession | null {
  const [session, setSession] = useState<DocSession | null>(null);
  useEffect(() => {
    const s = new DocSession(docId);
    s.shareAwareness = shareAwareness;
    setSession(s);
    void s.open();
    return () => {
      void s.close();
    };
  }, [docId, shareAwareness]);
  return session;
}

/**
 * A doc: its header (title, status, tools), its text (live editor or reading view), the panel of links beside it,
 * and the history and cheat-sheet dialogs. The pieces live in doc-view/.
 */
export function DocView({ orgId, docId, tree, onTag }: DocViewProps) {
  const info = useQuery({ ...queries.doc(docId), refetchInterval: INFO_REFRESH_MS });
  // Every doc opens in the reading view; editors switch to editing with the header's Edit button.
  const [mode, setMode] = useState<Mode>("read");
  const [historyOpen, setHistoryOpen] = useState(false);
  const [guideOpen, setGuideOpen] = useState(false);
  const [infoOpen, setInfoOpen] = useInfoPanelOpen();
  // The editor (while editing), shared by the formatting toolbar and the cheat sheet's Insert buttons.
  const editorRef = useRef<DocEditor | null>(null);
  const readingRef = useRef<HTMLDivElement | null>(null);

  const { me } = useMe();
  const liveCursors = me.features.liveCursors;
  const session = useDocSession(docId, liveCursors);

  const snapshot = useSessionState(session);
  usePageTour("docs", !!info.data && !!snapshot?.loaded);
  const canEdit = snapshot?.canEdit ?? false;
  // On a demo server, sample people move about the doc with you (only in this browser).
  useDemoPeers(session, !!me.features.demo && liveCursors && !!snapshot?.loaded);
  // Out of the editor when editing is taken away, except on a locked doc, where it stays open read-only (reviewing);
  // back to editing when it's given back.
  const locked = !!info.data?.isLocked;
  useEffect(() => {
    if (!snapshot?.loaded || mode === "read") return;
    const next = snapshot.canEdit ? "edit" : locked ? "review" : "read";
    if (next !== mode) setMode(next);
  }, [snapshot, mode, locked]);

  if (info.error) {
    return (
      <div className="p-6">
        <ErrorText error={info.error} />
      </div>
    );
  }
  if (!info.data || !session) {
    return (
      <div className="p-6">
        <Loading />
      </div>
    );
  }

  // Close the cheat sheet first, so focus goes back to the editor, then apply to the selection it kept.
  const insertFromGuide =
    mode === "edit" && canEdit
      ? (format: Parameters<typeof applyFormat>[1]) => {
          setGuideOpen(false);
          window.setTimeout(() => {
            const view = editorRef.current?.view;
            if (view) applyFormat(view, format);
          }, 0);
        }
      : undefined;

  return (
    <>
      <main className="min-w-0 px-6 pt-6 pb-10 md:px-10 lg:px-16">
        <div className="mx-auto max-w-3xl">
          <DocHeader
            orgId={orgId}
            info={info.data}
            tree={tree}
            session={session}
            mode={mode}
            setMode={setMode}
            canEdit={canEdit}
            onHistory={() => setHistoryOpen(true)}
            onGuide={() => setGuideOpen(true)}
            infoOpen={infoOpen}
            setInfoOpen={setInfoOpen}
            onTag={onTag}
            onFollow={
              liveCursors
                ? (peerId) =>
                    scrollToPointer(session, { view: editorRef.current?.view, reading: readingRef.current }, peerId)
                : undefined
            }
          />
          {snapshot?.loaded && snapshot.status === "closed" && snapshot.error && (
            <ErrorText error={new Error(snapshot.error)} />
          )}
          {snapshot?.loaded ? (
            <DocBody
              orgId={orgId}
              session={session}
              tree={tree}
              mode={mode}
              canEdit={canEdit}
              commentLinks={info.data.commentLinks}
              onTag={onTag}
              liveCursors={liveCursors}
              people={info.data.people ?? []}
              editorRef={editorRef}
              readingRef={readingRef}
              onGuide={() => setGuideOpen(true)}
            />
          ) : snapshot?.status === "offline" ? (
            <ErrorText error={new Error(snapshot.error || "Can't reach the server. Retrying…")} />
          ) : (
            <Loading />
          )}
        </div>
      </main>
      <DocInfoPanel orgId={orgId} info={info.data} session={session} open={infoOpen} />
      <HistoryDialog
        docId={docId}
        session={session}
        canEdit={canEdit}
        open={historyOpen}
        onOpenChange={setHistoryOpen}
      />
      <MarkdownGuide open={guideOpen} onOpenChange={setGuideOpen} onInsert={insertFromGuide} />
    </>
  );
}

import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@pinmeld/ui/components/dropdown-menu";
import { useQuery } from "@tanstack/react-query";
import {
  Braces,
  Building2,
  Download,
  FileCode,
  FileDown,
  Film,
  History,
  Image,
  MoreHorizontal,
  PenTool,
  Printer,
  Shapes,
  Trash2,
} from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { ConfirmButton } from "@/components/ConfirmButton";
import { ErrorText, Loading } from "@/components/Layout";
import { usePageTour } from "@/components/tour/usePageTour";
import { DocSession } from "@/docs/collab";
import { CopyMenuItems, canCopy, TemplateBadge, useTemplateToggle } from "@/docs/doc-view/CopyActions";
import { PeopleHere, SaveStatus, TitleRow } from "@/docs/doc-view/DocHeader";
import { OrgShareButton } from "@/docs/doc-view/OrgShareDialog";
import { useSessionState } from "@/docs/doc-view/useSessionState";
import { spaceOf, summaryDocs } from "@/docs/links";
import { type DocInfo, type DocTree, docsApi } from "@/lib/docsApi";
import { useMe } from "@/lib/me";
import { queries } from "@/lib/queries";
import { navigate } from "@/lib/router";
import { useDocVisit } from "../docs/DocActivity";
import { BoardCanvas } from "./BoardCanvas";
import { BoardHistory } from "./BoardHistory";
import { type BoardExportFormat, exportBoard } from "./boardExport";
import { summaryMarkdown } from "./boardSummary";

/** Links and backlinks are worked out by the server from saved summaries: refresh the details this often. */
const INFO_REFRESH_MS = 15_000;

/**
 * A board: a canvas of doc cards, notes, pictures, links and columns, co-edited live like a doc (the same hub, the same
 * access and sharing). Its summary, saved with each snapshot, links the docs on it, so they list the board in their
 * backlinks.
 */
export function BoardView({ orgId, docId, tree }: { orgId: string; docId: string; tree: DocTree }) {
  const info = useQuery({ ...queries.doc(docId), refetchInterval: INFO_REFRESH_MS });
  useDocVisit(docId); // counts in the doc's activity, shown on the graph
  const { me } = useMe();
  const liveCursors = me.features.liveCursors;
  const treeRef = useRef(tree);
  treeRef.current = tree;

  const [session, setSession] = useState<DocSession | null>(null);
  useEffect(() => {
    const s = new DocSession(docId);
    s.shareAwareness = liveCursors;
    // Links in the summary are written as this organisation's docs are named now, so they follow renames.
    s.markdown = () => summaryMarkdown(s.doc, summaryDocs(treeRef.current, spaceOf(treeRef.current, docId)));
    setSession(s);
    void s.open();
    return () => {
      void s.close();
    };
  }, [docId, liveCursors]);

  const state = useSessionState(session);
  usePageTour("board", !!info.data && !!state?.loaded);
  const canEdit = state?.canEdit ?? false;
  const [error, setError] = useState<Error | null>(null);
  const follow = useRef<((peerId: string) => void) | null>(null);
  const [historyOpen, setHistoryOpen] = useState(false);

  if (info.error)
    return (
      <div className="p-6 xl:col-span-2">
        <ErrorText error={info.error} />
      </div>
    );
  if (!info.data || !session)
    return (
      <div className="p-6 xl:col-span-2">
        <Loading />
      </div>
    );

  const runExport = async (format: BoardExportFormat) => {
    setError(null);
    try {
      await exportBoard(format, { orgId, boardId: docId, title: info.data.title, doc: session.doc, tree });
    } catch (e) {
      setError(new Error(`Couldn't export the board: ${(e as Error).message}`));
    }
  };

  const remove = async () => {
    try {
      await docsApi.delete(info.data.id, info.data.version);
      navigate(`/orgs/${orgId}/docs`);
    } catch (e) {
      setError(e as Error);
    }
  };

  return (
    <main className="board-page">
      <header className="board-header">
        <div className="min-w-0 flex-1 [&_.doc-title-input]:text-xl [&>div]:mt-0">
          <TitleRow info={info.data} canEdit={canEdit && !!info.data.canManage} onError={setError} />
        </div>
        {info.data.sharedFrom && (
          <Badge
            variant="outline"
            title={`This board belongs to ${info.data.sharedFrom.name}, which shares it with this organisation.`}
          >
            <Building2 data-icon="inline-start" />
            Shared from {info.data.sharedFrom.name}
          </Badge>
        )}
        <SaveStatus status={state?.status ?? "connecting"} canEdit={canEdit} />
        <PeopleHere
          peers={state?.peers ?? []}
          onFollow={liveCursors ? (peerId) => follow.current?.(peerId) : undefined}
        />
        <Button variant="ghost" size="sm" onClick={() => setHistoryOpen(true)} data-tour="history">
          <History data-icon="inline-start" />
          History
        </Button>
        <DropdownMenu>
          <DropdownMenuTrigger
            disabled={!state?.loaded}
            render={<Button variant="ghost" size="sm" title="Export the board" data-tour="export" />}
          >
            <Download data-icon="inline-start" />
            Export
          </DropdownMenuTrigger>
          <DropdownMenuContent className="min-w-60">
            <DropdownMenuItem onClick={() => void runExport("png")}>
              <Image />
              Picture (.png)
            </DropdownMenuItem>
            <DropdownMenuItem onClick={() => void runExport("svg")}>
              <Shapes />
              Picture, scalable (.svg)
            </DropdownMenuItem>
            <DropdownMenuItem onClick={() => void runExport("gif")}>
              <Film />
              Animation, step by step (.gif)
            </DropdownMenuItem>
            <DropdownMenuItem onClick={() => void runExport("pdf")}>
              <Printer />
              PDF (print)
            </DropdownMenuItem>
            <DropdownMenuSeparator />
            <DropdownMenuItem onClick={() => void runExport("markdown")}>
              <FileDown />
              Outline (.md)
            </DropdownMenuItem>
            <DropdownMenuItem onClick={() => void runExport("html")}>
              <FileCode />
              Web page (.html)
            </DropdownMenuItem>
            <DropdownMenuItem onClick={() => void runExport("json")}>
              <Braces />
              Everything (.json)
            </DropdownMenuItem>
            <DropdownMenuItem onClick={() => void runExport("excalidraw")}>
              <PenTool />
              Excalidraw (.excalidraw)
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
        {info.data.isTemplate && <TemplateBadge />}
        {canCopy(info.data.kind) && info.data.canManage && (
          <BoardMore info={info.data} tree={tree} onError={setError} />
        )}
        <OrgShareButton info={info.data} />
        {info.data.canManage && (
          <ConfirmButton
            title={`Delete "${info.data.title}"?`}
            description="Anyone with it open loses it. The docs on it stay where they are. You can restore the board from Deleted docs at the bottom of the sidebar."
            confirmLabel="Delete board"
            onConfirm={() => void remove()}
          >
            <Trash2 />
          </ConfirmButton>
        )}
      </header>
      <ErrorText error={error} />
      {state?.loaded && state.status === "closed" && state.error && (
        <div className="px-6 pt-4">
          <ErrorText error={new Error(state.error)} />
        </div>
      )}
      {state?.loaded ? (
        <BoardCanvas
          orgId={orgId}
          boardId={docId}
          session={session}
          tree={tree}
          canEdit={canEdit}
          liveCursors={liveCursors}
          followRef={follow}
        />
      ) : state?.status === "offline" || state?.status === "closed" ? (
        <div className="p-6">
          <ErrorText error={new Error(state.error || "Can't reach the server. Retrying…")} />
        </div>
      ) : (
        <div className="p-6">
          <Loading />
        </div>
      )}
      <BoardHistory
        orgId={orgId}
        boardId={docId}
        tree={tree}
        doc={session.doc}
        canEdit={canEdit}
        open={historyOpen}
        onOpenChange={setHistoryOpen}
      />
    </main>
  );
}

/** The board's More menu: Duplicate, and using it as a template (with its warning). */
function BoardMore({ info, tree, onError }: { info: DocInfo; tree: DocTree; onError: (e: Error | null) => void }) {
  const template = useTemplateToggle(info, onError);
  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger
          render={<Button variant="ghost" size="icon" className="size-8" title="More" aria-label="More" />}
        >
          <MoreHorizontal />
        </DropdownMenuTrigger>
        <DropdownMenuContent className="min-w-56">
          <CopyMenuItems info={info} tree={tree} onError={onError} onToggleTemplate={template.toggle} />
        </DropdownMenuContent>
      </DropdownMenu>
      {template.dialog}
    </>
  );
}

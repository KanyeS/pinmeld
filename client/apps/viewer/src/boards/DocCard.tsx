import { createEditor } from "@pinmeld/docs/editor";
import { renderMarkdown } from "@pinmeld/docs/reading";
import { cn } from "@pinmeld/ui/lib/utils";
import type { NodeProps } from "@xyflow/react";
import { ExternalLink, Maximize2, Minimize2 } from "lucide-react";
import { useEffect, useMemo, useRef, useState } from "react";
import { DocIcon } from "@/components/docIcons";
import { DocSession } from "@/docs/collab";
import { taskHooks } from "@/docs/doc-view/taskLinks";
import { linkTarget, linkTitles, spaceOf } from "@/docs/links";
import { KanbanOnBoard } from "@/kanban/KanbanOnBoard";
import type { Task } from "@/kanban/kanbanModel";
import { lookupPeople } from "@/lib/api";
import { docPath } from "@/lib/docsApi";
import { navigate } from "@/lib/router";
import type { BoardDoc } from "./boardApi";
import { useBoard } from "./boardContext";
import { addCard, CARD_SIZES, EXPANDED_DOC_SIZE, KANBAN_CARD_SIZE, updateCard } from "./boardModel";
import type { DocCard } from "./boardTypes";
import { CardButton, type CardNode, Frame } from "./cardFrame";

/** A doc on a board: its title and text, edited in place. */

/* ------------------------------------------------------------------ doc cards */

export function DocCardNode({ id, data, selected }: NodeProps<CardNode>) {
  const card = data.card as DocCard;
  const { doc, docs, docsLoaded, canEdit, openDoc, tree, orgId } = useBoard();
  const info = docs.get(card.docId);
  const isKanban = info?.kind === "kanban";
  const expanded = !!card.expanded && !!info && (info.kind === "doc" || isKanban);
  const big = isKanban ? KANBAN_CARD_SIZE : EXPANDED_DOC_SIZE;

  const toggle = () =>
    updateCard(doc, id, {
      expanded: expanded ? undefined : true,
      ...(expanded
        ? { w: CARD_SIZES.doc.w, h: CARD_SIZES.doc.h }
        : { w: Math.max(card.w, big.w), h: Math.max(card.h, big.h) }),
    });

  // A task opened from the kanban, pinned beside it.
  const pinTask = (task: Task) =>
    addCard(
      doc,
      { x: card.x + card.w + 24, y: card.y },
      { type: "task", kanbanId: card.docId, taskId: task.id, key: task.key },
    );

  const preview = useMemo(
    () =>
      info?.excerpt
        ? renderMarkdown(info.excerpt, {
            doc: (link) => {
              const target = linkTarget(tree, orgId, link, spaceOf(tree, card.docId!));
              return target ? { href: docPath(target.orgId, target.id), elsewhere: target.elsewhere } : null;
            },
          })
        : "",
    [info?.excerpt, tree, orgId, card.docId],
  );

  if (!info) {
    return (
      <Frame id={id} selected={selected} className="board-doc-card">
        <div className="p-3 text-sm text-muted-foreground">
          {docsLoaded ? "This doc was deleted, or you can't open it." : "Loading…"}
        </div>
      </Frame>
    );
  }

  return (
    <Frame
      id={id}
      selected={selected}
      minWidth={expanded ? 320 : 160}
      minHeight={expanded ? 240 : 80}
      className={cn("board-doc-card", expanded && "board-doc-card-open")}
      style={expanded ? { height: "100%" } : undefined}
    >
      <div className={cn("board-card-header", expanded && "board-drag")}>
        <DocIcon
          icon={info.icon}
          kind={info.kind}
          color={info.color}
          className={cn("size-4 shrink-0", !info.color && "text-muted-foreground")}
        />
        <button
          type="button"
          className="nodrag min-w-0 flex-1 truncate text-left font-medium hover:underline"
          title={info.folder ? `${info.folder}/${info.title}` : info.title}
          onClick={(e) => openDoc(info.id, e.metaKey || e.ctrlKey)}
        >
          {info.title}
        </button>
        {(info.kind === "doc" || isKanban) && (
          <CardButton
            title={
              isKanban ? (expanded ? "Show less" : "Show its columns here") : expanded ? "Show a preview" : "Edit here"
            }
            onClick={toggle}
            disabled={!canEdit && !expanded}
          >
            {expanded ? <Minimize2 /> : <Maximize2 />}
          </CardButton>
        )}
        <CardButton title="Open the doc" onClick={() => openDoc(info.id)}>
          <ExternalLink />
        </CardButton>
      </div>
      <DocCardBody
        info={info}
        expanded={expanded}
        preview={preview}
        canEdit={canEdit}
        onToggle={toggle}
        onPin={canEdit ? pinTask : undefined}
      />
    </Frame>
  );
}

/** Under a doc card's header: its live editor or kanban, or a preview. */
function DocCardBody({
  info,
  expanded,
  preview,
  canEdit,
  onToggle,
  onPin,
}: {
  info: BoardDoc;
  expanded: boolean;
  preview: string;
  canEdit: boolean;
  onToggle: () => void;
  onPin?: ((task: Task) => void) | undefined;
}) {
  const { orgId, tree } = useBoard();
  return (
    <>
      {expanded && info.kind === "kanban" ? (
        <KanbanOnBoard orgId={orgId} kanbanId={info.id} tree={tree} pinTask={onPin} />
      ) : expanded ? (
        <CardEditor docId={info.id} />
      ) : info.kind === "kanban" ? (
        <button
          type="button"
          className="nodrag px-3 pb-3 text-left text-sm text-muted-foreground hover:text-foreground"
          onClick={onToggle}
        >
          A kanban. Show its columns here, to move its tasks along.
        </button>
      ) : info.kind === "board" ? (
        <p className="px-3 pb-3 text-sm text-muted-foreground">A board. Open it to see its cards.</p>
      ) : preview ? (
        <div
          className="doc-reading board-doc-preview"
          onDoubleClick={() => canEdit && onToggle()}
          // biome-ignore lint/security/noDangerouslySetInnerHtml: rendered by the docs package, which escapes HTML
          dangerouslySetInnerHTML={{ __html: preview }}
        />
      ) : (
        <p className="px-3 pb-3 text-sm text-muted-foreground" onDoubleClick={() => canEdit && onToggle()}>
          Empty.{canEdit && " Double-click to write."}
        </p>
      )}
    </>
  );
}

/** The doc's live editor, inside its card: the same editor and the same copy as the doc's own page. */
function CardEditor({ docId }: { docId: string }) {
  const host = useRef<HTMLDivElement>(null);
  const { tree, orgId, measured } = useBoard();
  const treeRef = useRef(tree);
  treeRef.current = tree;
  // Read through refs, so the editor (and its live session) is made once per doc, not again on every board render.
  const measuredRef = useRef(measured);
  measuredRef.current = measured;
  const [status, setStatus] = useState("Connecting…");

  useEffect(() => {
    const session = new DocSession(docId);
    let editor: ReturnType<typeof createEditor> | null = null;
    const mount = () => {
      if (!session.loaded || editor || !host.current) return;
      setStatus("");
      editor = createEditor(host.current, session, {
        titles: () => linkTitles(treeRef.current),
        openLink: (link, newTab) => {
          const target = linkTarget(treeRef.current, orgId, link, spaceOf(treeRef.current, docId));
          if (!target) return;
          if (newTab) window.open(docPath(target.orgId, target.id), "_blank", "noopener");
          else navigate(docPath(target.orgId, target.id));
        },
        openComment: (id) => navigate(`/comments/${id}`),
        commentLabel: () => undefined,
        people: (q) => lookupPeople(orgId, q).catch(() => []),
        person: () => undefined,
        onPointer: () => undefined,
        ...taskHooks(orgId, () => editor?.refreshChips()),
      });
      measuredRef.current();
    };
    const off = session.subscribe(() => {
      if (session.status === "offline") setStatus(session.error || "Can't reach the server. Retrying…");
      mount();
      editor?.setEditable(session.canEdit);
    });
    void session.open().then(mount);
    return () => {
      off();
      editor?.destroy();
      void session.close();
    };
  }, [docId, orgId]);

  return (
    <div className="board-doc-editor nodrag nowheel nopan">
      {status && <p className="p-3 text-sm text-muted-foreground">{status}</p>}
      <div ref={host} className="doc-editor h-full" />
    </div>
  );
}

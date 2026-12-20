import { figmaFrameOf } from "@pinmeld/docs/docMarkdown";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { Handle, type Node, type NodeProps, Position } from "@xyflow/react";
import { ExternalLink, ImageOff, MessageSquare, Palette, Pencil, SquareKanban } from "lucide-react";
import { useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import type * as Y from "yjs";
import { loadFigmaFrame } from "@/docs/doc-view/figmaEmbeds";
import { taskHref } from "@/docs/doc-view/taskLinks";
import { spaceOf } from "@/docs/links";
import type { Task } from "@/kanban/kanbanModel";
import { Avatars } from "@/kanban/pickers";
import { DueChip, PriorityIcon, TypeIcon } from "@/kanban/TaskCard";
import { kanbanQueries } from "@/lib/kanbanApi";
import { navigate } from "@/lib/router";
import { useChartComments } from "@/metrics/ChartComments";
import { readView } from "@/metrics/chartModel";
import { MetricChart } from "@/metrics/MetricChart";
import { MetricEditor } from "@/metrics/MetricEditor";
import { metricQueries, RANGES, rangeName } from "@/metrics/metricsApi";
import { useBoard } from "./boardContext";
import { LOCAL, NOTE_COLORS, updateCard } from "./boardModel";
import { useBoardRange } from "./boardRange";
import type { ChartCard, ColumnCard, ImageCard, LinkCard, NoteCard, TaskCard } from "./boardTypes";
import { CardButton, type CardNode, Frame } from "./cardFrame";
import { DocCardNode } from "./DocCard";
import { setText, shiftPosition } from "./noteText";
import { TableCardNode } from "./TableCard";

/** A comment linked from a doc on the board: drawn beside the doc, not stored on the board. */
export type CommentNode = Node<{ annotationId: string; label: string; status?: string }, "comment">;

export type BoardNode = CardNode | CommentNode;

/* ------------------------------------------------------------------ notes */

/** A note's text, kept in step with the shared Y.Text; others' typing keeps this person's caret in place. */
export function useSharedText(text: Y.Text, area: React.RefObject<HTMLTextAreaElement | null>) {
  const [value, setValue] = useState(() => text.toString());
  const caret = useRef<[number, number] | null>(null);
  useEffect(() => {
    const onChange = (event: Y.YTextEvent) => {
      const el = area.current;
      if (el && document.activeElement === el && event.transaction.origin !== LOCAL) {
        caret.current = [
          shiftPosition(el.selectionStart, event.delta as never),
          shiftPosition(el.selectionEnd, event.delta as never),
        ];
      }
      setValue(text.toString());
    };
    text.observe(onChange);
    setValue(text.toString());
    return () => text.unobserve(onChange);
  }, [text, area]);
  useLayoutEffect(() => {
    if (caret.current && area.current) {
      area.current.setSelectionRange(...caret.current);
      caret.current = null;
    }
  });
  return value;
}

export function NoteCardNode({ id, data, selected }: NodeProps<CardNode>) {
  const card = data.card as NoteCard;
  const { doc, canEdit } = useBoard();
  const area = useRef<HTMLTextAreaElement>(null);
  const value = useSharedText(card.text, area);
  const [editing, setEditing] = useState(false);
  const [picking, setPicking] = useState(false);

  useEffect(() => {
    if (editing) area.current?.focus();
  }, [editing]);

  return (
    <Frame id={id} selected={selected} className="board-note" style={{ background: card.color ?? NOTE_COLORS[0] }}>
      {canEdit && selected && (
        <div className="board-note-tools nodrag">
          <CardButton title="Colour" onClick={() => setPicking((p) => !p)}>
            <Palette />
          </CardButton>
          {picking &&
            NOTE_COLORS.map((c) => (
              <button
                key={c}
                type="button"
                className={cn("size-5 rounded-full border", c === card.color && "ring-2 ring-primary")}
                style={{ background: c }}
                aria-label={`Colour ${c}`}
                onClick={() => {
                  updateCard(doc, id, { color: c });
                  setPicking(false);
                }}
              />
            ))}
        </div>
      )}
      {editing && canEdit ? (
        <textarea
          ref={area}
          className="board-note-text nodrag nowheel"
          value={value}
          placeholder="Write a note"
          aria-label="Note"
          onChange={(e) => setText(card.text, e.target.value)}
          onBlur={() => setEditing(false)}
          onKeyDown={(e) => {
            e.stopPropagation(); // Backspace and Delete edit the note, not the board
            if (e.key === "Escape") e.currentTarget.blur();
          }}
        />
      ) : (
        <div
          className={cn("board-note-text", !value && "text-black/40")}
          onDoubleClick={() => canEdit && setEditing(true)}
        >
          {value || (canEdit ? "Double-click to write" : "")}
        </div>
      )}
    </Frame>
  );
}

/* ------------------------------------------------------------------ images and links */

export function ImageCardNode({ id, data, selected }: NodeProps<CardNode>) {
  const card = data.card as ImageCard;
  const { boardId } = useBoard();
  // The picture can be gone: an admin may have deleted it on the Storage page to free space.
  const [missing, setMissing] = useState(false);
  return (
    <Frame id={id} selected={selected} minWidth={80} minHeight={60} className="board-image" style={{ height: "100%" }}>
      {missing ? (
        <div className="flex size-full flex-col items-center justify-center gap-1 rounded-[inherit] bg-black/5 p-2 text-center text-xs text-black/50">
          <ImageOff className="size-5" />
          Picture removed to free storage
        </div>
      ) : (
        <img
          src={`/api/boards/${boardId}/media/${card.mediaId}`}
          alt={card.alt ?? ""}
          draggable={false}
          onError={() => setMissing(true)}
          className="size-full rounded-[inherit] object-contain"
        />
      )}
    </Frame>
  );
}

/** Only http(s) links are opened or shown. */
export function safeHttpUrl(url: string | undefined): string | null {
  if (!url) return null;
  try {
    const parsed = new URL(url);
    return parsed.protocol === "https:" || parsed.protocol === "http:" ? parsed.href : null;
  } catch {
    return null;
  }
}

/**
 * A link to a Figma frame shows the frame, from a product the person can see that has it linked (else it's an ordinary
 * link card). Pinmeld's own picture, so it shows even without access to the file in Figma.
 */
function useFigmaFrame(url: string) {
  const { orgId, boardId, tree } = useBoard();
  const ref = figmaFrameOf(url);
  return useQuery({
    queryKey: ["figma-frame", orgId, boardId, ref?.fileKey, ref?.nodeId],
    queryFn: () => loadFigmaFrame(orgId, ref!.fileKey, ref!.nodeId, spaceOf(tree, boardId)),
    enabled: ref !== null,
    staleTime: 5 * 60_000,
  }).data;
}

export function LinkCardNode({ id, data, selected }: NodeProps<CardNode>) {
  const card = data.card as LinkCard;
  const frame = useFigmaFrame(card.url);
  if (frame) {
    return (
      <Frame id={id} selected={selected} className="board-link board-figma">
        <img src={frame.frame.imageUrl} alt={frame.frame.name} draggable={false} className="board-figma-image" />
        <div className="p-3">
          <a
            href={frame.frame.figmaUrl}
            target="_blank"
            rel="noopener noreferrer"
            className="nodrag line-clamp-2 font-medium hover:underline"
          >
            {frame.frame.name}
          </a>
          <p className="mt-1 flex items-center gap-1 truncate text-xs text-muted-foreground">
            <ExternalLink className="size-3 shrink-0" />
            {frame.fileName} · Figma
          </p>
        </div>
      </Frame>
    );
  }
  const href = safeHttpUrl(card.url);
  const image = safeHttpUrl(card.image);
  const host = href ? new URL(href).host : card.url;
  return (
    <Frame id={id} selected={selected} className="board-link">
      {image && <img src={image} alt="" draggable={false} className="board-link-image" referrerPolicy="no-referrer" />}
      <div className="p-3">
        <a
          href={href ?? undefined}
          target="_blank"
          rel="noopener noreferrer nofollow"
          className="nodrag line-clamp-2 font-medium hover:underline"
        >
          {card.title || host}
        </a>
        {card.description && <p className="mt-1 line-clamp-3 text-sm text-muted-foreground">{card.description}</p>}
        <p className="mt-1 flex items-center gap-1 truncate text-xs text-muted-foreground">
          <ExternalLink className="size-3 shrink-0" />
          {host}
        </p>
      </div>
    </Frame>
  );
}

/* ------------------------------------------------------------------ columns */

export function ColumnCardNode({ id, data, selected }: NodeProps<CardNode>) {
  const card = data.card as ColumnCard;
  const { doc, canEdit } = useBoard();
  const [title, setTitle] = useState(card.title);
  useEffect(() => setTitle(card.title), [card.title]);
  const save = () => {
    const next = title.trim() || "Column";
    setTitle(next);
    if (next !== card.title) updateCard(doc, id, { title: next });
  };
  return (
    <Frame
      id={id}
      selected={selected}
      minWidth={200}
      minHeight={120}
      className="board-column"
      style={{ height: "100%" }}
    >
      <input
        className="board-column-title nodrag"
        value={title}
        disabled={!canEdit}
        aria-label="Column title"
        maxLength={200}
        onChange={(e) => setTitle(e.target.value)}
        onBlur={save}
        onKeyDown={(e) => {
          e.stopPropagation();
          if (e.key === "Enter" || e.key === "Escape") e.currentTarget.blur();
        }}
      />
    </Frame>
  );
}

/* ------------------------------------------------------------------ tasks pinned from a kanban */

export function TaskCardNode({ id, data, selected }: NodeProps<CardNode>) {
  const card = data.card as TaskCard;
  const tasks = useQuery(kanbanQueries.boardTasks(card.kanbanId));
  const task = tasks.data?.find((t) => t.taskId === card.taskId);
  const people = useMemo(() => new Map((task?.assignees ?? []).map((p) => [p.id, p])), [task]);
  if (!task) {
    return (
      <Frame id={id} selected={selected} className="board-task-card">
        <p className="p-3 text-sm text-muted-foreground">
          {tasks.isFetched || tasks.error
            ? `${card.key || "This task"} was deleted, or you can't open its kanban.`
            : "Loading…"}
        </p>
      </Frame>
    );
  }
  const done = task.category === "done";
  return (
    <Frame id={id} selected={selected} minWidth={180} minHeight={70} className="board-task-card">
      <div
        className="flex h-full flex-col"
        onDoubleClick={() => navigate(taskHref(task))}
        title="Double-click to open it on its kanban"
      >
        <div className={cn("kanban-card", done && "kanban-card-done")}>
          <div className="kanban-card-title">{task.title}</div>
          <div className="kanban-card-foot">
            <TypeIcon type={task.type as Task["type"]} />
            <button
              type="button"
              className={cn("nodrag kanban-key hover:underline", done && "line-through")}
              onClick={() => navigate(taskHref(task))}
            >
              {task.key}
            </button>
            <span className="kanban-due">{task.column}</span>
            <span className="flex-1" />
            {task.due && <DueChip due={task.due} done={done} />}
            <PriorityIcon priority={task.priority as Task["priority"]} />
            <Avatars ids={task.assignees.map((a) => a.id)} people={people} size={20} />
          </div>
        </div>
        <div className="board-task-card-kanban">
          <SquareKanban className="size-3" /> {task.kanbanTitle}
        </div>
      </div>
    </Frame>
  );
}

/* ------------------------------------------------------------------ charts of metrics */

export function ChartCardNode({ id, data, selected }: NodeProps<CardNode>) {
  const card = data.card as ChartCard;
  const { doc, canEdit, orgId, tree, boardId } = useBoard();
  const boardRange = useBoardRange(doc);
  const range = card.range ?? boardRange;
  const metric = useQuery(metricQueries.metric(card.metricId));
  const result = useQuery({ ...metricQueries.result(card.metricId, range), enabled: metric.isSuccess });
  const [editing, setEditing] = useState(false);
  const view = useMemo(() => readView(metric.data?.view), [metric.data?.view]);
  const { comments, popover } = useChartComments(metric.data?.id, !!metric.data?.canEdit);

  return (
    <Frame id={id} selected={selected} minWidth={220} minHeight={140}>
      <div className="flex h-full flex-col gap-2 p-3">
        <div className="flex items-center gap-2">
          <span className="min-w-0 flex-1 truncate text-sm font-medium" title={metric.data?.description ?? undefined}>
            {metric.data?.name ?? (metric.isError ? "Chart" : "Loading…")}
          </span>
          {canEdit ? (
            <select
              className="nodrag rounded border-none bg-transparent text-xs text-muted-foreground hover:bg-muted"
              value={card.range ?? ""}
              title="The time this chart shows"
              onChange={(e) => updateCard(doc, id, { range: e.target.value || undefined })}
            >
              <option value="">{rangeName(boardRange)} (board)</option>
              {RANGES.map((r) => (
                <option key={r} value={r}>
                  {rangeName(r)}
                </option>
              ))}
            </select>
          ) : (
            <span className="text-xs text-muted-foreground">{rangeName(range)}</span>
          )}
          {canEdit && metric.data?.canEdit && (
            <button
              type="button"
              className="nodrag rounded p-1 text-muted-foreground hover:bg-muted hover:text-foreground"
              title="Change the chart"
              onClick={() => setEditing(true)}
            >
              <Pencil className="size-3.5" />
            </button>
          )}
        </div>
        <div className="min-h-0 flex-1">
          {metric.isError ? (
            <p className="text-sm text-muted-foreground">This chart was deleted, or you can't see it.</p>
          ) : result.data ? (
            <MetricChart result={result.data} view={view} comments={comments} />
          ) : result.error ? (
            <p className="text-sm text-destructive">{result.error.message}</p>
          ) : (
            <p className="text-sm text-muted-foreground">Loading…</p>
          )}
        </div>
      </div>
      {popover}
      {editing && metric.data && (
        <MetricEditor
          space={{ orgId, projectId: spaceOf(tree, boardId) }}
          metric={metric.data}
          open={editing}
          onOpenChange={setEditing}
          onSaved={() => void result.refetch()}
        />
      )}
    </Frame>
  );
}

/* ------------------------------------------------------------------ comments linked from docs */

export function CommentNodeView({ data }: NodeProps<CommentNode>) {
  return (
    <div className={cn("board-comment", data.status === "Resolved" && "opacity-60")} title="Page comment">
      <Handle type="target" position={Position.Left} className="board-handle" isConnectable={false} />
      <MessageSquare className="size-3.5 shrink-0 text-amber-500" />
      <button
        type="button"
        className="nodrag min-w-0 flex-1 truncate text-left hover:underline"
        onClick={() => navigate(`/comments/${data.annotationId}`)}
      >
        {data.label}
      </button>
    </div>
  );
}

export const nodeTypes = {
  doc: DocCardNode,
  note: NoteCardNode,
  image: ImageCardNode,
  link: LinkCardNode,
  column: ColumnCardNode,
  task: TaskCardNode,
  chart: ChartCardNode,
  table: TableCardNode,
  comment: CommentNodeView,
};

import type { MetricCommentResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { Textarea } from "@pinmeld/ui/components/textarea";
import { queryOptions, useMutation, useQuery } from "@tanstack/react-query";
import { CheckCircle2, RotateCcw, Trash2, X } from "lucide-react";
import { type ReactNode, useEffect, useMemo, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { ErrorText } from "@/components/Layout";
import { api } from "@/lib/api";
import { timeAgo } from "@/lib/format";
import { queryClient } from "@/lib/query";
import { formatTime } from "./chartModel";
import type { ChartComments, ChartPin } from "./MetricChart";

export type MetricComment = MetricCommentResponse;

export const commentQueries = {
  list: (metricId: string) =>
    queryOptions({
      queryKey: ["metric", metricId, "comments"],
      queryFn: () => api.get("/api/metrics/{id}/comments", { params: { path: { id: metricId } } }),
      staleTime: 30_000,
      refetchInterval: 60_000,
    }),
};

const refresh = (metricId: string) => queryClient.invalidateQueries({ queryKey: ["metric", metricId, "comments"] });

/** Threads: each first comment with its replies, oldest first. */
export function threadsOf(comments: MetricComment[]): { root: MetricComment; replies: MetricComment[] }[] {
  const replies = new Map<string, MetricComment[]>();
  for (const c of comments) if (c.parentId) replies.set(c.parentId, [...(replies.get(c.parentId) ?? []), c]);
  return comments.filter((c) => !c.parentId).map((root) => ({ root, replies: replies.get(root.id) ?? [] }));
}

/** The dots a chart draws for the threads. */
export function pinsOf(comments: MetricComment[]): ChartPin[] {
  return threadsOf(comments).map(({ root, replies }) => ({
    id: root.id,
    time: Date.parse(root.time),
    series: root.series ?? null,
    count: 1 + replies.length,
    resolved: !!root.resolvedAt,
    preview: `${root.author.displayName}: ${root.text}${replies.length ? ` (+${replies.length})` : ""}`,
  }));
}

type Open =
  | { kind: "new"; time: number; series: string | null; x: number; y: number }
  | { kind: "thread"; id: string; x: number; y: number };

/**
 * Comments on a metric's chart: the dots for `MetricChart`'s `comments`, and the popover that shows a thread or takes a
 * new comment (put `popover` next to the chart). People who can't comment see the threads only.
 */
export function useChartComments(
  metricId: string | undefined,
  canComment: boolean,
): { comments?: ChartComments; popover: ReactNode } {
  const list = useQuery({ ...commentQueries.list(metricId ?? ""), enabled: !!metricId });
  const [open, setOpen] = useState<Open | null>(null);
  const pins = useMemo(() => pinsOf(list.data ?? []), [list.data]);
  if (!metricId) return { popover: null };
  const comments: ChartComments = {
    pins,
    onOpen: (pin, at) => setOpen({ kind: "thread", id: pin.id, ...at }),
    onPick: canComment ? (point, at) => setOpen({ kind: "new", ...point, ...at }) : undefined,
  };
  const thread = open?.kind === "thread" ? threadsOf(list.data ?? []).find((t) => t.root.id === open.id) : undefined;
  const popover = open && (open.kind === "new" || thread) && (
    <Popover at={open} onClose={() => setOpen(null)}>
      {open.kind === "new" ? (
        <NewComment metricId={metricId} time={open.time} series={open.series} onDone={() => setOpen(null)} />
      ) : (
        thread && <Thread metricId={metricId} {...thread} canComment={canComment} onGone={() => setOpen(null)} />
      )}
    </Popover>
  );
  return { comments, popover };
}

/** Floats by the point clicked, above everything (boards scale their cards, so it's put on the page itself). */
function Popover({
  at,
  onClose,
  children,
}: {
  at: { x: number; y: number };
  onClose: () => void;
  children: ReactNode;
}) {
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const away = (e: PointerEvent) => {
      if (ref.current && !ref.current.contains(e.target as Node)) onClose();
    };
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    // After this click: it's the one that opened it.
    const t = setTimeout(() => document.addEventListener("pointerdown", away));
    document.addEventListener("keydown", onKey);
    return () => {
      clearTimeout(t);
      document.removeEventListener("pointerdown", away);
      document.removeEventListener("keydown", onKey);
    };
  }, [onClose]);
  const width = 320;
  const left = Math.max(8, Math.min(at.x + 8, window.innerWidth - width - 8));
  const top = Math.max(8, Math.min(at.y + 8, window.innerHeight - 280));
  return createPortal(
    <div
      ref={ref}
      role="dialog"
      className="nodrag nowheel fixed z-50 max-h-[70vh] overflow-y-auto rounded-lg border bg-popover p-3 text-sm text-popover-foreground shadow-lg"
      style={{ left, top, width }}
    >
      <button
        type="button"
        className="absolute top-2 right-2 rounded p-1 text-muted-foreground hover:bg-muted"
        aria-label="Close"
        onClick={onClose}
      >
        <X className="size-3.5" />
      </button>
      {children}
    </div>,
    document.body,
  );
}

function Where({ time, series }: { time: number; series: string | null }) {
  return (
    <p className="mb-2 pr-6 text-xs text-muted-foreground">
      {formatTime(time)}
      {series ? ` · ${series}` : ""}
    </p>
  );
}

function NewComment({
  metricId,
  time,
  series,
  parentId,
  onDone,
}: {
  metricId: string;
  time: number;
  series: string | null;
  parentId?: string;
  onDone: () => void;
}) {
  const [text, setText] = useState("");
  const save = useMutation({
    mutationFn: () =>
      api.post("/api/metrics/{id}/comments", {
        params: { path: { id: metricId } },
        body: { time: new Date(time).toISOString(), series, text, parentId: parentId ?? null },
      }),
    onSuccess: async () => {
      setText("");
      await refresh(metricId);
      onDone();
    },
  });
  return (
    <div className="space-y-2">
      {!parentId && <Where time={time} series={series} />}
      <Textarea
        autoFocus={!parentId}
        rows={parentId ? 2 : 3}
        maxLength={4000}
        placeholder={parentId ? "Reply" : "What happened here?"}
        value={text}
        onChange={(e) => setText(e.target.value)}
        onKeyDown={(e) => {
          if (e.key === "Enter" && (e.metaKey || e.ctrlKey) && text.trim()) save.mutate();
        }}
      />
      <div className="flex justify-end">
        <Button size="sm" disabled={!text.trim() || save.isPending} onClick={() => save.mutate()}>
          {parentId ? "Reply" : "Comment"}
        </Button>
      </div>
      <ErrorText error={save.error} />
    </div>
  );
}

function Thread({
  metricId,
  root,
  replies,
  canComment,
  onGone,
}: {
  metricId: string;
  root: MetricComment;
  replies: MetricComment[];
  canComment: boolean;
  onGone: () => void;
}) {
  const resolve = useMutation({
    mutationFn: () =>
      api.patch("/api/metric-comments/{id}", {
        params: { path: { id: root.id } },
        body: { resolved: !root.resolvedAt },
      }),
    onSuccess: () => refresh(metricId),
  });
  const remove = useMutation({
    mutationFn: (id: string) => api.delete("/api/metric-comments/{id}", { params: { path: { id } } }),
    onSuccess: async (_, id) => {
      await refresh(metricId);
      if (id === root.id) onGone();
    },
  });
  return (
    <div>
      <Where time={Date.parse(root.time)} series={root.series ?? null} />
      <ul className="space-y-3">
        {[root, ...replies].map((c) => (
          <li key={c.id} className="group">
            <div className="flex items-center gap-2 text-xs">
              <span className="font-medium">{c.author.displayName}</span>
              <span className="text-muted-foreground">{timeAgo(c.createdAt)}</span>
              {c.canDelete && (
                <button
                  type="button"
                  className="ml-auto rounded p-0.5 text-muted-foreground opacity-0 group-hover:opacity-100 hover:text-destructive focus:opacity-100"
                  aria-label="Delete this comment"
                  title={c.id === root.id ? "Delete the thread" : "Delete this comment"}
                  onClick={() => remove.mutate(c.id)}
                >
                  <Trash2 className="size-3.5" />
                </button>
              )}
            </div>
            <p className="whitespace-pre-wrap break-words">{c.text}</p>
          </li>
        ))}
      </ul>
      {canComment && (
        <div className="mt-3 space-y-2 border-t pt-3">
          {!root.resolvedAt && (
            <NewComment
              metricId={metricId}
              time={Date.parse(root.time)}
              series={root.series ?? null}
              parentId={root.id}
              onDone={() => undefined}
            />
          )}
          <Button variant="ghost" size="sm" disabled={resolve.isPending} onClick={() => resolve.mutate()}>
            {root.resolvedAt ? <RotateCcw className="size-4" /> : <CheckCircle2 className="size-4" />}
            {root.resolvedAt ? "Open again" : "Resolve"}
          </Button>
        </div>
      )}
      <ErrorText error={resolve.error ?? remove.error} />
    </div>
  );
}

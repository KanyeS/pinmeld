import type { MarkerType } from "@xyflow/react";
import type { TaskSummary } from "@/kanban/kanbanApi";
import type { Card } from "./boardModel";
import type { BoardEdge } from "./edges";

/** Arrows for tasks pinned from kanbans: from their kanban's card, to the doc they link, and from their parent task's card. */
export function taskLinks(
  cards: Card[],
  tasks: Map<string, TaskSummary>,
  marker: { type: MarkerType; width: number; height: number },
): BoardEdge[] {
  const cardOfDoc = new Map(cards.flatMap((c) => (c.type === "doc" ? [[c.docId, c.id] as const] : [])));
  const cardOfTask = new Map(
    cards.flatMap((c) => (c.type === "task" ? [[`${c.kanbanId}/${c.taskId}`, c.id] as const] : [])),
  );
  const edges: BoardEdge[] = [];
  const link = (from: string | undefined, to: string | undefined, kind: string) => {
    if (!from || !to || from === to) return;
    edges.push({
      id: `${kind}:${from}:${to}`,
      source: from,
      target: to,
      type: "link",
      markerEnd: { ...marker, color: "var(--board-link)" },
      deletable: false,
      selectable: false,
    });
  };
  for (const c of cards) {
    if (c.type !== "task") continue;
    const task = tasks.get(`${c.kanbanId}/${c.taskId}`);
    link(cardOfDoc.get(c.kanbanId), c.id, "kanban");
    if (task?.linkedDocId) link(c.id, cardOfDoc.get(task.linkedDocId), "task-doc");
    if (task?.parentTaskId) link(cardOfTask.get(`${c.kanbanId}/${task.parentTaskId}`), c.id, "subtask");
  }
  return edges;
}

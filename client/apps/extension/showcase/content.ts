import type { Mcp } from "./mcp.ts";

/**
 * What the showcase's organisation holds besides comments, written through MCP as Maya: a doc with a diagram, a kanban
 * with the work the comments turned up, and a board that plans it out with both on it. All in the product's space.
 */

export interface Content {
  docId: string;
  boardId: string;
  kanbanId: string;
}

const CHECKOUT_DOC = `How a shopper gets from the basket to a confirmed order, and where we lose them.

## Fix first

- [ ] Colour swatches can't be reached with the keyboard
- [ ] The sizing help link goes nowhere
- [x] Sale prices are too low in contrast

## The flow

\`\`\`mermaid
flowchart LR
  B[Basket] --> S{Signed in?}
  S -- yes --> A[Address]
  S -- no --> G[Guest details] --> A
  A --> P[Payment] --> C[Confirmation]
  P -. card declined .-> P
\`\`\`

## Where people drop off

| Step | Drop-off |
|---|---|
| Basket to address | 18% |
| Address to payment | 9% |
| Payment to confirmation | 4% |
`;

interface Created {
  id: string;
}

export async function seedContent(mcp: Mcp, orgId: string, productId: string, samId: string): Promise<Content> {
  const doc = await mcp.call<Created>("create_doc", {
    orgId,
    productId,
    title: "Checkout flow",
    content: CHECKOUT_DOC,
  });

  const kanban = await mcp.call<Created>("create_kanban", { orgId, productId, title: "Website", keyPrefix: "WEB" });
  const tasks: Record<string, unknown>[] = [
    {
      title: "Make the colour swatches keyboard accessible",
      type: "bug",
      priority: "high",
      column: "In progress",
      assignees: [samId],
      tags: ["a11y"],
      estimate: 3,
    },
    {
      title: "Fix the broken sizing help link",
      type: "bug",
      priority: "medium",
      column: "To do",
      assignees: ["me"],
      tags: ["links"],
    },
    {
      title: "Alt text for product photos",
      type: "task",
      priority: "medium",
      column: "To do",
      tags: ["a11y"],
      estimate: 2,
    },
    {
      title: "Bigger headline on phones",
      type: "story",
      priority: "low",
      column: "To do",
      assignees: [samId],
      estimate: 1,
    },
    {
      title: "Label the size picker",
      type: "task",
      priority: "medium",
      column: "Done",
      assignees: ["me"],
      tags: ["a11y"],
    },
    {
      title: "Raise the contrast of sale prices",
      type: "bug",
      priority: "high",
      column: "Done",
      assignees: [samId],
      tags: ["a11y"],
    },
  ];
  for (const task of tasks) await mcp.call("create_task", { kanbanId: kanban.id, task });

  const board = await mcp.call<Created>("create_board", { orgId, productId, title: "Launch plan" });
  await mcp.call("edit_board", {
    boardId: board.id,
    operations: [
      { op: "add_column", ref: "now", title: "This sprint", x: 0, y: 0, w: 320 },
      {
        op: "add_note",
        ref: "goal",
        text: "Goal: a checkout anyone can finish with a keyboard",
        color: "#fde68a",
        column: "now",
      },
      { op: "add_doc", ref: "doc", doc: doc.id, column: "now" },
      {
        op: "add_note",
        ref: "risk",
        text: "Risk: payment provider's form isn't ours to fix",
        color: "#fecaca",
        x: 420,
        y: 0,
        w: 260,
      },
      { op: "add_doc", ref: "kanban", doc: kanban.id, x: 420, y: 160 },
      { op: "add_note", ref: "launch", text: "Launch: 14 January", color: "#bbf7d0", x: 900, y: 0, w: 220 },
      { op: "connect", from: "doc", to: "kanban", label: "becomes tasks", animation: "slow" },
      { op: "connect", from: "kanban", to: "launch" },
      { op: "connect", from: "risk", to: "kanban" },
    ],
  });
  return { docId: doc.id, boardId: board.id, kanbanId: kanban.id };
}

import { layoutGraph } from "@pinmeld/docs/diagramGraph";
import { flowchartGraph } from "@pinmeld/docs/diagrams";
import { DocSession } from "@/docs/collab";
import { type DocTree, docsApi } from "@/lib/docsApi";
import { addArrow, addCard, CARD_SIZES, LOCAL, updateArrow } from "./boardModel";
import { summaryMarkdown } from "./boardSummary";

/** Note colours by the box's shape in the flowchart: decisions yellow, starts and ends green, stores purple. */
function colorFor(shape: string | undefined): string {
  switch (shape) {
    case "diamond":
    case "hexagon":
      return "#fef3c7";
    case "round":
    case "stadium":
    case "circle":
    case "doublecircle":
      return "#dcfce7";
    case "cylinder":
      return "#ede9fe";
    default:
      return "#dbeafe";
  }
}

/** "Title", or "Title 2", "Title 3"… if a doc in the folder already has it (titles are unique per folder). */
function freeTitle(tree: DocTree, folder: string, base: string): string {
  const taken = new Set(
    tree.docs.filter((d) => d.folder.toLowerCase() === folder.toLowerCase()).map((d) => d.title.toLowerCase()),
  );
  if (!taken.has(base.toLowerCase())) return base;
  for (let n = 2; ; n++) if (!taken.has(`${base} ${n}`.toLowerCase())) return `${base} ${n}`;
}

/**
 * Makes a board of a flowchart: a note for each box (coloured by its shape) and an arrow, with its label, for each link,
 * laid out along the flowchart's direction. The board goes in the same folder and space as the doc. Returns the board's id.
 */
export async function boardFromDiagram(
  orgId: string,
  tree: DocTree,
  source: string,
  from: { title: string; folder: string; projectId: string | null },
): Promise<string> {
  const graph = await flowchartGraph(source);
  if (!graph) throw new Error("only flowcharts can become boards");
  if (graph.nodes.length === 0) throw new Error("the flowchart has no boxes");

  const title = freeTitle(tree, from.folder, `${from.title} (diagram)`);
  const created = await docsApi.create(orgId, title, from.folder, "board", from.projectId);
  const session = new DocSession(created.id);
  session.markdown = () => summaryMarkdown(session.doc, new Map());
  try {
    await session.open();
    if (!session.loaded || !session.canEdit) throw new Error("the new board couldn't be opened");
    const positions = layoutGraph(graph, CARD_SIZES.note);
    const doc = session.doc;
    doc.transact(() => {
      const cards = new Map<string, string>();
      for (const node of graph.nodes) {
        const at = positions.get(node.id) ?? { x: 0, y: 0 };
        cards.set(node.id, addCard(doc, at, { type: "note", text: node.label, color: colorFor(node.shape) }));
      }
      for (const edge of graph.edges) {
        const a = cards.get(edge.from);
        const b = cards.get(edge.to);
        if (!a || !b) continue;
        const id = addArrow(doc, a, b);
        if (id && edge.label) updateArrow(doc, id, { label: edge.label });
      }
    }, LOCAL);
    await session.snapshot();
  } finally {
    await session.close();
  }
  return created.id;
}

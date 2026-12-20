import type * as Y from "yjs";
import { absolutePosition, readArrows, readCards } from "./boardModel";
import type { Card } from "./boardTypes";

/** A board in words, for search, links and assistants. */

/* ------------------------------------------------------------------ the summary the server indexes */

export interface DocRef {
  id: string;
  folder: string;
  title: string;
}

/** What one card adds to the summary: a link, or text. */
function summarize(card: Card, docs: Map<string, DocRef>, links: string[], text: string[]): void {
  switch (card.type) {
    case "doc": {
      const ref = docs.get(card.docId);
      if (ref) links.push(`- [[${ref.folder ? `${ref.folder}/${ref.title}` : ref.title}]]`);
      break;
    }
    case "note": {
      const note = card.text.toString().trim();
      if (note) text.push(note);
      break;
    }
    case "column":
      if (card.title.trim()) text.push(`## ${card.title.trim()}`);
      break;
    case "link":
      text.push(`[${(card.title ?? card.url).replace(/[[\]]/g, "")}](${card.url})`);
      break;
    case "image":
      if (card.alt) text.push(card.alt);
      break;
    case "task":
      // Links the task (and so its kanban, which lists the board in its backlinks).
      if (card.key) links.push(`- [[task:${card.key}]]`);
      break;
    case "shape": {
      const words = card.text?.toString().trim();
      if (words) text.push(words);
      break;
    }
    case "chart":
    case "table":
      break; // what they show comes from their data source, not the board
    default:
      card satisfies never;
  }
}

/**
 * The markdown saved with the board: the docs on it as [[links]] (so they show the board in their backlinks), then the
 * notes, columns, links and arrow labels as text (so search finds the board). Read top to bottom, left to right.
 */
export function summaryMarkdown(doc: Y.Doc, docs: Map<string, DocRef>): string {
  const cards = readCards(doc);
  const byId = new Map(cards.map((c) => [c.id, c]));
  const ordered = [...cards].sort((a, b) => {
    const pa = absolutePosition(a, byId);
    const pb = absolutePosition(b, byId);
    return pa.y - pb.y || pa.x - pb.x;
  });

  const links: string[] = [];
  const text: string[] = [];
  for (const card of ordered) summarize(card, docs, links, text);
  for (const arrow of readArrows(doc)) if (arrow.label?.trim()) text.push(arrow.label.trim());

  return [...(links.length ? [links.join("\n")] : []), ...text].join("\n\n");
}

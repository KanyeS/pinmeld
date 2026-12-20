import type { Card } from "./boardTypes";

/** What a search finds: the card and the words to show for it. */
export interface BoardHit {
  id: string;
  label: string;
  kind: string;
}

/** Names the board knows only from elsewhere: doc titles and pinned tasks' titles. */
export interface BoardNames {
  doc: (docId: string) => { title: string; excerpt?: string | null } | undefined;
  task: (kanbanId: string, taskId: string) => { title: string } | undefined;
}

const KINDS: Record<Card["type"], string> = {
  doc: "Doc",
  note: "Note",
  image: "Picture",
  link: "Link",
  column: "Column",
  task: "Task",
  chart: "Chart",
  table: "Table",
  shape: "Text",
};

/** A card's searchable words: the first is its label, the rest only match. */
function cardWords(card: Card, names: BoardNames): string[] {
  switch (card.type) {
    case "doc": {
      const info = names.doc(card.docId);
      return [info?.title ?? "Doc", info?.excerpt ?? ""];
    }
    case "note":
      return [card.text.toString()];
    case "image":
      return [card.alt ?? ""];
    case "link":
      return [card.title || card.url, card.url, card.description ?? ""];
    case "column":
      return [card.title];
    case "task":
      return [`${card.key} ${names.task(card.kanbanId, card.taskId)?.title ?? ""}`.trim()];
    case "chart":
      return [];
    case "table":
      return [card.table];
    case "shape":
      return [card.text?.toString() ?? ""];
  }
}

function firstLine(text: string): string {
  const line = text.split("\n").find((l) => l.trim()) ?? "";
  return line.length > 80 ? `${line.slice(0, 77).trimEnd()}…` : line.trim();
}

/** What a card is called: its first line of words, or what kind of card it is. */
export function cardLabel(card: Card, names: BoardNames): string {
  return firstLine(cardWords(card, names)[0] ?? "") || KINDS[card.type];
}

/** The cards whose words hold every word of the query, case ignored, in board order. */
export function searchBoard(cards: Card[], query: string, names: BoardNames): BoardHit[] {
  const terms = query.toLowerCase().split(/\s+/).filter(Boolean);
  if (terms.length === 0) return [];
  const hits: BoardHit[] = [];
  for (const card of cards) {
    const words = cardWords(card, names);
    const text = words.join("\n").toLowerCase();
    if (!terms.every((t) => text.includes(t))) continue;
    hits.push({ id: card.id, label: firstLine(words[0] ?? "") || KINDS[card.type], kind: KINDS[card.type] });
  }
  return hits;
}

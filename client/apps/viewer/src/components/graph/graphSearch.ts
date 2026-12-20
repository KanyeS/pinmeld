import type { DocSearchResult } from "@/lib/docsApi";
import type { Node } from "./graphModel";

/**
 * Searching the docs graph, without drawing: which nodes a query finds, by their titles (docs, tags and comments on
 * the graph) and by the words in docs (the server's full-text results), best first. Pure, and unit-tested in
 * test/graphSearch.test.ts.
 */

type Searchable = Pick<Node, "id" | "kind" | "label" | "degree">;

export interface GraphHit<N extends Searchable = Node> {
  node: N;
  /** For a doc found by its words: the server's snippet, with matches marked \u0002 … \u0003. */
  snippet: string | null;
}

/** Text results for these doc node ids, so they can be added to the hits. */
export function textHitsById(results: readonly DocSearchResult[]): Map<string, string> {
  return new Map(results.map((r) => [`d:${r.id}`, r.snippet]));
}

/**
 * The nodes a query finds, best first: titles that start with it, then with a word starting with it, then containing
 * it (docs before tags before comments, then the most linked), then docs found only by their words. "#…" searches
 * tags only. Empty for an empty query.
 */
export function searchGraph<N extends Searchable>(
  nodes: readonly N[],
  query: string,
  textHits: ReadonlyMap<string, string> = new Map(),
): GraphHit<N>[] {
  const q = query.trim().toLowerCase();
  if (!q) return [];
  const tagsOnly = q.startsWith("#");
  const kindOrder = { doc: 0, tag: 1, comment: 2 } as const;
  const byTitle = nodes
    .filter((n) => !tagsOnly || n.kind === "tag")
    .map((n) => ({ n, rank: titleRank(n.label.toLowerCase(), q) }))
    .filter((x): x is { n: N; rank: number } => x.rank !== null)
    .sort((a, b) => a.rank - b.rank || kindOrder[a.n.kind] - kindOrder[b.n.kind] || b.n.degree - a.n.degree)
    .map(({ n }): GraphHit<N> => ({ node: n, snippet: null }));
  if (tagsOnly) return byTitle;
  const found = new Set(byTitle.map((h) => h.node.id));
  const byText = nodes
    .filter((n) => n.kind === "doc" && !found.has(n.id) && textHits.has(n.id))
    .map((n): GraphHit<N> => ({ node: n, snippet: textHits.get(n.id) ?? null }));
  return [...byTitle, ...byText];
}

/** 0 when the title starts with the query, 1 when one of its words does, 2 when it contains it; null otherwise. */
function titleRank(title: string, q: string): number | null {
  if (title.startsWith(q)) return 0;
  if (!title.includes(q)) return null;
  return title.split(/[\s\-_/.#([]+/).some((word) => word.startsWith(q)) ? 1 : 2;
}

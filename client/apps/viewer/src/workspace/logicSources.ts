import { isoDate, LogicError, type LogicSources, Pending, type Value, withRef } from "@pinmeld/docs/docExpressions";
import { parseLink } from "@pinmeld/docs/docMarkdown";
import * as Y from "yjs";
import { boardApi } from "@/boards/boardApi";
import { readCards } from "@/boards/boardModel";
import { fromBase64 } from "@/docs/collab";
import { linkTarget, pathOf, reachableDocs, spaceOf } from "@/docs/links";
import type { DocSummary, DocTree } from "@/lib/docsApi";
import { kanbanApi, type TaskSummary } from "@/lib/kanbanApi";

/**
 * Pinmeld data for a doc's logic (docs(), tasks(), board()), fetched as the person reading, so a doc only ever shows
 * them what they could open anyway. The renderer is synchronous: data it doesn't have yet is fetched, the doc shows
 * "Loading…", and it's drawn again when the data comes. Data is kept a little while and shared between docs.
 */

/** A doc's reading view is drawn again whenever anyone pauses typing: fetched data is reused for this long. */
const FRESH_MS = 15_000;

interface Entry {
  at: number;
  value?: Value[] | undefined;
  error?: string | undefined;
  loading?: Promise<void>;
}

const cache = new Map<string, Entry>();
const listeners = new Set<() => void>();

/** Calls `listener` whenever data a doc asked for arrives. Returns how to stop. */
export function onLogicData(listener: () => void): () => void {
  listeners.add(listener);
  return () => listeners.delete(listener);
}

/** The data under `key`: what's kept (even if a bit old, while it's fetched again), or Pending the first time. */
function cached(key: string, fetch: () => Promise<Value[]>): Value[] {
  const entry = cache.get(key);
  const stale = !entry || Date.now() - entry.at > FRESH_MS;
  if (stale && !entry?.loading) {
    const next: Entry = { at: Date.now(), value: entry?.value, error: entry?.error };
    next.loading = fetch().then(
      (value) => {
        cache.set(key, { at: Date.now(), value });
      },
      (e: unknown) => {
        cache.set(key, { at: Date.now(), error: e instanceof LogicError ? e.message : "Couldn't load it." });
      },
    );
    next.loading.then(() => {
      for (const listener of listeners) listener();
    });
    cache.set(key, next);
  }
  const now = cache.get(key)!;
  if (now.value) return now.value;
  if (now.error && !now.loading) throw new LogicError(now.error);
  throw new Pending();
}

const day = (iso: string | null | undefined) => (iso ? isoDate(new Date(iso)) : null);

function docValue(d: DocSummary): Value {
  return withRef(
    {
      title: d.title,
      folder: d.folder,
      path: pathOf(d),
      kind: d.kind ?? "doc",
      tags: d.tags,
      updated: day(d.updatedAt),
    },
    { doc: pathOf(d) },
  );
}

function taskValue(t: TaskSummary): Value {
  return withRef(
    {
      key: t.key,
      title: t.title,
      column: t.column,
      status: t.category,
      done: t.category === "done",
      type: t.type,
      priority: t.priority,
      due: t.due,
      assignees: t.assignees.map((p) => p.displayName),
      tags: t.tags,
      kanban: t.kanbanTitle,
      updated: day(t.updatedAt),
    },
    { task: t.key },
  );
}

export function logicSources(orgId: string, tree: DocTree, docId: string): LogicSources {
  const space = spaceOf(tree, docId);
  // By name, like a link: this organisation's first, then (in a vault) those in your organisations.
  const find = (name: string, kind: "board" | "kanban"): { id: string } => {
    const link = parseLink(name, false, 0, 0);
    const ofKind = {
      docs: tree.docs.filter((d) => d.kind === kind),
      elsewhere: (tree.elsewhere ?? []).filter((d) => d.kind === kind),
    };
    const found = link ? linkTarget(ofKind, orgId, link, space) : null;
    if (!found) throw new LogicError(`There's no ${kind} called “${name}” that you can open.`);
    return found;
  };
  let docs: Value[] | null = null;

  return {
    docs: () => {
      docs ??= tree.docs.filter((d) => d.id !== docId).map(docValue);
      return docs;
    },
    tasks: (kanban) => {
      if (kanban === undefined)
        // In a vault, your organisations' open tasks too.
        return cached(`${orgId}/tasks`, async () =>
          (await kanbanApi.tasks(orgId, { status: "open", reach: true })).map(taskValue),
        );
      const found = find(kanban, "kanban");
      return cached(`kanban/${found.id}`, async () => (await kanbanApi.boardTasks(found.id)).map(taskValue));
    },
    board: (name) => {
      const found = find(name, "board");
      return cached(`board/${found.id}`, () => boardCards(found.id, reachableDocs(tree)));
    },
  };
}

async function boardCards(boardId: string, all: Pick<DocSummary, "id" | "title" | "folder">[]): Promise<Value[]> {
  const { state, updates } = await boardApi.state(boardId);
  const doc = new Y.Doc();
  try {
    if (state) Y.applyUpdate(doc, fromBase64(state));
    for (const update of updates) Y.applyUpdate(doc, fromBase64(update));
    const cards = readCards(doc);
    const columns = new Map(cards.flatMap((c) => (c.type === "column" ? [[c.id, c.title] as const] : [])));
    const docs = new Map(all.map((d) => [d.id, d]));
    const out: Value[] = [];
    // Top to bottom, then left to right: the order people read a board in.
    for (const card of [...cards].sort((a, b) => a.y - b.y || a.x - b.x)) {
      const base = { type: card.type, column: card.parent ? (columns.get(card.parent) ?? null) : null };
      switch (card.type) {
        case "note":
          out.push({ ...base, text: card.text.toString() });
          break;
        case "doc": {
          // Docs the reader can't open are left out, as on the board.
          const d = docs.get(card.docId);
          if (d) out.push(withRef({ ...base, title: d.title, path: pathOf(d) }, { doc: pathOf(d) }));
          break;
        }
        case "task":
          out.push(withRef({ ...base, key: card.key }, { task: card.key }));
          break;
        case "link":
          out.push({ ...base, title: card.title ?? card.url, url: card.url, text: card.description ?? null });
          break;
        case "column":
          out.push({ ...base, title: card.title });
          break;
        case "image":
          out.push({ ...base, text: card.alt ?? null });
          break;
        case "chart":
        case "table":
        case "shape":
          break; // only the cards people write or link
        default:
          card satisfies never;
      }
    }
    return out;
  } finally {
    doc.destroy();
  }
}

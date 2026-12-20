import { relinkEdits, type WikiLink } from "@pinmeld/docs/docMarkdown";
import { type DocSummary, type DocTree, docsApi } from "@/lib/docsApi";
import { editDoc } from "./collab";

/** The space a doc is in: its product's id, or null for General (and for docs not in the tree). */
export function spaceOf(tree: Pick<DocTree, "docs">, docId: string): string | null {
  return tree.docs.find((d) => d.id === docId)?.projectId ?? null;
}

/**
 * The docs a board's or kanban's summary may name, by id: General's and those in its own space (`space`). The summary is
 * its searchable text, which everyone who sees it reads, so other products' doc titles stay out of it.
 */
export function summaryDocs(tree: Pick<DocTree, "docs">, space: string | null): Map<string, DocSummary> {
  return new Map(tree.docs.filter((d) => !d.projectId || d.projectId === space).map((d) => [d.id, d]));
}

/**
 * Finds the doc a link means, with the server's rules: [[Folder/Title]] by path; [[Title]] by title, top level first.
 * Paths repeat across spaces, so a doc in `fromSpace` (the linking doc's product, or null for General) wins, then
 * General, then other products. Only docs the reader can see are in `docs`, so others never match.
 */
export function resolveLink<T extends Pick<DocSummary, "title" | "folder" | "projectId">>(
  docs: T[],
  link: WikiLink,
  fromSpace: string | null = null,
): T | null {
  if (!link.target) return null;
  const key = link.target.toLowerCase();
  const near = (d: T) => ((d.projectId ?? null) === fromSpace ? 0 : d.projectId ? 2 : 1);
  if (key.includes("/")) {
    return docs.filter((d) => pathOf(d).toLowerCase() === key).sort((a, b) => near(a) - near(b))[0] ?? null;
  }
  const matches = docs.filter((d) => d.title.toLowerCase() === key);
  return (
    matches.sort(
      (a, b) =>
        near(a) - near(b) || Number(a.folder !== "") - Number(b.folder !== "") || pathOf(a).localeCompare(pathOf(b)),
    )[0] ?? null
  );
}

/** Where a link leads: a doc in this organisation, or (from a vault) in one of your organisations. */
export interface LinkTarget {
  id: string;
  orgId: string;
  kind: string;
  title: string;
  /** For a doc in another organisation: that organisation's name. */
  elsewhere?: string | undefined;
}

/**
 * The doc a link means, like the server works it out: one of this organisation's (see {@link resolveLink}); and in a vault,
 * when none of its docs match, one you can see in your organisations, trying them by name (the order `elsewhere` lists them).
 */
export function linkTarget(
  tree: Pick<DocTree, "docs" | "elsewhere">,
  orgId: string,
  link: WikiLink,
  fromSpace: string | null = null,
): LinkTarget | null {
  const own = resolveLink(tree.docs, link, fromSpace);
  if (own) return { id: own.id, orgId, kind: own.kind ?? "doc", title: own.title };
  const byOrg = new Map<string, NonNullable<DocTree["elsewhere"]>>();
  for (const d of tree.elsewhere ?? []) byOrg.set(d.organization.id, [...(byOrg.get(d.organization.id) ?? []), d]);
  for (const docs of byOrg.values()) {
    const found = resolveLink(docs, link);
    if (found)
      return {
        id: found.id,
        orgId: found.organization.id,
        kind: found.kind,
        title: found.title,
        elsewhere: found.organization.name,
      };
  }
  return null;
}

/** Every doc a doc here can name: this organisation's, then (in a vault) those in your organisations. */
export const reachableDocs = (tree: Pick<DocTree, "docs" | "elsewhere">) => [...tree.docs, ...(tree.elsewhere ?? [])];

/** What [[ suggests: this organisation's docs, then (in a vault) those in your organisations. */
export const linkTitles = reachableDocs;

export const pathOf = (d: { folder: string; title: string }) => (d.folder ? `${d.folder}/${d.title}` : d.title);

/** Creates the doc a link names (in its folder, if it has one) in `space` (a product, or null for General) and returns it. */
export function createFromLink(orgId: string, target: string, space: string | null = null): Promise<DocSummary> {
  const slash = target.lastIndexOf("/");
  return docsApi.create(
    orgId,
    slash >= 0 ? target.slice(slash + 1) : target,
    slash >= 0 ? target.slice(0, slash) : "",
    "doc",
    space,
  );
}

/**
 * After docs were renamed or moved, rewrites the links in the docs the server listed, so they keep pointing at them.
 * `moves` maps each doc's old place to its new one. Links by path follow the new path; links by title follow a new title.
 */
export async function rewriteLinks(
  relinkDocs: string[],
  moves: { from: { folder: string; title: string }; to: { folder: string; title: string } }[],
): Promise<void> {
  const byPath = new Map(moves.map((m) => [pathOf(m.from).toLowerCase(), m.to]));
  const byTitle = new Map(
    moves.filter((m) => m.from.title !== m.to.title).map((m) => [m.from.title.toLowerCase(), m.to]),
  );
  const targetFor = (link: WikiLink) => {
    const key = link.target!.toLowerCase();
    const to = key.includes("/") ? byPath.get(key) : byTitle.get(key);
    return key.includes("/") ? pathOf(to!) : to!.title;
  };
  const matches = (key: string) => (key.includes("/") ? byPath.has(key) : byTitle.has(key));

  for (const docId of relinkDocs) {
    await editDoc(docId, (text) => {
      for (const edit of relinkEdits(text.toString(), matches, targetFor)) {
        text.delete(edit.from, edit.to - edit.from);
        text.insert(edit.from, edit.insert);
      }
    }).catch(() => undefined);
  }
}

import {
  cleanTitle,
  type ImportContext,
  type ImportPlan,
  importableMarkdown,
  mentionedNames,
  planDocImport,
} from "@pinmeld/docs/docImport";
import { publicOrigin } from "@pinmeld/docs/host";
import { pictureType, preparePicture } from "@pinmeld/docs/pictures";
import { unzip } from "@pinmeld/docs/unzip";
import { asObject, asString } from "@pinmeld/json";
import {
  type BoardImportResult,
  boardFromExcalidraw,
  boardFromJson,
  createBoardFromImport,
  type ImportedBoard,
  isBoardJson,
} from "@/boards/boardImport";
import { isExcalidrawScene } from "@/boards/shapes/fromExcalidraw";
import { editDoc } from "@/docs/collab";
import { uploadDocPicture } from "@/docs/pictures";
import {
  createKanbanFromImport,
  type ImportedKanban,
  isKanbanJson,
  type KanbanImportResult,
  kanbanFromCsv,
  kanbanFromJson,
} from "@/kanban/kanbanImport";
import { lookupPeople } from "@/lib/api";
import { type DocTree, docsApi } from "@/lib/docsApi";

/**
 * What the files someone picks become: Markdown files (and zips of them) become docs in the folder, CSVs become
 * kanbans, and our JSON exports become a kanban or a board, by what's in them. Nothing existing is changed: titles
 * that are taken get a number.
 */

export type ImportItem =
  | { kind: "docs"; plan: ImportPlan; source: string }
  | { kind: "kanban"; title: string; data: ImportedKanban; source: string }
  | { kind: "board"; title: string; data: ImportedBoard; source: string };

export interface ImportPreview {
  items: ImportItem[];
  /** Files that can't be imported, and why. */
  problems: string[];
}

const baseName = (name: string) => name.replace(/\.[^.]+$/, "");

/** A title that isn't taken in the folder (by a doc there, or one this import makes). */
function freeTitle(tree: DocTree, folder: string, base: string, used: Set<string>): string {
  const taken = (t: string) =>
    used.has(t.toLowerCase()) ||
    tree.docs.some((d) => d.folder.toLowerCase() === folder.toLowerCase() && d.title.toLowerCase() === t.toLowerCase());
  let title = cleanTitle(base);
  for (let n = 2; taken(title); n++) title = `${cleanTitle(base)} ${n}`;
  used.add(title.toLowerCase());
  return title;
}

/** Reads the files and works out what each becomes, without making anything yet. */
export async function previewImport(files: File[], folder: string, tree: DocTree): Promise<ImportPreview> {
  const items: ImportItem[] = [];
  const problems: string[] = [];
  const used = new Set<string>();
  const markdown: { path: string; data: Uint8Array }[] = [];
  const taken = (f: string, t: string) =>
    tree.docs.some((d) => d.folder.toLowerCase() === f.toLowerCase() && d.title.toLowerCase() === t.toLowerCase());

  for (const file of files) {
    const name = file.name;
    try {
      if (/\.(md|markdown|txt)$/i.test(name)) {
        markdown.push({ path: name, data: new Uint8Array(await file.arrayBuffer()) });
      } else if (/\.zip$/i.test(name)) {
        const plan = planDocImport(await unzip(file), folder, taken);
        if (plan.docs.length === 0) problems.push(`${name}: no Markdown files in it.`);
        else items.push({ kind: "docs", plan, source: name });
      } else if (/\.csv$/i.test(name)) {
        const data = kanbanFromCsv(await file.text());
        items.push({ kind: "kanban", title: freeTitle(tree, folder, baseName(name), used), data, source: name });
      } else if (/\.excalidraw$/i.test(name) || (/\.json$/i.test(name) && name.includes("excalidraw"))) {
        const json: unknown = JSON.parse(await file.text());
        if (!isExcalidrawScene(json)) throw new Error("this isn't an Excalidraw drawing");
        const title = freeTitle(tree, folder, baseName(name), used);
        items.push({ kind: "board", title, data: boardFromExcalidraw(json), source: name });
      } else if (/\.json$/i.test(name)) {
        const json: unknown = JSON.parse(await file.text());
        const title = freeTitle(tree, folder, asString(asObject(json).title) ?? baseName(name), used);
        if (isKanbanJson(json)) items.push({ kind: "kanban", title, data: kanbanFromJson(json), source: name });
        else if (isBoardJson(json)) items.push({ kind: "board", title, data: boardFromJson(json), source: name });
        else problems.push(`${name}: not a kanban or board export from Pinmeld.`);
      } else {
        problems.push(
          `${name}: import Markdown (.md), a .zip of it, a .csv, a Pinmeld .json export or an Excalidraw drawing (.excalidraw).`,
        );
      }
    } catch (e) {
      problems.push(`${name}: ${(e as Error).message}`);
    }
  }
  if (markdown.length > 0) {
    items.unshift({
      kind: "docs",
      plan: planDocImport(markdown, folder, taken),
      source: markdown.map((m) => m.path).join(", "),
    });
  }
  return { items, problems };
}

/** People by @name: only names exactly one person in the organisation has. */
async function peopleByName(orgId: string, names: string[]): Promise<Map<string, string>> {
  const found = new Map<string, string>();
  await Promise.all(
    names.slice(0, 50).map(async (name) => {
      const matches = (await lookupPeople(orgId, name).catch(() => [])).filter(
        (p) => p.displayName.toLowerCase() === name.toLowerCase(),
      );
      if (matches.length === 1) found.set(name, matches[0]!.id.toLowerCase());
    }),
  );
  return found;
}

export interface ImportResult {
  /** What was made: its id, kind and title, to open it. */
  made: { id: string; kind: "doc" | "kanban" | "board"; title: string }[];
  /** What didn't go as planned. */
  notes: string[];
}

/** Makes the docs a plan says, linking them to each other and to docs already here. */
async function importDocs(
  orgId: string,
  space: string | null,
  plan: ImportPlan,
  tree: DocTree,
  progress: (text: string) => void,
): Promise<ImportResult> {
  const made: ImportResult["made"] = [];
  const notes: string[] = [];
  for (const path of plan.folders) await docsApi.createFolder(orgId, path, space).catch(() => undefined); // may exist already

  const target = (folder: string, title: string) => (folder ? `${folder}/${title}` : title);
  const byPath = new Map(plan.docs.map((d) => [d.path, target(d.folder, d.title)]));
  const byId = new Map(tree.docs.map((d) => [d.id, target(d.folder, d.title)]));
  // A picture's place in the text is marked #import-picture-N (N its place in `wanted`) until the doc it's in is made:
  // then it's uploaded to that doc, and the mark becomes its address.
  const wanted: string[] = [];
  const people = await peopleByName(orgId, [...new Set(plan.docs.flatMap((d) => mentionedNames(d.text)))]);
  const failed = new Set<string>();
  const context: ImportContext = {
    origin: publicOrigin(),
    docById: (id) => byId.get(id) ?? null,
    file: (path) => byPath.get(path) ?? null,
    image: (path) => {
      if (!plan.images.has(path) || !pictureType(path)) return null;
      if (!wanted.includes(path)) wanted.push(path);
      return `#import-picture-${wanted.indexOf(path)}`;
    },
    person: (name) => people.get(name) ?? null,
  };

  for (const [i, planned] of plan.docs.entries()) {
    progress(`Making docs: ${i + 1} of ${plan.docs.length}`);
    try {
      const created = await docsApi.create(orgId, planned.title, planned.folder, "doc", space);
      const marked = importableMarkdown(planned.text, planned.path, context);
      const urls = new Map<string, string>();
      for (const n of new Set([...marked.matchAll(/#import-picture-(\d+)/g)].map((m) => Number(m[1])))) {
        const path = wanted[n]!;
        const data = plan.images.get(path)!;
        try {
          const blob = await preparePicture(new Blob([data as BlobPart], { type: pictureType(path)! }));
          urls.set(String(n), await uploadDocPicture(created.id, blob));
        } catch {
          failed.add(path);
        }
      }
      // A picture that couldn't be kept shows its alt text.
      const text = marked.replace(/#import-picture-(\d+)/g, (_, n: string) => urls.get(n) ?? "");
      if (text.trim()) await editDoc(created.id, (t) => t.insert(0, text));
      made.push({ id: created.id, kind: "doc", title: planned.title });
    } catch (e) {
      notes.push(`${planned.path}: ${(e as Error).message}`);
    }
  }
  if (failed.size > 0)
    notes.push(`${failed.size} picture(s) couldn't be added (too big, or not a picture); their names show instead.`);
  return { made, notes };
}

/** Makes everything in the preview, one after another, in `space` (a product, or null for General). */
export async function runImport(
  orgId: string,
  space: string | null,
  preview: ImportPreview,
  folder: string,
  tree: DocTree,
  progress: (text: string) => void,
): Promise<ImportResult> {
  const result: ImportResult = { made: [], notes: [] };
  // Docs first, so boards and kanbans imported with them can link them; the list of docs is read again after.
  const ordered = [...preview.items].sort((a, b) => (a.kind === "docs" ? 0 : 1) - (b.kind === "docs" ? 0 : 1));
  let docsChanged = false;
  let docs = tree;
  for (const item of ordered) {
    try {
      if (item.kind === "docs") {
        const done = await importDocs(orgId, space, item.plan, tree, progress);
        result.made.push(...done.made);
        result.notes.push(...done.notes);
        docsChanged ||= done.made.length > 0;
        continue;
      }
      if (docsChanged) {
        docs = await docsApi.tree(orgId).catch(() => docs);
        docsChanged = false;
      }
      if (item.kind === "kanban") {
        progress(`Making the kanban ${item.title}…`);
        const done: KanbanImportResult = await createKanbanFromImport(
          orgId,
          folder,
          item.title,
          item.data,
          docs,
          space,
        );
        result.made.push({ id: done.id, kind: "kanban", title: item.title });
        if (done.unknownPeople.length) {
          result.notes.push(
            `${item.title}: no one here is called ${done.unknownPeople.slice(0, 5).join(", ")}${done.unknownPeople.length > 5 ? "…" : ""}, so those tasks are unassigned.`,
          );
        }
      } else {
        progress(`Making the board ${item.title}…`);
        const done: BoardImportResult = await createBoardFromImport(orgId, folder, item.title, item.data, docs, space);
        result.made.push({ id: done.id, kind: "board", title: item.title });
        if (done.asNotes) {
          result.notes.push(
            `${item.title}: ${done.asNotes} card(s) became notes (docs or tasks that aren't here, and pictures).`,
          );
        }
      }
    } catch (e) {
      result.notes.push(`${item.source}: ${(e as Error).message}`);
    }
  }
  return result;
}

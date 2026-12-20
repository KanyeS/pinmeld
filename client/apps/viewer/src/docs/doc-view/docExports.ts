import type { ExportContext } from "@pinmeld/docs/docExport";
import { extractLinks } from "@pinmeld/docs/docMarkdown";
import { publicOrigin } from "@pinmeld/docs/host";
import { type DocInfo, type DocTree, docPath } from "@/lib/docsApi";
import type { DocSession } from "../collab";
import { linkTarget, spaceOf } from "../links";
import { loadComment } from "./comments";
import { commentChipLabel } from "./docViewText";
import { loadTask, taskHref } from "./taskLinks";

export type ExportFormat = "markdown" | "pdf" | "html" | "zip";

/**
 * What a doc's links and mentions point to, for an export: docs, comments and tasks as addresses in this app (so links
 * work from the file), people by name. Comments' and tasks' titles are looked up first.
 */
export async function exportContext(
  orgId: string,
  tree: DocTree,
  text: string,
  people: Map<string, string>,
  /** The doc being exported, for its charts: they're found by name in its space. */
  docId?: string,
): Promise<ExportContext> {
  const origin = publicOrigin();
  const links = extractLinks(text);
  const comments = new Map<string, string>();
  const tasks = new Map<string, { title: string; url: string } | null>();
  await Promise.all([
    ...[...new Set(links.flatMap((l) => (l.commentId ? [l.commentId] : [])))].map(async (id) => {
      comments.set(id, commentChipLabel(await loadComment(id).catch(() => null)));
    }),
    ...[...new Set(links.flatMap((l) => (l.taskKey ? [l.taskKey] : [])))].map(async (key) => {
      const task = await loadTask(orgId, key);
      tasks.set(key, task ? { title: task.title, url: origin + taskHref(task) } : null);
    }),
  ]);
  const charts =
    docId && links.some((l) => l.metric || l.snapshotId)
      ? await import("@/metrics/docChartExport").then((m) =>
          m.loadDocCharts({ orgId, projectId: spaceOf(tree, docId) }, docId, links),
        )
      : null;
  return {
    doc: (link) => {
      const doc = linkTarget(tree, orgId, link);
      return doc ? { title: doc.title, url: origin + docPath(doc.orgId, doc.id) } : null;
    },
    comment: (id) => ({ label: comments.get(id) || "Comment", url: `${origin}/comments/${id}` }),
    task: (key) => tasks.get(key) ?? null,
    person: (id) => people.get(id),
    chart: (link) => charts?.(link) ?? null,
  };
}

export function save(blob: Blob, name: string) {
  const a = document.createElement("a");
  a.href = URL.createObjectURL(blob);
  a.download = name;
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 10_000);
}

/** Exports the doc as it is now (including edits being made live) in `format`: a download, or the print dialog for PDF. */
export async function exportDoc(
  format: ExportFormat,
  { orgId, info, tree, session }: { orgId: string; info: DocInfo; tree: DocTree; session: DocSession },
): Promise<void> {
  const text = session.text.toString();
  const [exporter, context] = await Promise.all([
    import("@pinmeld/docs/docExport"),
    exportContext(
      orgId,
      tree,
      text,
      new Map((info.people ?? []).map((p) => [p.id.toLowerCase(), p.displayName])),
      session.docId,
    ),
  ]);
  const { title } = info;
  switch (format) {
    case "markdown":
      return save(
        new Blob([exporter.docMarkdownFile(title, text, context)], { type: "text/markdown;charset=utf-8" }),
        exporter.exportFileName(title, "md"),
      );
    case "html":
      return save(
        new Blob([await exporter.docHtml(title, text, context)], { type: "text/html;charset=utf-8" }),
        exporter.exportFileName(title, "html"),
      );
    case "zip":
      return save(await exporter.docZip(title, text, context), exporter.exportFileName(title, "zip"));
    case "pdf":
      return exporter.printDoc(title, text, context);
    default:
      format satisfies never;
  }
}

import { createEditor, type DocEditor, type EditorHooks } from "@pinmeld/docs/editor";
import { Button } from "@pinmeld/ui/components/button";
import { Popover, PopoverContent, PopoverTrigger } from "@pinmeld/ui/components/popover";
import { FileText, Link2, Unlink } from "lucide-react";
import { useEffect, useMemo, useRef, useState } from "react";
import type * as Y from "yjs";
import { DocSession, editDoc } from "@/docs/collab";
import { taskHooks } from "@/docs/doc-view/taskLinks";
import { linkTarget, linkTitles, pathOf, spaceOf } from "@/docs/links";
import { lookupPeople } from "@/lib/api";
import { type DocSummary, docPath, docsApi } from "@/lib/docsApi";
import { navigate } from "@/lib/router";
import { useKanbanContext } from "./kanbanContext";
import { descriptionOf, type Task, updateTask } from "./kanbanModel";
import { PickerList } from "./pickers";

/** A task's description, and the doc linked to it, edited in the task panel. */

/* ------------------------------------------------------------------ the description, and the doc it can become */

function useEditorHooks(): EditorHooks {
  const { tree, orgId, kanbanId } = useKanbanContext();
  const treeRef = useRef(tree);
  treeRef.current = tree;
  return useMemo<EditorHooks>(
    () => ({
      titles: () => linkTitles(treeRef.current),
      openLink: (link, newTab) => {
        const target = linkTarget(treeRef.current, orgId, link, spaceOf(treeRef.current, kanbanId));
        if (!target) return;
        if (newTab) window.open(docPath(target.orgId, target.id), "_blank", "noopener");
        else navigate(docPath(target.orgId, target.id));
      },
      openComment: (id) => navigate(`/comments/${id}`),
      commentLabel: () => undefined,
      people: (q) => lookupPeople(orgId, q).catch(() => []),
      person: () => undefined,
      onPointer: () => undefined,
      ...taskHooks(orgId, () => undefined),
    }),
    [orgId, kanbanId],
  );
}

/** The task's description: the docs editor on its shared text, so several people can write in it at once. */
export function TaskDescription({ taskId }: { taskId: string }) {
  const { doc, session, canEdit } = useKanbanContext();
  const host = useRef<HTMLDivElement>(null);
  const hooks = useEditorHooks();
  const editor = useRef<DocEditor | null>(null);
  const [text] = useState<Y.Text | null>(() =>
    canEdit
      ? descriptionOf(doc, taskId)
      : ((doc.getMap("tasks").get(taskId) as Y.Map<unknown> | undefined)?.get("description") as Y.Text | null),
  );
  // biome-ignore lint/correctness/useExhaustiveDependencies: made once per task; edit rights change it below, not by making it again
  useEffect(() => {
    if (!host.current || !text || !session) return;
    editor.current = createEditor(host.current, { text, awareness: session.awareness, canEdit }, hooks);
    return () => {
      editor.current?.destroy();
      editor.current = null;
    };
  }, [text, session, hooks]);
  useEffect(() => editor.current?.setEditable(canEdit), [canEdit]);
  if (!text) return <p className="text-sm text-muted-foreground">No description.</p>;
  return <div ref={host} className="doc-editor kanban-description" />;
}

/** The doc the task links to or became: its live editor, or buttons to make one or link one. */
export function LinkedDoc({
  task,
  tree,
  canEdit,
  onError,
}: {
  task: Task;
  tree: DocSummary[];
  canEdit: boolean;
  onError: (m: string) => void;
}) {
  const { doc, orgId, kanbanId } = useKanbanContext();
  const linked = task.docId ? tree.find((d) => d.id === task.docId) : undefined;
  const [busy, setBusy] = useState(false);
  const [query, setQuery] = useState("");

  const becomeDoc = async () => {
    setBusy(true);
    onError("");
    try {
      const kanban = tree.find((d) => d.id === kanbanId);
      const folder = kanban?.folder ?? "";
      const title = `${task.key} ${task.title}`
        .replace(/[[\]|#/\\^]/g, " ")
        .replace(/\s+/g, " ")
        .trim()
        .slice(0, 200);
      const created = await docsApi.create(orgId, title, folder, "doc", kanban?.projectId ?? null);
      const description = descriptionOf(doc, task.id);
      const body = description?.toString().trim() ?? "";
      await editDoc(created.id, (text) => text.insert(0, `${body ? `${body}\n\n` : ""}Task: [[task:${task.key}]]\n`));
      doc.transact(() => {
        updateTask(doc, task.id, { docId: created.id });
        if (description?.length) description.delete(0, description.length);
      });
    } catch (e) {
      onError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  if (task.docId) {
    return (
      <section className="kanban-panel-section">
        <h3 className="flex items-center gap-2">
          <FileText className="size-4" />
          {linked ? pathOf(linked) : "A doc you can't open (or that's deleted)"}
          <span className="flex-1" />
          {linked && (
            <Button variant="ghost" size="xs" onClick={() => navigate(docPath(orgId, linked.id))}>
              Open
            </Button>
          )}
          {canEdit && (
            <Button
              variant="ghost"
              size="xs"
              title="Unlink the doc (it stays where it is)"
              onClick={() => updateTask(doc, task.id, { docId: undefined })}
            >
              <Unlink data-icon="inline-start" /> Unlink
            </Button>
          )}
        </h3>
        {linked && <LinkedDocEditor key={linked.id} docId={linked.id} />}
      </section>
    );
  }

  if (!canEdit) return null;
  return (
    <div className="flex flex-wrap items-center gap-2">
      <Button variant="outline" size="sm" disabled={busy} onClick={() => void becomeDoc()}>
        <FileText data-icon="inline-start" /> Open as doc
      </Button>
      <Popover onOpenChange={(open) => !open && setQuery("")}>
        <PopoverTrigger className="inline-flex h-8 items-center gap-1 rounded-4xl px-3 text-sm hover:bg-muted">
          <Link2 className="size-3.5" /> Link a doc
        </PopoverTrigger>
        <PopoverContent className="w-80">
          <PickerList
            items={tree.filter((d) => d.kind === "doc")}
            query={query}
            onQuery={setQuery}
            label={(d) => pathOf(d)}
            placeholder="Find a doc"
            isSelected={() => false}
            onPick={(d) => updateTask(doc, task.id, { docId: d.id })}
            render={(d) => pathOf(d)}
          />
        </PopoverContent>
      </Popover>
    </div>
  );
}

/** The linked doc's own live editor, in the panel: the same copy as on its page. */
function LinkedDocEditor({ docId }: { docId: string }) {
  const host = useRef<HTMLDivElement>(null);
  const hooks = useEditorHooks();
  const [status, setStatus] = useState("Connecting…");
  useEffect(() => {
    const session = new DocSession(docId);
    let editor: DocEditor | null = null;
    const mount = () => {
      if (!session.loaded || editor || !host.current) return;
      setStatus("");
      editor = createEditor(host.current, session, hooks);
    };
    const off = session.subscribe(() => {
      if (session.status === "offline") setStatus(session.error || "Can't reach the server. Retrying…");
      mount();
      editor?.setEditable(session.canEdit);
    });
    void session.open().then(mount);
    return () => {
      off();
      editor?.destroy();
      void session.close();
    };
  }, [docId, hooks]);
  return (
    <div className="kanban-linked-doc">
      {status && <p className="p-2 text-sm text-muted-foreground">{status}</p>}
      <div ref={host} className="doc-editor" />
    </div>
  );
}

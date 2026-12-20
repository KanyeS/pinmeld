import { Button } from "@pinmeld/ui/components/button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@pinmeld/ui/components/dialog";
import { FileText, LayoutDashboard, SquareKanban, Upload } from "lucide-react";
import { type DragEvent, useRef, useState } from "react";
import { ErrorText } from "@/components/Layout";
import { type DocTree, docPath } from "@/lib/docsApi";
import { useMe } from "@/lib/me";
import { refreshAll } from "@/lib/query";
import { navigate } from "@/lib/router";
import { GrafanaImportPicker } from "@/metrics/GrafanaImport";
import { type ImportItem, type ImportPreview, type ImportResult, previewImport, runImport } from "./importFiles";

const ACCEPT = ".md,.markdown,.txt,.zip,.csv,.json,.excalidraw";

function describe(item: ImportItem): { icon: typeof FileText; text: string; detail: string } {
  switch (item.kind) {
    case "docs": {
      const { docs, folders } = item.plan;
      const titles = docs.slice(0, 4).map((d) => d.title);
      const more = docs.length > titles.length ? ` and ${docs.length - titles.length} more` : "";
      return {
        icon: FileText,
        text: `${docs.length} doc${docs.length === 1 ? "" : "s"}${folders.length ? ` in ${folders.length} folder${folders.length === 1 ? "" : "s"}` : ""}`,
        detail: `${titles.join(", ")}${more} · from ${item.source}`,
      };
    }
    case "kanban":
      return {
        icon: SquareKanban,
        text: `Kanban “${item.title}”`,
        detail: `${item.data.tasks.length} tasks in ${item.data.columns.length} columns (${item.data.columns.map((c) => c.name).join(", ")}) · from ${item.source}`,
      };
    case "board":
      return {
        icon: LayoutDashboard,
        text: `Board “${item.title}”`,
        detail: `${item.data.cards.length} cards, ${item.data.arrows.length} arrows · from ${item.source}`,
      };
  }
}

/**
 * Imports files into a folder: Markdown (or a zip of it: Obsidian, Notion, GitHub wiki, our own exports) as docs, a CSV
 * (ours, Jira's, Linear's, Trello's…) or our JSON as a kanban, our board JSON as a board. Shows what each file becomes
 * before anything is made, and links to what was made after.
 */
export function ImportDialog({
  orgId,
  space,
  folder,
  tree,
  open,
  onOpenChange,
}: {
  orgId: string;
  /** The product whose space it imports into, or null for General. */
  space: string | null;
  folder: string;
  tree: DocTree;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}) {
  const { me } = useMe();
  const input = useRef<HTMLInputElement>(null);
  const [preview, setPreview] = useState<ImportPreview | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [result, setResult] = useState<ImportResult | null>(null);
  const [error, setError] = useState<Error | null>(null);
  const [dragging, setDragging] = useState(false);

  const reset = () => {
    setPreview(null);
    setResult(null);
    setError(null);
    setBusy(null);
  };

  const pick = async (files: File[]) => {
    if (files.length === 0) return;
    reset();
    setBusy("Reading the files…");
    try {
      setPreview(await previewImport(files, folder, tree));
    } catch (e) {
      setError(e as Error);
    } finally {
      setBusy(null);
    }
  };

  const start = async () => {
    if (!preview) return;
    setBusy("Starting…");
    setError(null);
    try {
      const done = await runImport(orgId, space, preview, folder, tree, setBusy);
      setResult(done);
      setPreview(null);
      await refreshAll();
    } catch (e) {
      setError(e as Error);
    } finally {
      setBusy(null);
    }
  };

  const onDrop = (e: DragEvent) => {
    e.preventDefault();
    setDragging(false);
    void pick([...e.dataTransfer.files]);
  };

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        if (busy && !next) return; // not while it's importing
        if (!next) reset();
        onOpenChange(next);
      }}
    >
      <DialogContent className="max-w-xl">
        <DialogHeader>
          <DialogTitle>Import{folder ? ` into ${folder}` : ""}</DialogTitle>
          <DialogDescription>
            Markdown files, or a .zip of them (from Obsidian, Notion, a GitHub wiki or a Pinmeld export), become docs,
            keeping their folders and the links between them. A .csv (from Pinmeld, Jira, Linear, Trello or a
            spreadsheet) or a Pinmeld .json export becomes a kanban; a board's .json export or an Excalidraw drawing
            (.excalidraw) becomes a board. Nothing here is changed: new titles get a number if they're taken.
          </DialogDescription>
        </DialogHeader>

        {!result && (
          <button
            type="button"
            className={`flex w-full flex-col items-center gap-2 rounded-xl border border-dashed p-6 text-sm text-muted-foreground transition-colors ${dragging ? "border-primary bg-primary/5" : "hover:bg-muted/50"}`}
            onClick={() => input.current?.click()}
            onDragOver={(e) => {
              e.preventDefault();
              setDragging(true);
            }}
            onDragLeave={() => setDragging(false)}
            onDrop={onDrop}
            disabled={!!busy}
          >
            <Upload className="size-5" />
            Choose files, or drop them here
            <span className="text-xs">.md · .zip · .csv · .json · .excalidraw</span>
          </button>
        )}
        <input
          ref={input}
          type="file"
          multiple
          accept={ACCEPT}
          className="hidden"
          onChange={(e) => {
            void pick([...(e.target.files ?? [])]);
            e.target.value = "";
          }}
        />

        {!result && !preview && me.features.dataSources && me.features.boards && (
          <GrafanaImportPicker
            space={{ orgId, projectId: space }}
            folder={folder}
            busy={!!busy}
            setBusy={setBusy}
            onImported={(done) => {
              setResult({
                made: [{ id: done.boardId, kind: "board", title: done.title }],
                notes: [
                  `${done.charts} ${done.charts === 1 ? "chart" : "charts"}, each also in this space's charts.`,
                  ...done.skipped.map((s) => `Not imported: ${s}.`),
                ],
              });
              void refreshAll();
            }}
          />
        )}

        {preview && (
          <div className="space-y-2">
            {preview.items.map((item, i) => {
              const { icon: Icon, text, detail } = describe(item);
              return (
                <div key={i} className="flex gap-3 rounded-lg border p-3 text-sm">
                  <Icon className="mt-0.5 size-4 shrink-0 text-muted-foreground" />
                  <div className="min-w-0">
                    <div className="font-medium">{text}</div>
                    <div className="truncate text-xs text-muted-foreground" title={detail}>
                      {detail}
                    </div>
                  </div>
                </div>
              );
            })}
            {preview.problems.map((p) => (
              <p key={p} className="text-sm text-destructive">
                {p}
              </p>
            ))}
          </div>
        )}

        {result && (
          <div className="space-y-2 text-sm">
            <p>
              Made {result.made.length} {result.made.length === 1 ? "item" : "items"}
              {result.made.length > 0 ? ":" : "."}
            </p>
            <ul className="max-h-56 space-y-1 overflow-y-auto">
              {result.made.slice(0, 50).map((m) => (
                <li key={m.id}>
                  <button
                    type="button"
                    className="text-primary underline-offset-2 hover:underline"
                    onClick={() => {
                      onOpenChange(false);
                      reset();
                      navigate(docPath(orgId, m.id));
                    }}
                  >
                    {m.title}
                  </button>
                  <span className="ml-1 text-xs text-muted-foreground">{m.kind}</span>
                </li>
              ))}
              {result.made.length > 50 && (
                <li className="text-muted-foreground">and {result.made.length - 50} more, in the sidebar.</li>
              )}
            </ul>
            {result.notes.map((n) => (
              <p key={n} className="text-muted-foreground">
                {n}
              </p>
            ))}
          </div>
        )}

        <ErrorText error={error} />
        {busy && <p className="text-sm text-muted-foreground">{busy}</p>}

        <div className="flex justify-end gap-2">
          {result ? (
            <Button
              onClick={() => {
                reset();
                onOpenChange(false);
              }}
            >
              Done
            </Button>
          ) : (
            <>
              <Button variant="ghost" disabled={!!busy} onClick={() => onOpenChange(false)}>
                Cancel
              </Button>
              <Button disabled={!!busy || !preview?.items.length} onClick={() => void start()}>
                Import
              </Button>
            </>
          )}
        </div>
      </DialogContent>
    </Dialog>
  );
}

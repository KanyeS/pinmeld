import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@pinmeld/ui/components/alert-dialog";
import { Badge } from "@pinmeld/ui/components/badge";
import { DropdownMenuItem } from "@pinmeld/ui/components/dropdown-menu";
import { Copy, LayoutTemplate } from "lucide-react";
import { type ReactNode, useState } from "react";
import { type DocInfo, type DocTree, docPath, docsApi } from "@/lib/docsApi";
import { refreshAll } from "@/lib/query";
import { navigate } from "@/lib/router";

/** Docs and boards can be copied and be templates; a kanban's tasks and a site's files live elsewhere. */
export const canCopy = (kind: DocInfo["kind"]) => kind === "doc" || kind === "board";

/**
 * Making a doc a template (after a warning: templates leave the sidebar) or an ordinary doc again. `toggle` is for the
 * menu item; `dialog` goes outside the menu, which closes when the item is picked.
 */
export function useTemplateToggle(
  info: DocInfo,
  onError: (e: Error | null) => void,
): { toggle: () => void; dialog: ReactNode } {
  const [confirming, setConfirming] = useState(false);
  const set = async (isTemplate: boolean) => {
    onError(null);
    try {
      await docsApi.setTemplate(info.id, isTemplate);
      await refreshAll();
    } catch (e) {
      onError(e as Error);
    }
  };
  const what = info.kind === "board" ? "board" : "doc";
  const dialog = (
    <AlertDialog open={confirming} onOpenChange={setConfirming}>
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>Use "{info.title}" as a template?</AlertDialogTitle>
          <AlertDialogDescription>
            Templates don't show in the sidebar, so this {what} will be removed from it. It's listed under From template
            in every + menu instead, and you can still find it with search (Ctrl K). Undo this from the {what}'s menu
            with Stop using as a template.
          </AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel>Cancel</AlertDialogCancel>
          {/* A plain button, unlike Cancel: it doesn't close the dialog by itself. */}
          <AlertDialogAction
            onClick={() => {
              setConfirming(false);
              void set(true);
            }}
          >
            Use as a template
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
  return { toggle: () => (info.isTemplate ? void set(false) : setConfirming(true)), dialog };
}

/**
 * Duplicate (into the same folder, as "Title (copy)"), or for a template, a new doc from it; and making it a template or an
 * ordinary doc again (`onToggleTemplate`, from {@link useTemplateToggle}). For the doc's and the board's menus; nothing
 * for kinds that can't be copied.
 */
export function CopyMenuItems({
  info,
  tree,
  onError,
  onToggleTemplate,
}: {
  info: DocInfo;
  tree: DocTree;
  onError: (e: Error | null) => void;
  onToggleTemplate: () => void;
}) {
  if (!canCopy(info.kind) || info.sharedFrom) return null;
  const space = info.projectId ?? null;
  const canAdd = (tree.spaces ?? []).some((s) => (s.projectId ?? null) === space && s.canEdit);

  const run = async (action: () => Promise<void>) => {
    onError(null);
    try {
      await action();
    } catch (e) {
      onError(e as Error);
    }
  };
  const duplicate = () =>
    run(async () => {
      const copy = await docsApi.copy(info.id, { folder: info.folder, projectId: space });
      await refreshAll();
      navigate(docPath(info.organizationId, copy.id));
    });

  return (
    <>
      {canAdd && (
        <DropdownMenuItem onClick={() => void duplicate()}>
          <Copy />
          {info.isTemplate ? "New doc from this template" : "Duplicate"}
        </DropdownMenuItem>
      )}
      {info.canManage && (
        <DropdownMenuItem onClick={onToggleTemplate}>
          <LayoutTemplate />
          {info.isTemplate ? "Stop using as a template" : "Use as a template"}
        </DropdownMenuItem>
      )}
    </>
  );
}

/** Says the doc is a template, and how to use it. */
export function TemplateBadge() {
  return (
    <Badge
      variant="outline"
      className="mr-1"
      title="A template: it isn't in the sidebar. Pick it under From template in a + menu to start a new doc with its text"
    >
      <LayoutTemplate data-icon="inline-start" />
      Template
    </Badge>
  );
}

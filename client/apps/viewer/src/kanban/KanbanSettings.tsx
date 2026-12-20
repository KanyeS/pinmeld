import { Button } from "@pinmeld/ui/components/button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@pinmeld/ui/components/dialog";
import { Input } from "@pinmeld/ui/components/input";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { type FormEvent, useEffect, useState } from "react";
import type * as Y from "yjs";
import { ErrorText } from "@/components/Layout";
import { kanbanApi, kanbanQueries } from "@/lib/kanbanApi";
import { useMe } from "@/lib/me";
import { Link } from "@/lib/router";
import { FieldDefsEditor } from "./FieldInputs";
import { useKanbanState } from "./kanbanContext";
import { addField, removeField, setDocLinks, updateField, useOrgFields } from "./kanbanFields";
import { TrackerSync } from "./TrackerSync";

/** The kanban's key prefix, and its sync with a Jira project. */
export function KanbanSettingsDialog({
  kanbanId,
  orgId,
  canEdit,
  doc,
  open,
  onOpenChange,
}: {
  kanbanId: string;
  orgId: string;
  /** Whether the caller can edit the kanban (its fields and switches are in its document). */
  canEdit: boolean;
  /** The live kanban, for its columns. */
  doc: Y.Doc;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}) {
  const settings = useQuery({ ...kanbanQueries.settings(kanbanId), enabled: open });
  const client = useQueryClient();
  const { me } = useMe();
  const [prefix, setPrefix] = useState("");
  const [error, setError] = useState<Error | null>(null);
  const [saved, setSaved] = useState(false);
  useEffect(() => {
    if (settings.data) setPrefix(settings.data.keyPrefix);
  }, [settings.data]);

  const save = async (e: FormEvent) => {
    e.preventDefault();
    try {
      const next = await kanbanApi.updateSettings(kanbanId, { keyPrefix: prefix });
      client.setQueryData(kanbanQueries.settings(kanbanId).queryKey, next);
      setError(null);
      setSaved(true);
    } catch (err) {
      setError(err as Error);
    }
  };

  const canManage = settings.data?.canManage ?? false;
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-xl">
        <DialogHeader>
          <DialogTitle>Kanban settings</DialogTitle>
          <DialogDescription>
            How its tasks are numbered, the fields they have, and whether it stays in step with a Jira project.
          </DialogDescription>
        </DialogHeader>
        <ErrorText error={error ?? settings.error} />
        <form onSubmit={save} className="space-y-2">
          <label className="block text-sm font-medium" htmlFor="kanban-prefix">
            Key prefix
          </label>
          <div className="flex items-center gap-2">
            <Input
              id="kanban-prefix"
              className="w-40 font-mono uppercase"
              value={prefix}
              maxLength={10}
              disabled={!canManage}
              onChange={(e) => {
                setPrefix(e.target.value.toUpperCase().replace(/[^A-Z0-9]/g, ""));
                setSaved(false);
              }}
            />
            <span className="text-sm text-muted-foreground">
              New tasks are {prefix || "…"}-1, {prefix || "…"}-2…
            </span>
          </div>
          <p className="text-xs text-muted-foreground">
            2 to 10 capital letters or digits, starting with a letter, and not used by another kanban here. Tasks that
            already have keys keep them.
          </p>
          {canManage && (
            <Button type="submit" size="sm" disabled={!settings.data || prefix === settings.data.keyPrefix}>
              {saved ? "Saved" : "Save"}
            </Button>
          )}
        </form>
        <KanbanFieldsSettings doc={doc} kanbanId={kanbanId} orgId={orgId} canEdit={canEdit} />
        {me.features.issueTrackers && settings.data && (
          <TrackerSync kanbanId={kanbanId} doc={doc} settings={settings.data} canManage={canManage} />
        )}
      </DialogContent>
    </Dialog>
  );
}

/** The kanban's own task fields, the organisation's (read only here), and whether tasks can become or link docs. */
function KanbanFieldsSettings({
  doc,
  kanbanId,
  orgId,
  canEdit,
}: {
  doc: Y.Doc;
  kanbanId: string;
  orgId: string;
  canEdit: boolean;
}) {
  const state = useKanbanState(doc);
  const orgFields = useOrgFields(kanbanId);
  return (
    <section className="space-y-3 border-t pt-3">
      <div>
        <h3 className="text-sm font-medium">Task fields</h3>
        <p className="text-xs text-muted-foreground">
          Fields every task on this kanban has, besides status, assignees, dates and tags. They show in a task's
          details, can be filtered on, and are exported.
        </p>
      </div>
      <FieldDefsEditor
        fields={state.fields}
        disabled={!canEdit}
        onAdd={(f) => addField(doc, f)}
        onRename={(id, name) => updateField(doc, id, { name })}
        onOptions={(id, options) => updateField(doc, id, { options })}
        onRemove={(id) => removeField(doc, id)}
        removeWarning="Every task's value for it goes too (the kanban's history keeps them)."
      />
      <p className="text-xs text-muted-foreground">
        {orgFields.length > 0
          ? `From the organisation, on every kanban: ${orgFields.map((f) => f.name).join(", ")}. `
          : "Fields for every kanban in the organisation are set by its Admins "}
        <Link className="underline" to={`/orgs/${orgId}?tab=task-fields`}>
          {orgFields.length > 0 ? "Change them in the organisation's settings." : "in the organisation's settings."}
        </Link>
      </p>
      <label className="flex items-start gap-2 border-t pt-3 text-sm">
        <input
          type="checkbox"
          className="mt-1"
          checked={state.settings.docLinks}
          disabled={!canEdit}
          onChange={(e) => setDocLinks(doc, e.target.checked)}
        />
        <span>
          Tasks can become docs or link one
          <span className="block text-xs text-muted-foreground">
            Off hides "Open as doc" and "Link a doc" on this kanban's tasks. Docs already linked stay linked.
          </span>
        </span>
      </label>
    </section>
  );
}

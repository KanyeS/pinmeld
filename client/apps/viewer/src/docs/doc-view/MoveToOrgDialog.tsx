import { Button } from "@pinmeld/ui/components/button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@pinmeld/ui/components/dialog";
import { Field, FieldGroup, FieldLabel } from "@pinmeld/ui/components/field";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { useQuery } from "@tanstack/react-query";
import { CircleAlert, TriangleAlert } from "lucide-react";
import { useState } from "react";
import { ErrorText } from "@/components/Layout";
import { atLeast } from "@/lib/api";
import { type DocInfo, docPath, docsApi } from "@/lib/docsApi";
import { useMe } from "@/lib/me";
import { queries } from "@/lib/queries";
import { refreshAll, useAction } from "@/lib/query";
import { navigate } from "@/lib/router";
import { isVault, organizationsOf } from "@/lib/vault";

/** Whether this doc can be moved out of the vault: it's in your vault, and it's a doc, board or kanban. */
export function useCanMoveToOrg(info: DocInfo): boolean {
  const { me } = useMe();
  return (
    !!info.canManage &&
    isVault(me, info.organizationId) &&
    ["doc", "board", "kanban"].includes(info.kind ?? "doc") &&
    organizationsOf(me).some((o) => atLeast(o.role, "Commenter"))
  );
}

/**
 * Moves a doc from your vault into one of your organisations. Before anything moves it shows what will change (who can see
 * it, its history, links to the rest of the vault, and that it can't come back), as the server works it out for the
 * organisation and space picked; the move is only offered once that's showing and nothing blocks it.
 */
export function MoveToOrgDialog({
  info,
  open,
  onOpenChange,
}: {
  info: DocInfo;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}) {
  const { me } = useMe();
  const orgs = organizationsOf(me).filter((o) => atLeast(o.role, "Commenter"));
  const [orgId, setOrgId] = useState("");
  const [space, setSpace] = useState("");
  const chosen = orgs.some((o) => o.id === orgId) ? orgId : (orgs[0]?.id ?? "");
  const projects = useQuery({ ...queries.orgProjects(chosen), enabled: open && !!chosen });
  const spaces = (projects.data ?? []).filter((p) => !p.isArchived && atLeast(p.myRole, "Commenter"));
  const projectId = spaces.some((p) => p.id === space) ? space : null;
  const preview = useQuery({
    queryKey: ["docs", info.id, "move-to-organization", chosen, projectId, info.version],
    queryFn: () => docsApi.moveToOrganizationPreview(info.id, chosen, projectId),
    enabled: open && !!chosen,
    retry: false,
  });
  const { run, error, pending } = useAction();

  const move = async () => {
    const done = await run(() => docsApi.moveToOrganization(info.id, chosen, projectId, info.version));
    if (!done.ok) return;
    onOpenChange(false);
    await refreshAll();
    navigate(docPath(chosen, info.id));
  };

  const blockers = preview.data?.blockers ?? [];
  const orgName = orgs.find((o) => o.id === chosen)?.name ?? "the organisation";

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-w-lg">
        <DialogHeader>
          <DialogTitle>Move "{info.title}" to an organisation?</DialogTitle>
          <DialogDescription>
            It leaves your vault and becomes part of the organisation, with its history. Read what changes before you
            move it.
          </DialogDescription>
        </DialogHeader>
        <FieldGroup className="gap-4">
          <div className="grid grid-cols-2 gap-3">
            <Field>
              <FieldLabel htmlFor="move-org">Organisation</FieldLabel>
              <NativeSelect
                id="move-org"
                value={chosen}
                onChange={(e) => {
                  setOrgId(e.target.value);
                  setSpace("");
                }}
              >
                {orgs.map((o) => (
                  <NativeSelectOption key={o.id} value={o.id}>
                    {o.name}
                  </NativeSelectOption>
                ))}
              </NativeSelect>
            </Field>
            <Field>
              <FieldLabel htmlFor="move-space">Space</FieldLabel>
              <NativeSelect id="move-space" value={projectId ?? ""} onChange={(e) => setSpace(e.target.value)}>
                <NativeSelectOption value="">General</NativeSelectOption>
                {spaces.map((p) => (
                  <NativeSelectOption key={p.id} value={p.id}>
                    {p.name}
                  </NativeSelectOption>
                ))}
              </NativeSelect>
            </Field>
          </div>

          <ErrorText error={preview.error} />
          {preview.isPending && <p className="text-sm text-muted-foreground">Working out what changes…</p>}
          {preview.data && (
            <ul className="space-y-2 rounded-xl border p-3 text-sm">
              {blockers.map((b) => (
                <li key={b} className="flex gap-2 text-destructive">
                  <CircleAlert className="mt-0.5 size-4 shrink-0" />
                  <span>{b}</span>
                </li>
              ))}
              {preview.data.warnings.map((w) => (
                <li key={w.kind} className="flex gap-2">
                  <TriangleAlert className="mt-0.5 size-4 shrink-0 text-amber-600" />
                  <span className="min-w-0">
                    {w.message}
                    {w.items && w.items.length > 0 && (
                      <span className="mt-0.5 block truncate text-xs text-muted-foreground" title={w.items.join(", ")}>
                        {w.items.join(", ")}
                      </span>
                    )}
                  </span>
                </li>
              ))}
            </ul>
          )}

          <ErrorText error={error} />
          <div className="flex justify-end gap-2">
            <Button variant="outline" onClick={() => onOpenChange(false)}>
              Keep it in my vault
            </Button>
            <Button
              variant="destructive"
              disabled={!preview.data || blockers.length > 0 || pending}
              onClick={() => void move()}
            >
              Move to {orgName}
            </Button>
          </div>
        </FieldGroup>
      </DialogContent>
    </Dialog>
  );
}

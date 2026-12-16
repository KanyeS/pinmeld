import type { TaskField } from "@pinmeld/api";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { ErrorText, Loading, SectionTitle } from "@/components/Layout";
import { FieldDefsEditor } from "@/kanban/FieldInputs";
import type { FieldType } from "@/kanban/kanbanFields";
import { api } from "@/lib/api";

const key = (orgId: string) => ["orgs", orgId, "task-fields"];

/**
 * The organisation's task fields: on every one of its kanbans, before each kanban's own. Admins add, rename and remove
 * them; each change is saved at once.
 */
export function TaskFieldsSection({ orgId }: { orgId: string }) {
  const client = useQueryClient();
  const fields = useQuery({
    queryKey: key(orgId),
    queryFn: () => api.get("/api/orgs/{orgId}/task-fields", { params: { path: { orgId } } }),
  });
  const [error, setError] = useState<Error | null>(null);
  if (fields.error) return <ErrorText error={fields.error} />;
  if (!fields.data) return <Loading />;
  const list = fields.data.fields;

  const save = async (next: TaskField[]) => {
    setError(null);
    try {
      const saved = await api.put("/api/orgs/{orgId}/task-fields", {
        params: { path: { orgId } },
        body: { fields: next },
      });
      client.setQueryData(key(orgId), saved);
      // Kanbans read them as /api/kanbans/{id}/org-fields.
      void client.invalidateQueries({
        predicate: (q) => q.queryKey[0] === "kanbans" && q.queryKey[2] === "org-fields",
      });
    } catch (e) {
      setError(e as Error);
    }
  };

  return (
    <section className="max-w-3xl space-y-3">
      <SectionTitle>Task fields</SectionTitle>
      <p className="text-sm text-muted-foreground">
        Fields every task on this organisation's kanbans has, besides status, assignees, dates and tags: a customer, a
        team, a sprint. Each kanban can add fields of its own in its settings too.
      </p>
      <ErrorText error={error} />
      <FieldDefsEditor
        fields={list.map((f) => ({ ...f, type: f.type as FieldType, options: [...f.options] }))}
        disabled={!fields.data.canManage}
        onAdd={(f) => void save([...list, { id: "", name: f.name, type: f.type, options: f.options }])}
        onRename={(id, name) => void save(list.map((f) => (f.id === id ? { ...f, name } : f)))}
        onOptions={(id, options) => void save(list.map((f) => (f.id === id ? { ...f, options } : f)))}
        onRemove={(id) => void save(list.filter((f) => f.id !== id))}
        removeWarning="It goes from every kanban. Tasks keep their values, hidden, and show them again if a field with the same id comes back."
      />
    </section>
  );
}

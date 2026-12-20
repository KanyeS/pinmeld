import { Button } from "@pinmeld/ui/components/button";
import { Textarea } from "@pinmeld/ui/components/textarea";
import { useMutation } from "@tanstack/react-query";
import { ArrowLeft, ArrowRight, Check, Copy, Eye, EyeOff, KeyRound, LayoutDashboard, Pencil, X } from "lucide-react";
import { useState } from "react";
import { ErrorText } from "@/components/Layout";
import type { Space } from "../metricsApi";
import { keepMap, type SchemaMap, type SchemaRelation, type SchemaTable, schemaApi } from "./schemaApi";

/** A table's columns, keys, indexes and relations, with the notes people wrote; Admins' controls where they're one. */
export function SchemaDetail({
  space,
  sourceId,
  map,
  table,
  onSelect,
  onBoard,
}: {
  space: Space;
  sourceId: string;
  map: SchemaMap;
  table: SchemaTable;
  onSelect: (key: string) => void;
  onBoard?: (() => void) | undefined;
}) {
  const keep = (m: SchemaMap) => keepMap(space, sourceId, m);
  const hide = useMutation({
    mutationFn: () => schemaApi.hide(space, sourceId, [table.key], !table.hidden),
    onSuccess: keep,
  });
  const decide = useMutation({
    mutationFn: (v: { id: string; decision: "confirm" | "dismiss" | "clear" }) =>
      schemaApi.decide(space, sourceId, v.id, v.decision),
    onSuccess: keep,
  });
  const outgoing = map.relations.filter((r) => r.from === table.key);
  const incoming = map.relations.filter((r) => r.to === table.key && r.from !== table.key);
  const embed = `![[table:${map.sourceName}/${table.key}]]`;

  return (
    <aside className="w-96 shrink-0 overflow-y-auto border-l p-4 text-sm">
      <div className="mb-1 flex items-start gap-2">
        <h2 className="min-w-0 flex-1 font-heading text-base font-semibold break-words">{table.key}</h2>
        <button
          type="button"
          className="rounded p-1 text-muted-foreground hover:bg-muted"
          title="Copy the embed for docs"
          onClick={() => void navigator.clipboard.writeText(embed)}
        >
          <Copy className="size-4" />
        </button>
      </div>
      <p className="mb-3 text-xs text-muted-foreground">
        {table.kind === "view" ? "View" : "Table"}
        {table.rows ? ` · about ${table.rows.toLocaleString()} rows` : ""}
        {table.hidden ? " · hidden from everyone but Admins" : ""}
      </p>
      {table.comment && <p className="mb-2 text-muted-foreground">{table.comment}</p>}
      <Note space={space} sourceId={sourceId} table={table.key} column={null} text={table.note ?? ""} />

      <div className="mt-3 flex flex-wrap gap-2">
        {onBoard && (
          <Button variant="outline" size="sm" onClick={onBoard} title="A board of this table and the tables next to it">
            <LayoutDashboard className="size-4" /> Board
          </Button>
        )}
        {map.canManage && (
          <Button
            variant="outline"
            size="sm"
            disabled={hide.isPending}
            onClick={() => hide.mutate()}
            title={
              table.hidden
                ? "Show it to everyone the source is shared with"
                : "Hide it from the map and the chart builder"
            }
          >
            {table.hidden ? <Eye className="size-4" /> : <EyeOff className="size-4" />} {table.hidden ? "Show" : "Hide"}
          </Button>
        )}
      </div>
      <ErrorText error={hide.error ?? decide.error} />

      <h3 className="mt-5 mb-1 font-medium">Columns</h3>
      <ul className="divide-y">
        {table.columns.map((c) => (
          <li key={c.name} className="py-1.5">
            <div className="flex items-center gap-1.5">
              {c.primaryKey && <KeyRound className="size-3.5 shrink-0 text-amber-600" aria-label="Primary key" />}
              <span className="min-w-0 flex-1 truncate font-mono text-xs">{c.name}</span>
              <span className="text-xs text-muted-foreground">
                {c.type}
                {c.nullable ? "" : ", required"}
              </span>
            </div>
            {c.comment && <p className="text-xs text-muted-foreground">{c.comment}</p>}
            {c.default && <p className="text-xs text-muted-foreground">Default {c.default}</p>}
            <Note space={space} sourceId={sourceId} table={table.key} column={c.name} text={c.note ?? ""} small />
          </li>
        ))}
      </ul>

      {(outgoing.length > 0 || incoming.length > 0) && <h3 className="mt-5 mb-1 font-medium">Relations</h3>}
      <ul className="space-y-1.5">
        {outgoing.map((r) => (
          <Relation
            key={r.id}
            relation={r}
            out
            canManage={map.canManage}
            onSelect={onSelect}
            onDecide={(decision) => decide.mutate({ id: r.id, decision })}
          />
        ))}
        {incoming.map((r) => (
          <Relation
            key={r.id}
            relation={r}
            out={false}
            canManage={map.canManage}
            onSelect={onSelect}
            onDecide={(decision) => decide.mutate({ id: r.id, decision })}
          />
        ))}
      </ul>

      {table.indexes.length > 0 && (
        <>
          <h3 className="mt-5 mb-1 font-medium">Indexes</h3>
          <ul className="space-y-0.5 text-xs">
            {table.indexes.map((i) => (
              <li key={i.name}>
                <span className="font-mono">{i.name}</span>{" "}
                <span className="text-muted-foreground">
                  ({i.columns.join(", ")}){i.unique ? ", unique" : ""}
                </span>
              </li>
            ))}
          </ul>
        </>
      )}
      {table.measures.length > 0 && (
        <>
          <h3 className="mt-5 mb-1 font-medium">Measures</h3>
          <ul className="space-y-0.5 font-mono text-xs">
            {table.measures.map((m) => (
              <li key={m}>{m}</li>
            ))}
          </ul>
        </>
      )}
    </aside>
  );
}

function Relation({
  relation: r,
  out,
  canManage,
  onSelect,
  onDecide,
}: {
  relation: SchemaRelation;
  out: boolean;
  canManage: boolean;
  onSelect: (key: string) => void;
  onDecide: (decision: "confirm" | "dismiss" | "clear") => void;
}) {
  const other = out ? r.to : r.from;
  return (
    <li className="rounded border px-2 py-1.5">
      <div className="flex items-center gap-1.5 text-xs">
        {out ? <ArrowRight className="size-3.5 shrink-0" /> : <ArrowLeft className="size-3.5 shrink-0" />}
        <button type="button" className="min-w-0 truncate font-medium hover:underline" onClick={() => onSelect(other)}>
          {other}
        </button>
        <span className="ml-auto shrink-0 text-muted-foreground">
          {r.kind === "inferred" ? "suggested" : r.kind === "confirmed" ? "confirmed" : ""}
        </span>
      </div>
      <p className="font-mono text-[11px] text-muted-foreground">
        {r.from}.{r.fromColumns.join(", ")} → {r.to}.{r.toColumns.join(", ")}
        {r.note ? ` (${r.note})` : ""}
      </p>
      {canManage && r.kind === "inferred" && (
        <div className="mt-1 flex gap-1">
          <Button variant="outline" size="xs" onClick={() => onDecide("confirm")} title="Use it in the chart builder">
            <Check className="size-3" /> Confirm
          </Button>
          <Button variant="ghost" size="xs" onClick={() => onDecide("dismiss")} title="It isn't a relation">
            <X className="size-3" /> Dismiss
          </Button>
        </div>
      )}
      {canManage && r.kind === "confirmed" && (
        <Button variant="ghost" size="xs" className="mt-1" onClick={() => onDecide("clear")}>
          Undo confirming
        </Button>
      )}
    </li>
  );
}

/** What people wrote about a table or column, and a way to change it. */
function Note({
  space,
  sourceId,
  table,
  column,
  text,
  small,
}: {
  space: Space;
  sourceId: string;
  table: string;
  column: string | null;
  text: string;
  small?: boolean;
}) {
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState(text);
  const save = useMutation({
    mutationFn: () => schemaApi.note(space, sourceId, table, column, draft),
    onSuccess: (m) => {
      keepMap(space, sourceId, m);
      setEditing(false);
    },
  });
  if (!editing) {
    return (
      <div className="group flex items-start gap-1">
        {text ? (
          <p className={small ? "text-xs" : ""}>{text}</p>
        ) : (
          <span className="text-xs text-muted-foreground opacity-0 group-hover:opacity-100">
            {column ? "Describe this column" : "Describe this table"}
          </span>
        )}
        <button
          type="button"
          className="rounded p-0.5 text-muted-foreground opacity-0 group-hover:opacity-100 hover:bg-muted focus:opacity-100"
          title={column ? "Describe this column" : "Describe this table"}
          onClick={() => {
            setDraft(text);
            setEditing(true);
          }}
        >
          <Pencil className="size-3" />
        </button>
      </div>
    );
  }
  return (
    <div className="mt-1 space-y-1">
      <Textarea
        value={draft}
        rows={small ? 2 : 3}
        maxLength={2000}
        onChange={(e) => setDraft(e.target.value)}
        autoFocus
        placeholder="What it holds, where it comes from, what to watch out for"
      />
      <div className="flex gap-1">
        <Button size="xs" disabled={save.isPending} onClick={() => save.mutate()}>
          Save
        </Button>
        <Button size="xs" variant="ghost" onClick={() => setEditing(false)}>
          Cancel
        </Button>
      </div>
      <ErrorText error={save.error} />
    </div>
  );
}

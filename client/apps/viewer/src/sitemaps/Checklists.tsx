import type { SiteMapCheckResponse, SiteMapChecksResponse, SiteMapPageResponse, SkeletonBlock } from "@pinmeld/api";
import { checksOnPageUrl } from "@pinmeld/overlay";
import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { cn } from "@pinmeld/ui/lib/utils";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Check, Crosshair, ListChecks, Pencil, Plus, Trash2, X } from "lucide-react";
import { type FormEvent, useState } from "react";
import { ErrorText } from "@/components/Layout";
import { timeAgo } from "@/lib/format";
import {
  type CheckTarget,
  elementName,
  KIND_LABELS,
  MAX_PER_ELEMENT,
  PAGE_SELECTOR,
  PAGE_TARGET,
  suggestionsFor,
  targetOf,
} from "./checklists";
import { siteMapApi } from "./siteMapApi";

/** Invalidates every run's view of the map's checklists after a change. */
function useChecksChanged(docId: string) {
  const client = useQueryClient();
  return () => client.invalidateQueries({ queryKey: ["sitemaps", docId, "checks"] });
}

/**
 * A page's checklists: the elements of its route that have one, a way to start one on any element (clicking it in the
 * layout above, or choosing it here), and the open element's checklist.
 */
export function PageChecklists({
  docId,
  route,
  page,
  data,
  onRun,
  picked,
  onPick,
}: {
  docId: string;
  route: string;
  page: SiteMapPageResponse;
  data: SiteMapChecksResponse | undefined;
  /** The run being shown: ticks are for it when they reset each run. */
  onRun: string;
  picked: CheckTarget | null;
  onPick: (target: CheckTarget | null) => void;
}) {
  const checks = (data?.checks ?? []).filter((c) => c.route === route);
  const elements = new Map<string, SiteMapCheckResponse[]>();
  for (const c of checks) elements.set(c.selector, [...(elements.get(c.selector) ?? []), c]);
  const blocks = (page.skeleton?.blocks ?? []).filter((b): b is SkeletonBlock & { s: string } => !!b.s);
  const found = new Set([...blocks.map((b) => b.s), ...(page.skeleton?.controls ?? []).map((c) => c.s)]);
  const canEdit = data?.canEdit ?? false;

  return (
    <section className="flex flex-col gap-2">
      <h3 className="flex items-center gap-1.5 font-medium">
        <ListChecks className="size-4" />
        Checklists
      </h3>
      {elements.size === 0 && !picked && (
        <p className="text-xs text-muted-foreground">
          {canEdit
            ? "Keep a checklist on any element: what a crawl can't check, like whether a field's error is read out. Click it in the layout above, or choose it here."
            : "No checklists on this page."}
        </p>
      )}

      {elements.size > 0 && (
        <ul className="flex flex-col gap-1">
          {[...elements].map(([selector, list]) => {
            const first = list[0]!;
            const done = list.filter((c) => c.done).length;
            const on = picked?.selector === selector;
            return (
              <li key={selector}>
                <button
                  type="button"
                  aria-pressed={on}
                  onClick={() => onPick(on ? null : { selector, kind: first.kind, label: first.label ?? null })}
                  className={cn(
                    "flex w-full items-center gap-2 rounded border px-2 py-1 text-left hover:bg-muted/50",
                    on && "border-primary bg-primary/5",
                  )}
                >
                  <span className="min-w-0 flex-1 truncate">{elementName(first.kind, first.label, selector)}</span>
                  {selector !== PAGE_SELECTOR && !found.has(selector) && page.skeleton && (
                    <span className="shrink-0 text-xs text-amber-600 dark:text-amber-400">not found</span>
                  )}
                  <span
                    className={cn(
                      "shrink-0 text-xs tabular-nums",
                      done === list.length ? "text-green-600 dark:text-green-400" : "text-muted-foreground",
                    )}
                  >
                    {done}/{list.length}
                  </span>
                </button>
              </li>
            );
          })}
        </ul>
      )}

      {canEdit && (
        <div className="flex items-center gap-2">
          <NativeSelect
            aria-label="Start a checklist on an element"
            size="sm"
            className="min-w-0 flex-1"
            value=""
            onChange={(e) => {
              const value = e.target.value;
              if (value === PAGE_SELECTOR) onPick(PAGE_TARGET);
              else {
                const block = blocks.find((b) => b.s === value);
                if (block) onPick(targetOf(block));
              }
            }}
          >
            <NativeSelectOption value="">Choose an element…</NativeSelectOption>
            <NativeSelectOption value={PAGE_SELECTOR}>The whole page</NativeSelectOption>
            {blocks
              .filter((b, i) => blocks.findIndex((o) => o.s === b.s) === i)
              .map((b) => (
                <NativeSelectOption key={b.s} value={b.s}>
                  {KIND_LABELS[b.k] ?? b.k}
                  {b.t ? `: ${b.t}` : ""}
                </NativeSelectOption>
              ))}
          </NativeSelect>
        </div>
      )}

      {picked && (
        <ElementChecklist
          key={picked.selector}
          docId={docId}
          route={route}
          target={picked}
          items={elements.get(picked.selector) ?? []}
          canEdit={canEdit}
          resetEachRun={data?.resetEachRun ?? true}
          runId={onRun}
          pageUrl={page.finalUrl ?? page.url}
          onClose={() => onPick(null)}
        />
      )}
    </section>
  );
}

/** One element's checklist: tick, add (or pick from suggestions), rename and remove items. */
function ElementChecklist({
  docId,
  route,
  target,
  items,
  canEdit,
  resetEachRun,
  runId,
  pageUrl,
  onClose,
}: {
  docId: string;
  route: string;
  target: CheckTarget;
  items: SiteMapCheckResponse[];
  canEdit: boolean;
  resetEachRun: boolean;
  runId: string;
  pageUrl: string;
  onClose: () => void;
}) {
  const changed = useChecksChanged(docId);
  const [text, setText] = useState("");
  const add = useMutation({
    mutationFn: (texts: string[]) =>
      siteMapApi.addChecks(docId, {
        route,
        selector: target.selector,
        kind: target.kind,
        label: target.label,
        texts,
      }),
    onSuccess: () => {
      setText("");
      return changed();
    },
  });
  const suggestions = suggestionsFor(target.kind, items);
  const room = MAX_PER_ELEMENT - items.length;
  const done = items.filter((c) => c.done).length;

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (text.trim()) add.mutate([text.trim()]);
  };

  return (
    <div className="flex flex-col gap-2 rounded-md border bg-muted/20 p-2">
      <div className="flex items-start gap-2">
        <div className="min-w-0 flex-1">
          <p className="truncate font-medium" title={target.selector}>
            {elementName(target.kind, target.label, target.selector)}
          </p>
          <p className="text-xs text-muted-foreground">
            {items.length === 0
              ? "No items yet."
              : `${done} of ${items.length} ticked ${resetEachRun ? "on this run" : ""}`}
          </p>
        </div>
        {items.length > 0 && (
          <Button
            variant="link"
            size="xs"
            render={
              <a
                href={checksOnPageUrl(
                  pageUrl,
                  target.selector === PAGE_SELECTOR ? null : target.selector,
                  docId,
                  route,
                )}
                target="_blank"
                rel="noopener noreferrer"
              />
            }
            title="Opens the page with this checklist beside the element, to tick as you try it (with the Pinmeld extension)"
          >
            <Crosshair />
            Check on the page
          </Button>
        )}
        <Button variant="ghost" size="icon-xs" aria-label="Close the checklist" onClick={onClose}>
          <X />
        </Button>
      </div>

      {items.length > 0 && (
        <ul className="flex flex-col gap-0.5">
          {items.map((item) => (
            <CheckItem key={item.id} docId={docId} item={item} canEdit={canEdit} runId={runId} />
          ))}
        </ul>
      )}

      {canEdit && room > 0 && (
        <form onSubmit={submit} className="flex items-center gap-1.5">
          <Input
            value={text}
            onChange={(e) => setText(e.target.value)}
            placeholder="Add a check…"
            aria-label="New check"
            maxLength={300}
            className="h-8 text-sm"
          />
          <Button type="submit" size="sm" variant="secondary" disabled={!text.trim() || add.isPending}>
            <Plus data-icon="inline-start" />
            Add
          </Button>
        </form>
      )}

      {canEdit && room > 0 && suggestions.length > 0 && (
        <div className="flex flex-col gap-1">
          <div className="flex items-center gap-2 text-xs text-muted-foreground">
            <span className="flex-1">Suggested for {(KIND_LABELS[target.kind] ?? "this").toLowerCase()}s</span>
            <Button
              variant="link"
              size="xs"
              disabled={add.isPending}
              onClick={() => add.mutate(suggestions.slice(0, room))}
            >
              Add all
            </Button>
          </div>
          <div className="flex flex-wrap gap-1">
            {suggestions.map((s) => (
              <button
                key={s}
                type="button"
                disabled={add.isPending}
                onClick={() => add.mutate([s])}
                className="inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-left text-xs hover:bg-muted"
              >
                <Plus className="size-3 shrink-0" />
                {s}
              </button>
            ))}
          </div>
        </div>
      )}
      <ErrorText error={add.error} />
    </div>
  );
}

function CheckItem({
  docId,
  item,
  canEdit,
  runId,
}: {
  docId: string;
  item: SiteMapCheckResponse;
  canEdit: boolean;
  runId: string;
}) {
  const changed = useChecksChanged(docId);
  const [editing, setEditing] = useState<string | null>(null);
  const tick = useMutation({
    mutationFn: (done: boolean) => siteMapApi.setCheckDone(docId, item.id, done, runId),
    onSuccess: changed,
  });
  const rename = useMutation({
    mutationFn: (text: string) => siteMapApi.updateCheck(docId, item.id, text),
    onSuccess: () => {
      setEditing(null);
      return changed();
    },
  });
  const remove = useMutation({ mutationFn: () => siteMapApi.deleteCheck(docId, item.id), onSuccess: changed });
  const done = tick.isPending ? tick.variables : item.done !== null;

  if (editing !== null)
    return (
      <li>
        <form
          className="flex items-center gap-1"
          onSubmit={(e) => {
            e.preventDefault();
            if (editing.trim()) rename.mutate(editing.trim());
          }}
        >
          <Input
            autoFocus
            value={editing}
            onChange={(e) => setEditing(e.target.value)}
            onKeyDown={(e) => e.key === "Escape" && setEditing(null)}
            aria-label="Check"
            maxLength={300}
            className="h-7 text-sm"
          />
          <Button type="submit" variant="ghost" size="icon-xs" aria-label="Save" disabled={rename.isPending}>
            <Check />
          </Button>
          <Button type="button" variant="ghost" size="icon-xs" aria-label="Cancel" onClick={() => setEditing(null)}>
            <X />
          </Button>
        </form>
        <ErrorText error={rename.error} />
      </li>
    );

  return (
    <li className="group flex items-start gap-2 rounded px-1 py-0.5 hover:bg-muted/40">
      <label className="flex min-w-0 flex-1 cursor-pointer items-start gap-2">
        <Checkbox
          className="mt-0.5"
          checked={done}
          disabled={!canEdit || tick.isPending}
          onCheckedChange={(v) => tick.mutate(v === true)}
        />
        <span className="min-w-0 flex-1">
          <span className={cn(done && "text-muted-foreground line-through")}>{item.text}</span>
          {item.done && (
            <span className="block text-xs text-muted-foreground">
              {item.done.by.displayName}, {timeAgo(item.done.at)}
            </span>
          )}
        </span>
      </label>
      {canEdit && (
        <span className="flex shrink-0 opacity-0 group-focus-within:opacity-100 group-hover:opacity-100">
          <Button variant="ghost" size="icon-xs" aria-label="Edit" onClick={() => setEditing(item.text)}>
            <Pencil />
          </Button>
          <Button
            variant="ghost"
            size="icon-xs"
            aria-label="Remove"
            disabled={remove.isPending}
            onClick={() => remove.mutate()}
          >
            <Trash2 />
          </Button>
        </span>
      )}
      <ErrorText error={tick.error ?? remove.error} />
    </li>
  );
}

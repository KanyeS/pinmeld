import { Dialog, DialogContent, DialogTitle } from "@pinmeld/ui/components/dialog";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { Boxes, CornerDownLeft, FileText, type LucideIcon, Zap } from "lucide-react";
import { type KeyboardEvent, useEffect, useMemo, useState } from "react";
import { docPath } from "@/docs/docsApi";
import { fuzzyScore } from "@/docs/fuzzy";
import { queries } from "@/lib/queries";
import { navigate } from "@/lib/router";
import { formatKeys, type Shortcut, useRegisteredShortcuts } from "@/lib/shortcuts";

/** One thing the palette can do: run a command, or open a product or doc. */
export interface PaletteItem {
  key: string;
  kind: "command" | "product" | "doc";
  title: string;
  detail?: string;
  keys?: string;
  run: () => void;
}

const RECENT_KEY = "pinmeld.palette.recent";
const MAX_RECENT = 6;
const MAX_SHOWN = 40;

function readRecent(): string[] {
  try {
    const value = JSON.parse(localStorage.getItem(RECENT_KEY) ?? "[]");
    return Array.isArray(value) ? value.filter((v): v is string => typeof v === "string") : [];
  } catch {
    return [];
  }
}

function remember(key: string): void {
  try {
    localStorage.setItem(
      RECENT_KEY,
      JSON.stringify([key, ...readRecent().filter((k) => k !== key)].slice(0, MAX_RECENT)),
    );
  } catch {
    // Not remembered; nothing else depends on it.
  }
}

/** The commands registered now, as palette items. */
export function commandItems(list: Shortcut[]): PaletteItem[] {
  return list
    .filter((s) => !s.notInPalette)
    .map((s) => ({
      key: `command:${s.id}`,
      kind: "command",
      title: s.title,
      detail: s.group,
      keys: s.keys[0] ? formatKeys(s.keys[0]) : undefined,
      run: s.run,
    }));
}

/**
 * What the palette shows for what's typed. Nothing typed: recently used first, then every command. ">…": commands
 * only. Otherwise the best fuzzy matches of everything, by title (or, a little lower, by where they are).
 */
export function rankItems(items: PaletteItem[], query: string, recent: string[]): PaletteItem[] {
  let q = query.trim();
  let pool = items;
  if (q.startsWith(">")) {
    q = q.slice(1).trim();
    pool = items.filter((i) => i.kind === "command");
  }
  if (!q) {
    const byKey = new Map(pool.map((i) => [i.key, i]));
    const recents = recent.map((k) => byKey.get(k)).filter((i): i is PaletteItem => !!i);
    const rest = pool.filter((i) => i.kind === "command" && !recent.includes(i.key));
    return [...recents, ...rest].slice(0, MAX_SHOWN);
  }
  const boost = (i: PaletteItem) => (recent.includes(i.key) ? 50 : 0) + (i.kind === "command" ? 5 : 0);
  return pool
    .map((item) => {
      const byTitle = fuzzyScore(q, item.title);
      const byDetail = item.detail ? fuzzyScore(q, `${item.detail} ${item.title}`) : null;
      const score = byTitle ?? (byDetail === null ? null : byDetail - 20);
      return { item, score: score === null ? null : score + boost(item) };
    })
    .filter((x): x is { item: PaletteItem; score: number } => x.score !== null)
    .sort((a, b) => b.score - a.score)
    .slice(0, MAX_SHOWN)
    .map((x) => x.item);
}

/** Mod+K: run any command, or jump to a product or doc of the organisation you're in. */
export function CommandPalette({
  open,
  onOpenChange,
  orgId,
  docsOn,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  orgId: string | undefined;
  docsOn: boolean;
}) {
  const registered = useRegisteredShortcuts();
  const projects = useQuery({ ...queries.orgProjects(orgId ?? ""), enabled: open && !!orgId });
  const tree = useQuery({ ...queries.docTree(orgId ?? ""), enabled: open && !!orgId && docsOn });
  const [query, setQuery] = useState("");
  const [selected, setSelected] = useState(0);
  const [recent, setRecent] = useState<string[]>([]);

  useEffect(() => {
    if (open) setRecent(readRecent());
    else setQuery("");
  }, [open]);

  const items = useMemo<PaletteItem[]>(() => {
    const products: PaletteItem[] = (projects.data ?? [])
      .filter((p) => p.myRole && !p.isArchived)
      .map((p) => ({
        key: `product:${p.id}`,
        kind: "product",
        title: p.name,
        detail: "Product",
        run: () => navigate(`/projects/${p.id}`),
      }));
    const docs: PaletteItem[] = orgId
      ? (tree.data?.docs ?? []).map((d) => ({
          key: `doc:${d.id}`,
          kind: "doc",
          title: d.title,
          detail: d.folder || undefined,
          run: () => navigate(docPath(orgId, d.id)),
        }))
      : [];
    return [...commandItems(registered), ...products, ...docs];
  }, [registered, projects.data, tree.data, orgId]);

  const shown = useMemo(() => rankItems(items, query, recent), [items, query, recent]);

  // biome-ignore lint/correctness/useExhaustiveDependencies: back to the first result whenever the query changes
  useEffect(() => setSelected(0), [query]);

  const choose = (item: PaletteItem | undefined) => {
    if (!item) return;
    remember(item.key);
    onOpenChange(false);
    // After the dialog has closed and given focus back, so a command that moves focus (e.g. into a search box) keeps it.
    window.setTimeout(item.run, 0);
  };

  const onKeyDown = (e: KeyboardEvent) => {
    const step = e.key === "ArrowDown" ? 1 : e.key === "ArrowUp" ? -1 : 0;
    if (step) {
      e.preventDefault();
      setSelected((s) => Math.min(shown.length - 1, Math.max(0, s + step)));
    } else if (e.key === "Enter") {
      e.preventDefault();
      choose(shown[selected]);
    }
  };

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent position="top" className="gap-2 p-2">
        <DialogTitle className="sr-only">Command palette</DialogTitle>
        <input
          autoFocus
          className="h-11 w-full rounded-2xl bg-transparent px-3 text-base outline-none placeholder:text-muted-foreground"
          placeholder={orgId ? "Type a command, product or doc…  (> for commands only)" : "Type a command…"}
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          onKeyDown={onKeyDown}
          role="combobox"
          aria-expanded="true"
          aria-controls="command-palette-results"
          aria-activedescendant={shown[selected] ? `palette-${selected}` : undefined}
        />
        <div id="command-palette-results" role="listbox" className="max-h-[55vh] overflow-y-auto border-t pt-2">
          {shown.length === 0 && <p className="px-3 py-6 text-center text-sm text-muted-foreground">Nothing found.</p>}
          {shown.map((item, i) => {
            const Icon: LucideIcon = item.kind === "command" ? Zap : item.kind === "product" ? Boxes : FileText;
            return (
              <div key={item.key} id={`palette-${i}`} role="option" tabIndex={-1} aria-selected={i === selected}>
                <button
                  type="button"
                  tabIndex={-1}
                  onMouseMove={() => setSelected(i)}
                  onClick={() => choose(item)}
                  className={cn(
                    "flex w-full items-center gap-2.5 rounded-xl px-3 py-2 text-left text-sm",
                    i === selected && "bg-accent text-accent-foreground",
                  )}
                >
                  <Icon className="size-4 shrink-0 text-muted-foreground" />
                  <span className="min-w-0 truncate">{item.title}</span>
                  {item.detail && (
                    <span className="min-w-0 shrink truncate text-xs text-muted-foreground">{item.detail}</span>
                  )}
                  {item.keys && (
                    <kbd className="ml-auto shrink-0 rounded border px-1.5 font-sans text-xs text-muted-foreground">
                      {item.keys}
                    </kbd>
                  )}
                </button>
              </div>
            );
          })}
        </div>
        <p className="flex items-center gap-1 px-3 pb-1 text-xs text-muted-foreground">
          ↑↓ to move · <CornerDownLeft className="size-3" /> to run · Esc to close · ? for all shortcuts
        </p>
      </DialogContent>
    </Dialog>
  );
}

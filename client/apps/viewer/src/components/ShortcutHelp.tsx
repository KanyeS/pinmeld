import { Dialog, DialogContent, DialogTitle } from "@pinmeld/ui/components/dialog";
import { formatKeys, type ShortcutGroup, useRegisteredShortcuts } from "@/lib/shortcuts";

const ORDER: ShortcutGroup[] = ["General", "Go to", "Lists", "Docs", "Graph", "Kanban", "Window"];

/** ?: every shortcut that works on the page you're on, from the same list the keys are handled with. */
export function ShortcutHelp({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  const registered = useRegisteredShortcuts().filter((s) => s.keys.length > 0);
  const groups = ORDER.map((group) => ({ group, list: registered.filter((s) => s.group === group) })).filter(
    (g) => g.list.length > 0,
  );

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="max-h-[85vh] overflow-y-auto sm:max-w-2xl">
        <DialogTitle>Keyboard shortcuts</DialogTitle>
        <div className="columns-1 gap-8 sm:columns-2">
          {groups.map(({ group, list }) => (
            <section key={group} className="mb-5 break-inside-avoid">
              <h3 className="mb-1.5 text-xs font-semibold uppercase tracking-wide text-muted-foreground">{group}</h3>
              <dl className="space-y-1 text-sm">
                {list.map((s) => (
                  <div key={s.id} className="flex items-baseline justify-between gap-4">
                    <dt className="min-w-0 truncate">{s.title}</dt>
                    <dd className="flex shrink-0 gap-1">
                      {s.keys.map((k) => (
                        <kbd key={k} className="rounded border px-1.5 font-sans text-xs text-muted-foreground">
                          {formatKeys(k)}
                        </kbd>
                      ))}
                    </dd>
                  </div>
                ))}
              </dl>
            </section>
          ))}
        </div>
        <p className="text-xs text-muted-foreground">
          Letter keys don't work while you're typing in a field; press Esc first. Shortcuts change with the page you're
          on.
        </p>
      </DialogContent>
    </Dialog>
  );
}

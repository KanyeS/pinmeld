import { cn } from "@pinmeld/ui/lib/utils";
import type { LucideIcon } from "lucide-react";
import type { ReactNode } from "react";
import { Link } from "@/lib/router";

export interface NavSection {
  /** The last part of the address: `${base}/${id}`. */
  id: string;
  label: string;
  icon: LucideIcon;
  render: () => ReactNode;
}

export interface NavGroup {
  /** Shown above the group's sections; leave out for a single ungrouped list. */
  label?: string;
  sections: NavSection[];
}

/**
 * A settings-style page body: a list of sections on the left (a scrolling row on narrow screens) and the one picked on
 * the right, each at its own address under `base`. An unknown or missing `section` shows the first.
 */
export function SectionNav({
  base,
  label,
  groups,
  section,
}: {
  base: string;
  label: string;
  groups: NavGroup[];
  section?: string | undefined;
}) {
  const all = groups.flatMap((g) => g.sections);
  const current = all.find((s) => s.id === section) ?? all[0];
  if (!current) return null;

  return (
    <div className="flex flex-col gap-6 md:flex-row md:gap-10">
      <nav aria-label={label} className="shrink-0 md:w-56">
        <div className="sticky top-6 flex gap-4 overflow-x-auto pb-2 md:flex-col md:gap-5 md:overflow-visible md:pb-0">
          {groups.map((group, i) => (
            <div key={group.label ?? i} className="shrink-0">
              {group.label && (
                <p className="mb-1.5 px-3 text-xs font-medium tracking-wide text-muted-foreground uppercase">
                  {group.label}
                </p>
              )}
              <ul className="flex gap-1 md:flex-col">
                {group.sections.map((s) => {
                  const active = s.id === current.id;
                  const Icon = s.icon;
                  return (
                    <li key={s.id}>
                      <Link
                        to={`${base}/${s.id}`}
                        aria-current={active ? "page" : undefined}
                        className={cn(
                          "flex items-center gap-2.5 rounded-2xl px-3 py-1.5 text-sm whitespace-nowrap transition-colors outline-none focus-visible:ring-3 focus-visible:ring-ring/30",
                          active
                            ? "bg-muted font-medium text-foreground"
                            : "text-muted-foreground hover:bg-muted/60 hover:text-foreground",
                        )}
                      >
                        <Icon className="size-4 shrink-0" />
                        {s.label}
                      </Link>
                    </li>
                  );
                })}
              </ul>
            </div>
          ))}
        </div>
      </nav>
      {/* Each section brings its own heading; the first one sits flush with the nav. */}
      <div
        key={current.id}
        className="min-w-0 flex-1 [&>h2:first-child]:mt-0 [&>section:first-child>h2:first-child]:mt-0"
      >
        {current.render()}
      </div>
    </div>
  );
}

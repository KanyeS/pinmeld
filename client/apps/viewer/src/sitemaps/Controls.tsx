import type { SiteMapSkeleton } from "@pinmeld/api";
import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { Input } from "@pinmeld/ui/components/input";
import { cn } from "@pinmeld/ui/lib/utils";
import { ListChecks } from "lucide-react";
import { useMemo, useState } from "react";
import type { CheckCount, CheckTarget } from "./checklists";
import { CONTROL_ISSUES, controlTarget, groupControls, ROLE_LABELS } from "./controls";
import { GoTo } from "./GoTo";

/** Groups this long start closed. */
const OPEN_UP_TO = 25;

/**
 * Everything on the page a person can use, by group: its name, role, states and problems, with a way to open it on the
 * live page and to keep a checklist on it.
 */
export function PageControls({
  skeleton,
  pageUrl,
  addresses,
  marks,
  picked,
  canEdit,
  onPick,
}: {
  skeleton: SiteMapSkeleton;
  pageUrl: string;
  addresses: string[];
  /** Checklists by element selector. */
  marks: Map<string, CheckCount>;
  picked: string | null;
  canEdit: boolean;
  onPick: (target: CheckTarget) => void;
}) {
  const [query, setQuery] = useState("");
  const [onlyProblems, setOnlyProblems] = useState(false);
  const controls = skeleton.controls;
  const groups = useMemo(() => groupControls(controls ?? [], query, onlyProblems), [controls, query, onlyProblems]);

  if (!controls) {
    return (
      <section>
        <h3 className="mb-1 font-medium">Interactive elements</h3>
        <p className="text-muted-foreground">
          This page was mapped before Pinmeld listed them. Run the map again to see every link, button and field on it.
        </p>
      </section>
    );
  }

  const problems = controls.filter((c) => c.i?.length).length;
  return (
    <section className="flex flex-col gap-2">
      <h3 className="font-medium">
        Interactive elements ({controls.length}
        {skeleton.controlsCapped ? "+" : ""})
      </h3>
      {skeleton.controlsCapped && (
        <p className="text-xs text-muted-foreground">
          The page has more than this; only the first {controls.length} are listed.
        </p>
      )}
      {controls.length === 0 ? (
        <p className="text-muted-foreground">Nothing on this page can be clicked, typed in or focused.</p>
      ) : (
        <>
          <div className="flex items-center gap-2">
            <Input
              value={query}
              onChange={(e) => setQuery(e.target.value)}
              placeholder="Filter by name, role or selector"
              aria-label="Filter the interactive elements"
              className="h-7 text-xs"
            />
            <Button
              size="xs"
              variant={onlyProblems ? "secondary" : "ghost"}
              aria-pressed={onlyProblems}
              disabled={problems === 0 && !onlyProblems}
              onClick={() => setOnlyProblems(!onlyProblems)}
            >
              With problems ({problems})
            </Button>
          </div>
          {groups.length === 0 && <p className="text-xs text-muted-foreground">None match.</p>}
          {groups.map((g) => (
            <details key={g.id} open={g.controls.length <= OPEN_UP_TO || g.problems > 0} className="rounded border">
              <summary className="cursor-pointer px-2 py-1 text-sm font-medium">
                {g.label} ({g.controls.length})
                {g.problems > 0 && (
                  <Badge variant="destructive" className="ml-2">
                    {g.problems} with problems
                  </Badge>
                )}
              </summary>
              <ul className="flex flex-col divide-y border-t">
                {g.controls.map((c, i) => {
                  const mark = marks.get(c.s);
                  return (
                    <li
                      key={`${c.s}|${i}`}
                      className={cn("flex flex-col gap-0.5 px-2 py-1.5 text-xs", picked === c.s && "bg-primary/5")}
                    >
                      <div className="flex items-center gap-1">
                        <span
                          className={cn("min-w-0 flex-1 truncate font-medium", !c.n && "italic text-muted-foreground")}
                        >
                          {c.n || "(no name)"}
                        </span>
                        <GoTo selector={c.s} pageUrl={pageUrl} addresses={addresses} />
                        {(canEdit || mark) && (
                          <Button
                            variant="link"
                            size="xs"
                            aria-pressed={picked === c.s}
                            title={mark ? "Show its checklist" : "Keep a checklist on it"}
                            onClick={() => onPick(controlTarget(c))}
                          >
                            <ListChecks />
                            {mark ? `${mark.done}/${mark.total}` : "Checklist"}
                          </Button>
                        )}
                      </div>
                      <div className="flex flex-wrap items-center gap-1 text-muted-foreground">
                        <span>
                          {ROLE_LABELS[c.k] ?? c.k}
                          {c.t && c.t !== c.k ? ` · ${c.t}` : ""}
                        </span>
                        {c.st?.map((s) => (
                          <Badge key={s} variant="outline" className="h-4 px-1 text-[10px]">
                            {s}
                          </Badge>
                        ))}
                        {c.i?.map((issue) => (
                          <Badge key={issue} variant="destructive" className="h-4 px-1 text-[10px]">
                            {CONTROL_ISSUES[issue] ?? issue}
                          </Badge>
                        ))}
                      </div>
                      <code className="truncate text-[10px] text-muted-foreground" title={c.s}>
                        {c.s}
                      </code>
                    </li>
                  );
                })}
              </ul>
            </details>
          ))}
        </>
      )}
    </section>
  );
}

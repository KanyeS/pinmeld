import { Button } from "@pinmeld/ui/components/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@pinmeld/ui/components/dropdown-menu";
import { cn } from "@pinmeld/ui/lib/utils";
import { Building2, Check, ChevronDown } from "lucide-react";
import { useMe } from "@/lib/me";
import type { OrgFilter } from "@/lib/orgs";

/**
 * Picks which organisations a list shows: the one you're in, all of them, or several ticked. Hidden for people in only
 * one organisation.
 */
export function OrgScopePicker({ filter }: { filter: OrgFilter }) {
  const { me } = useMe();
  const orgs = me.organizations;
  if (orgs.length < 2) return null;
  const { scope, setScope, current, ids } = filter;

  /** Ticks or unticks one organisation, starting from what's shown now. Unticking the last goes back to the current one. */
  const toggle = (orgId: string) => {
    const next = new Set(ids);
    if (!next.delete(orgId)) next.add(orgId);
    if (next.size === 0 || (next.size === 1 && current && next.has(current.id))) setScope({ kind: "current" });
    else if (next.size === orgs.length) setScope({ kind: "all" });
    else setScope({ kind: "some", ids: [...next] });
  };

  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        render={
          <Button
            variant="outline"
            size="sm"
            className="max-w-64"
            title="Which organisations to show"
            data-tour="org-scope"
          />
        }
      >
        <Building2 data-icon="inline-start" />
        <span className="truncate">{filter.label}</span>
        <ChevronDown className="text-muted-foreground" data-icon="inline-end" />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="end" className="min-w-64">
        <DropdownMenuItem onClick={() => setScope({ kind: "current" })}>
          <span className="min-w-0 flex-1 truncate">This organisation{current && ` (${current.name})`}</span>
          <Check className={cn(scope.kind !== "current" && "invisible")} />
        </DropdownMenuItem>
        <DropdownMenuItem onClick={() => setScope({ kind: "all" })}>
          <span className="flex-1">All organisations</span>
          <Check className={cn(scope.kind !== "all" && "invisible")} />
        </DropdownMenuItem>
        <DropdownMenuSeparator />
        <DropdownMenuLabel>Choose organisations</DropdownMenuLabel>
        {orgs.map((o) => (
          <DropdownMenuItem key={o.id} closeOnClick={false} onClick={() => toggle(o.id)}>
            <span
              aria-hidden
              className={cn(
                "flex size-4 items-center justify-center rounded border",
                ids.has(o.id) && "border-primary bg-primary text-primary-foreground",
              )}
            >
              {ids.has(o.id) && <Check className="size-3" />}
            </span>
            <span className="min-w-0 flex-1 truncate">{o.name}</span>
          </DropdownMenuItem>
        ))}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

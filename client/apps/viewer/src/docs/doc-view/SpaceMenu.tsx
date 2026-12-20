import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuTrigger,
} from "@pinmeld/ui/components/dropdown-menu";
import { cn } from "@pinmeld/ui/lib/utils";
import { Boxes, Building2, Check, ChevronDown, Puzzle } from "lucide-react";
import type { DocInfo, DocTree } from "@/lib/docsApi";
import { docsApi } from "@/lib/docsApi";
import { refreshAll } from "@/lib/query";

/**
 * Which space the doc is in: General (everyone in the organisation) or a product's (only people with access to it), and
 * the product's feature it's about. Whoever manages the doc can move it to another space they can add docs to, or into
 * one of its features. Hidden while there are no product spaces.
 */
export function SpaceMenu({
  info,
  tree,
  onError,
}: {
  info: DocInfo;
  tree: DocTree;
  onError: (e: Error | null) => void;
}) {
  const spaces = tree.spaces ?? [];
  if (info.sharedFrom || spaces.length < 2) return null;
  const current = info.projectId ?? null;
  const currentFeature = info.featureId ?? null;
  const name = info.projectName
    ? info.featureName
      ? `${info.projectName} · ${info.featureName}`
      : info.projectName
    : "General";
  const Icon = current ? Boxes : Building2;
  const targets = spaces.filter((s) => s.canEdit);
  const label = (
    <>
      <Icon className="size-3.5" />
      <span className="max-w-40 truncate">{name}</span>
    </>
  );
  const title = current
    ? `In ${name}: only people with access to this product see it`
    : "In General: everyone in the organisation sees it";
  if (!info.canManage || (targets.length < 2 && !targets.some((t) => t.features?.length))) {
    return (
      <span className="inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-xs" title={title}>
        {label}
      </span>
    );
  }

  const move = async (projectId: string | null, featureId: string | null = null) => {
    if (projectId === current && featureId === currentFeature) return;
    try {
      onError(null);
      await docsApi.moveSpace(info.id, info.version, projectId, featureId);
      await refreshAll();
    } catch (e) {
      onError(e as Error);
    }
  };

  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        className="inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-xs hover:bg-muted"
        title={`${title}. Click to move it.`}
      >
        {label}
        <ChevronDown className="size-3 text-muted-foreground" />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="start" className="min-w-56">
        <DropdownMenuLabel>Move to</DropdownMenuLabel>
        {targets.map((s) => {
          const id = s.projectId ?? null;
          const SpaceIcon = id ? Boxes : Building2;
          return [
            <DropdownMenuItem key={id ?? ""} onClick={() => void move(id)}>
              <SpaceIcon className="text-muted-foreground" />
              <span className="min-w-0 flex-1 truncate">{s.name}</span>
              <Check className={cn((id !== current || currentFeature) && "invisible")} />
            </DropdownMenuItem>,
            ...(s.features ?? []).map((f) => (
              <DropdownMenuItem key={f.id} className="pl-7" onClick={() => void move(id, f.id)}>
                <Puzzle className="text-muted-foreground" />
                <span className="min-w-0 flex-1 truncate">{f.name}</span>
                <Check className={cn(f.id !== currentFeature && "invisible")} />
              </DropdownMenuItem>
            )),
          ];
        })}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

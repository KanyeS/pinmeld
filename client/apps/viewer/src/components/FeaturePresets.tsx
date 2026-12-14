import type { FeaturePresetResponse, FeatureSettingResponse } from "@pinmeld/api";
import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { api } from "@/lib/api";
import { queries } from "@/lib/queries";
import type { useAction } from "@/lib/query";

type Preset = FeaturePresetResponse["id"];

/** "A, B and C". */
function list(names: string[]): string {
  return names.length < 2 ? names.join("") : `${names.slice(0, -1).join(", ")} and ${names[names.length - 1]}`;
}

/**
 * Ready-made sets of features: pick one to see what it would change, then switch every feature to it at once.
 * The preset that matches the features as they are now is marked.
 */
export function FeaturePresets({
  features,
  action,
}: {
  features: FeatureSettingResponse[];
  action: ReturnType<typeof useAction>;
}) {
  const presets = useQuery(queries.admin.featurePresets());
  const [picked, setPicked] = useState<Preset | null>(null);
  if (!presets.data) {
    return null;
  }

  const matches = (preset: FeaturePresetResponse) => features.every((f) => f.enabled === preset.on.includes(f.feature));
  const chosen = presets.data.presets.find((p) => p.id === picked);
  const turnsOn = chosen ? features.filter((f) => !f.enabled && chosen.on.includes(f.feature)).map((f) => f.name) : [];
  const turnsOff = chosen ? features.filter((f) => f.enabled && !chosen.on.includes(f.feature)).map((f) => f.name) : [];

  const apply = async (preset: Preset) => {
    const result = await action.run(() => api.put("/api/admin/features/preset", { body: { preset } }));
    if (result.ok) {
      setPicked(null);
    }
  };

  return (
    <div className="mb-6 max-w-2xl">
      <h3 className="mb-1 font-medium">Start from a preset</h3>
      <p className="mb-3 text-sm text-muted-foreground">
        A preset switches every feature at once. You can still turn single features on or off below afterwards.
      </p>
      <div className="grid gap-2 sm:grid-cols-2">
        {presets.data.presets.map((preset) => (
          <button
            key={preset.id}
            type="button"
            aria-pressed={picked === preset.id}
            disabled={action.pending}
            onClick={() => setPicked(picked === preset.id ? null : preset.id)}
            className="rounded-xl border px-4 py-3 text-left transition-colors hover:bg-muted/50 disabled:opacity-60 aria-pressed:border-primary aria-pressed:bg-muted/50"
          >
            <span className="flex flex-wrap items-center gap-2 font-medium">
              {preset.name}
              {matches(preset) && <Badge variant="secondary">Current</Badge>}
              {presets.data.configured === preset.id && preset.id !== "everything" && (
                <Badge variant="outline">Server starts here</Badge>
              )}
            </span>
            <span className="mt-0.5 block text-sm text-muted-foreground">{preset.description}</span>
          </button>
        ))}
      </div>
      {chosen && (
        <div className="mt-3 rounded-xl border bg-muted/30 px-4 py-3 text-sm">
          {turnsOn.length === 0 && turnsOff.length === 0 ? (
            <p>The features are already set this way.</p>
          ) : (
            <>
              <p className="font-medium">Switching to {chosen.name}:</p>
              <ul className="mt-1 list-disc pl-5 text-muted-foreground">
                {turnsOn.length > 0 && <li>turns on {list(turnsOn)}</li>}
                {turnsOff.length > 0 && <li>turns off {list(turnsOff)}</li>}
              </ul>
              <p className="mt-1 text-muted-foreground">
                Nothing is deleted. Turning a feature back on brings everything back.
              </p>
            </>
          )}
          <div className="mt-3 flex gap-2">
            {(turnsOn.length > 0 || turnsOff.length > 0) && (
              <Button size="sm" disabled={action.pending} onClick={() => void apply(chosen.id)}>
                Switch to {chosen.name}
              </Button>
            )}
            <Button size="sm" variant="outline" onClick={() => setPicked(null)}>
              Cancel
            </Button>
          </div>
        </div>
      )}
    </div>
  );
}

/** "the Simple preset", for saying where a feature that's off in the configuration came from. */
export function useConfiguredPresetName(): string | null {
  const presets = useQuery(queries.admin.featurePresets());
  const configured = presets.data?.presets.find((p) => p.id === presets.data?.configured);
  return configured && configured.id !== "everything" ? configured.name : null;
}

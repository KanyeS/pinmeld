import type { FeatureSettingResponse } from "@pinmeld/api";
import { Badge } from "@pinmeld/ui/components/badge";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { useQuery } from "@tanstack/react-query";
import { FeaturePresets, useConfiguredPresetName } from "@/components/FeaturePresets";
import { ErrorText, Loading, SectionTitle } from "@/components/Layout";
import { api, type Features } from "@/lib/api";
import { queries } from "@/lib/queries";
import { useAction } from "@/lib/query";

type FeatureSetting = FeatureSettingResponse & { feature: Exclude<keyof Features, "demo" | "assistant"> };

/** The startup setting for each feature, for telling admins which variable sets it. */
const ENV_NAMES: Record<FeatureSetting["feature"], string> = {
  docs: "PINMELD_FEATURE_DOCS",
  liveCursors: "PINMELD_FEATURE_LIVE_CURSORS",
  mcp: "PINMELD_FEATURE_MCP",
  bugContext: "PINMELD_FEATURE_BUG_CONTEXT",
  issueTrackers: "PINMELD_FEATURE_ISSUE_TRACKERS",
  sharing: "PINMELD_FEATURE_SHARING",
  boards: "PINMELD_FEATURE_BOARDS",
  kanban: "PINMELD_FEATURE_KANBAN",
  sites: "PINMELD_FEATURE_SITES",
  siteMaps: "PINMELD_FEATURE_SITE_MAPS",
  dataSources: "PINMELD_FEATURE_DATA_SOURCES",
  figma: "PINMELD_FEATURE_FIGMA",
  welcomeGuide: "PINMELD_FEATURE_WELCOME_GUIDE",
};

/** Instance admins turn major features on or off for everyone. Changes apply straight away. */
export function FeaturesSection() {
  const features = useQuery({ ...queries.admin.features(), select: (all) => all as FeatureSetting[] });
  const action = useAction();
  const preset = useConfiguredPresetName();

  const toggle = (feature: FeatureSetting, enabled: boolean) =>
    action.run(() => api.put("/api/admin/features", { body: { [feature.feature]: enabled } }));

  return (
    <section>
      <SectionTitle>Features</SectionTitle>
      <p className="mb-4 max-w-2xl text-sm text-muted-foreground">
        Turn features on or off for everyone on this server. Page comments are always on. Turning a feature off hides it
        in the web app and the extension and closes its live connections; nothing is deleted, and turning it back on
        brings everything back.
      </p>
      <ErrorText error={action.error ?? features.error} />
      {!features.data ? (
        <Loading />
      ) : (
        <>
          <FeaturePresets features={features.data} action={action} />
          <ul className="max-w-2xl divide-y rounded-xl border">
            {features.data.map((f) => (
              <li key={f.feature} className="flex items-start gap-3 px-4 py-3">
                <Checkbox
                  id={`feature-${f.feature}`}
                  className="mt-1"
                  checked={f.enabled}
                  disabled={action.pending}
                  onCheckedChange={(checked) => void toggle(f, checked === true)}
                />
                <label htmlFor={`feature-${f.feature}`} className="min-w-0 flex-1 cursor-pointer">
                  <span className="flex flex-wrap items-center gap-2 font-medium">
                    {f.name}
                    <Badge variant={f.enabled ? "secondary" : "outline"}>{f.enabled ? "On" : "Off"}</Badge>
                  </span>
                  <span className="mt-0.5 block text-sm text-muted-foreground">{f.description}</span>
                  <span className="mt-1 block text-xs text-muted-foreground">
                    {f.source === "Admin"
                      ? `Set by an administrator. The server's own setting is ${f.configured ? "on" : "off"}.`
                      : f.source === "Config"
                        ? `Off in the server's configuration (${ENV_NAMES[f.feature]}=false${preset ? `, or the ${preset} preset it starts from` : ""}). Turning it on here overrides that.`
                        : "On by default."}
                  </span>
                </label>
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}

import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { Input } from "@pinmeld/ui/components/input";
import { Label } from "@pinmeld/ui/components/label";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { Plus, RotateCcw, X } from "lucide-react";
import { type FormEvent, useEffect, useState } from "react";
import { ErrorText, Loading, SectionTitle } from "@/components/Layout";
import { api } from "@/lib/api";
import {
  BUILT_IN_LOOK,
  type DocLook,
  type DocTheme,
  LOOK_KINDS,
  type LookKind,
  resolveDocLook,
  textOn,
} from "@/lib/appearance";
import { queries } from "@/lib/queries";
import { useAction } from "@/lib/query";
import { IconSvg, useIcons } from "./docIcons";
import { IconPicker } from "./IconPicker";

/**
 * The settings for how things look: the instance's accent colour and default docs look (Admin → Appearance), and an
 * organisation's own docs look (its Docs look tab). Both edit a docs look with {@link DocLookEditor}.
 */

const KIND_LABELS: Record<LookKind, string> = {
  doc: "Docs",
  board: "Boards",
  kanban: "Kanbans",
  site: "Hosted sites",
  comment: "Comments (on the graph)",
  tag: "Tags",
};

/** The colour shown for a kind whose look leaves it to the theme. */
const THEME_COLOR = "currentColor";

/** A theme with nothing in it as null, as the server stores it. */
function orNull(theme: DocTheme): DocTheme | null {
  const empty =
    !theme.palette?.length && !Object.keys(theme.icons ?? {}).length && !Object.keys(theme.colors ?? {}).length;
  return empty ? null : theme;
}

/** Sets or clears (undefined) one kind's entry in a per-kind map. */
function withKind(map: Record<string, string> | null | undefined, kind: LookKind, value: string | null) {
  const next = { ...(map ?? {}) };
  if (value) next[kind] = value;
  else delete next[kind];
  return next;
}

/**
 * Edits a docs look: the picker's colours, and each kind's default icon and colour. Anything left unset shows what it
 * inherits (`inherited`, from `inheritedFrom`), and can be set back to that.
 */
export function DocLookEditor({
  value,
  onChange,
  inherited,
  inheritedFrom,
}: {
  value: DocTheme;
  onChange: (next: DocTheme) => void;
  inherited: DocLook;
  /** Where unset things come from, for the labels: "the server's look" or "the built-in look". */
  inheritedFrom: string;
}) {
  const library = useIcons();
  const [editing, setEditing] = useState<LookKind | null>(null);
  const ownPalette = value.palette ?? null;
  const palette = ownPalette ?? inherited.palette;
  const [adding, setAdding] = useState("#7c3aed");

  return (
    <div className="flex max-w-2xl flex-col gap-6">
      <div className="flex flex-col gap-2">
        <h3 className="text-sm font-medium">Colours in the icon picker</h3>
        <Label className="flex items-center gap-2 font-normal">
          <Checkbox
            checked={ownPalette !== null}
            onCheckedChange={(on) => onChange({ ...value, palette: on === true ? [...inherited.palette] : null })}
          />
          Choose its own colours
          {ownPalette === null && <span className="text-muted-foreground">(using {inheritedFrom})</span>}
        </Label>
        <div className={cn("flex flex-wrap items-center gap-2", ownPalette === null && "opacity-60")}>
          {palette.map((c) => (
            <span key={c} className="group relative">
              <span
                className="block size-7 rounded-full border-2 border-background ring-1 ring-border"
                style={{ background: c }}
                title={c}
              />
              {ownPalette !== null && palette.length > 1 && (
                <button
                  type="button"
                  aria-label={`Remove ${c}`}
                  className="absolute -top-1.5 -right-1.5 hidden size-4 place-items-center rounded-full bg-foreground text-background group-hover:grid"
                  onClick={() => onChange({ ...value, palette: palette.filter((x) => x !== c) })}
                >
                  <X className="size-3" />
                </button>
              )}
            </span>
          ))}
          {ownPalette !== null && palette.length < 24 && (
            <span className="flex items-center gap-1">
              <label
                className="relative size-7 cursor-pointer rounded-full ring-1 ring-border"
                style={{ background: adding }}
                title="Pick a colour to add"
              >
                <span className="sr-only">Colour to add</span>
                <input
                  type="color"
                  className="absolute inset-0 cursor-pointer opacity-0"
                  value={adding}
                  onChange={(e) => setAdding(e.target.value)}
                />
              </label>
              <Button
                type="button"
                variant="ghost"
                size="sm"
                disabled={palette.includes(adding)}
                onClick={() => onChange({ ...value, palette: [...palette, adding] })}
              >
                <Plus data-icon="inline-start" />
                Add
              </Button>
            </span>
          )}
        </div>
      </div>

      <div className="flex flex-col gap-2">
        <h3 className="text-sm font-medium">Defaults for each kind</h3>
        <p className="text-sm text-muted-foreground">
          What shows for things that haven't chosen their own icon or colour, in the sidebar, the doc header and the
          graph.
        </p>
        <div className="divide-y rounded-xl border">
          {LOOK_KINDS.map((kind) => {
            const ownIcon = value.icons?.[kind] ?? null;
            const ownColor = value.colors?.[kind] ?? null;
            const icon = ownIcon ?? inherited.icons[kind];
            const color = ownColor ?? inherited.colors[kind];
            const node = library?.get(icon);
            const own = ownIcon !== null || ownColor !== null;
            return (
              <div key={kind} className="flex items-center gap-3 px-3 py-2">
                <span className="grid size-8 place-items-center rounded-lg bg-muted">
                  {node && <IconSvg node={node} className="size-4" style={{ color: color ?? THEME_COLOR }} />}
                </span>
                <span className="min-w-0 flex-1">
                  <span className="block text-sm">{KIND_LABELS[kind]}</span>
                  <span className="block truncate text-xs text-muted-foreground">
                    {icon} · {color ?? "theme colour"}
                    {!own && ` (${inheritedFrom})`}
                  </span>
                </span>
                {own && (
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon-sm"
                    title={`Use ${inheritedFrom}`}
                    aria-label={`Use ${inheritedFrom} for ${KIND_LABELS[kind]}`}
                    onClick={() =>
                      onChange({
                        ...value,
                        icons: withKind(value.icons, kind, null),
                        colors: withKind(value.colors, kind, null),
                      })
                    }
                  >
                    <RotateCcw />
                  </Button>
                )}
                <Button type="button" variant="outline" size="sm" onClick={() => setEditing(kind)}>
                  Change
                </Button>
              </div>
            );
          })}
        </div>
      </div>

      {editing && (
        <IconPicker
          open
          onOpenChange={(open) => !open && setEditing(null)}
          title={KIND_LABELS[editing]}
          description={`The default icon and colour for ${KIND_LABELS[editing].toLowerCase()}. "Use defaults" goes back to ${inheritedFrom}.`}
          palette={palette}
          defaultIcon={inherited.icons[editing]}
          defaultColor={inherited.colors[editing]}
          value={{ icon: value.icons?.[editing] ?? null, color: value.colors?.[editing] ?? null }}
          onChange={(next) =>
            onChange({
              ...value,
              icons: withKind(value.icons, editing, next.icon),
              colors: withKind(value.colors, editing, next.color),
            })
          }
        />
      )}
    </div>
  );
}

/** Admin → Appearance: the accent colour across the apps, and the docs look organisations start from. */
export function AppearanceSection() {
  const appearance = useQuery(queries.appearance());
  if (appearance.error) return <ErrorText error={appearance.error} />;
  if (!appearance.data) return <Loading />;
  return <AppearanceForm saved={appearance.data} />;
}

function AppearanceForm({ saved }: { saved: { accent: string | null; docs: DocTheme | null } }) {
  const [accent, setAccent] = useState(saved.accent);
  const [docs, setDocs] = useState<DocTheme>(saved.docs ?? {});
  const [done, setDone] = useState(false);
  const { run, error, pending } = useAction();
  // biome-ignore lint/correctness/useExhaustiveDependencies: "Saved." goes once anything changes after saving
  useEffect(() => setDone(false), [accent, docs]);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const result = await run(() => api.put("/api/admin/appearance", { body: { accent, docs: orNull(docs) } }));
    setDone(result.ok);
  };
  const shownAccent = accent ?? "#6d28d9";

  return (
    <form onSubmit={submit}>
      <SectionTitle>Appearance</SectionTitle>
      <p className="mb-6 max-w-2xl text-sm text-muted-foreground">
        How Pinmeld looks for everyone on this server. Organisations can give their docs their own look on top of this
        one, from their Docs look tab.
      </p>

      <div className="mb-8 flex max-w-2xl flex-col gap-2">
        <h3 className="text-sm font-medium">Accent colour</h3>
        <p className="text-sm text-muted-foreground">Buttons, links, highlights and the selected item, everywhere.</p>
        <div className="flex flex-wrap items-center gap-3">
          <label
            className="relative size-9 cursor-pointer rounded-lg ring-1 ring-border"
            style={{ background: shownAccent }}
          >
            <span className="sr-only">Accent colour</span>
            <input
              type="color"
              className="absolute inset-0 cursor-pointer opacity-0"
              value={shownAccent}
              onChange={(e) => setAccent(e.target.value)}
            />
          </label>
          <Input
            className="w-32 font-mono"
            aria-label="Accent colour as #rrggbb"
            value={accent ?? ""}
            placeholder="Built in"
            onChange={(e) => setAccent(e.target.value.trim() || null)}
          />
          <span
            className="rounded-lg px-3 py-1.5 text-sm font-medium"
            style={{ background: shownAccent, color: /^#[0-9a-f]{6}$/i.test(shownAccent) ? textOn(shownAccent) : "" }}
          >
            Preview
          </span>
          {accent && (
            <Button type="button" variant="ghost" size="sm" onClick={() => setAccent(null)}>
              Use the built-in violet
            </Button>
          )}
        </div>
      </div>

      <SectionTitle>Default docs look</SectionTitle>
      <div className="mb-6">
        <DocLookEditor value={docs} onChange={setDocs} inherited={BUILT_IN_LOOK} inheritedFrom="the built-in look" />
      </div>

      <div className="flex items-center gap-3">
        <Button type="submit" disabled={pending}>
          Save
        </Button>
        {done && <span className="text-sm text-muted-foreground">Saved.</span>}
      </div>
      <ErrorText error={error} />
    </form>
  );
}

/** An organisation's Docs look tab: its own docs look, on top of the server's. */
export function OrgDocLookSection({ orgId }: { orgId: string }) {
  const own = useQuery(queries.docTheme(orgId));
  const appearance = useQuery(queries.appearance());
  if (own.error || appearance.error) return <ErrorText error={own.error ?? appearance.error} />;
  if (!own.data || !appearance.data) return <Loading />;
  return <OrgDocLookForm orgId={orgId} saved={own.data.theme ?? null} siteTheme={appearance.data.docs ?? null} />;
}

function OrgDocLookForm({
  orgId,
  saved,
  siteTheme,
}: {
  orgId: string;
  saved: DocTheme | null;
  siteTheme: DocTheme | null;
}) {
  const [theme, setTheme] = useState<DocTheme>(saved ?? {});
  const [done, setDone] = useState(false);
  const { run, error, pending } = useAction();
  // biome-ignore lint/correctness/useExhaustiveDependencies: "Saved." goes once anything changes after saving
  useEffect(() => setDone(false), [theme]);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const result = await run(() =>
      api.put("/api/orgs/{orgId}/doc-theme", { params: { path: { orgId } }, body: { theme: orNull(theme) } }),
    );
    setDone(result.ok);
  };

  return (
    <form onSubmit={submit}>
      <p className="mb-6 max-w-2xl text-sm text-muted-foreground">
        How this organisation's docs look where they haven't chosen their own icon or colour, and the colours its icon
        picker offers. Anything you leave alone follows the server's look.
      </p>
      <div className="mb-6">
        <DocLookEditor
          value={theme}
          onChange={setTheme}
          inherited={resolveDocLook(siteTheme)}
          inheritedFrom="the server's look"
        />
      </div>
      <div className="flex items-center gap-3">
        <Button type="submit" disabled={pending}>
          Save
        </Button>
        {orNull(theme) && (
          <Button type="button" variant="ghost" onClick={() => setTheme({})}>
            Use the server's look for everything
          </Button>
        )}
        {done && <span className="text-sm text-muted-foreground">Saved.</span>}
      </div>
      <ErrorText error={error} />
    </form>
  );
}

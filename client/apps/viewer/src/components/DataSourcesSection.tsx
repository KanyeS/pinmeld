import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { Field, FieldDescription, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { Textarea } from "@pinmeld/ui/components/textarea";
import { useQuery } from "@tanstack/react-query";
import { Database } from "lucide-react";
import { type FormEvent, useState } from "react";
import { ConfirmButton } from "@/components/ConfirmButton";
import { ErrorText } from "@/components/Layout";
import type { Project } from "@/lib/api";
import { timeAgo } from "@/lib/format";
import { queries } from "@/lib/queries";
import { useAction } from "@/lib/query";
import { navigate } from "@/lib/router";
import { type DataSource, type DataSourceKind, metricQueries, metricsApi } from "@/metrics/metricsApi";
import { SCHEMA_KINDS, schemaPath } from "@/metrics/schema/schemaApi";

interface Spaces {
  general: boolean;
  projectIds: string[];
}

/**
 * The organisation's data sources (Prometheus, sample data...): connect them, check them, and choose which doc spaces can
 * chart them. Secrets are written here and never shown again. Organisation Admins only.
 */
export function DataSourcesSection({ orgId }: { orgId: string }) {
  const sources = useQuery(metricQueries.sources(orgId));
  const kinds = useQuery(metricQueries.kinds(orgId));
  const projects = useQuery(queries.orgProjects(orgId));
  const { run, error } = useAction();
  const [tested, setTested] = useState<Record<string, string>>({});
  const [editing, setEditing] = useState<string | null>(null);

  const test = async (s: DataSource) => {
    const result = await run(() => metricsApi.testSource(orgId, s.id));
    if (result.ok)
      setTested((t) => ({ ...t, [s.id]: result.value.ok ? "Connected ✓" : `Failed: ${result.value.error}` }));
  };

  const live = (projects.data ?? []).filter((p) => !p.isArchived);

  return (
    <div className="max-w-3xl space-y-6">
      <p className="text-sm text-muted-foreground">
        Connect a data source once, then choose which spaces can chart it. People there add its charts to boards and
        docs; Pinmeld asks the source for them from the server, so passwords and tokens stay here. Sources on a private
        network need the server's administrator to allow that network.
      </p>
      <ErrorText error={error ?? sources.error} />

      <ul className="divide-y rounded-xl border empty:hidden">
        {sources.data?.map((s) => {
          const kind = kinds.data?.find((k) => k.kind === s.kind);
          return (
            <li key={s.id} className="space-y-3 px-4 py-3">
              <div className="flex flex-wrap items-start gap-3">
                <Database className="mt-0.5 size-5 shrink-0 text-muted-foreground" />
                <div className="min-w-0 flex-1">
                  <p className="flex flex-wrap items-center gap-2 font-medium">
                    {s.name} <Badge variant="outline">{kind?.name ?? s.kind}</Badge>
                  </p>
                  <p className="text-sm text-muted-foreground">
                    {s.settings.url ?? ""}
                    {s.settings.url ? " · " : ""}
                    {spacesText(s.spaces, live)}
                  </p>
                  {s.lastError && s.lastErrorAt && (!s.lastSuccessAt || s.lastErrorAt > s.lastSuccessAt) && (
                    <p className="text-sm text-destructive">
                      Failed {timeAgo(s.lastErrorAt)}: {s.lastError}
                    </p>
                  )}
                  {s.lastSuccessAt && (
                    <p className="text-xs text-muted-foreground">Last answered {timeAgo(s.lastSuccessAt)}</p>
                  )}
                  {tested[s.id] && <p className="text-xs">{tested[s.id]}</p>}
                </div>
                <div className="flex items-center gap-1">
                  {SCHEMA_KINDS.has(s.kind) && (
                    <Button
                      variant="ghost"
                      size="sm"
                      title="Its tables and how they relate"
                      onClick={() => navigate(schemaPath({ orgId, projectId: null }, s.id))}
                    >
                      Schema
                    </Button>
                  )}
                  <Button variant="ghost" size="sm" onClick={() => void test(s)}>
                    Test
                  </Button>
                  <Button variant="ghost" size="sm" onClick={() => setEditing(editing === s.id ? null : s.id)}>
                    {editing === s.id ? "Close" : "Edit"}
                  </Button>
                  <ConfirmButton
                    title={`Remove ${s.name}?`}
                    description="Its charts stop working everywhere and are deleted. Snapshots frozen in docs stay."
                    confirmLabel="Remove"
                    onConfirm={() => void run(() => metricsApi.deleteSource(orgId, s.id))}
                  >
                    Remove
                  </ConfirmButton>
                </div>
              </div>
              {editing === s.id && kind && (
                <EditSource orgId={orgId} source={s} kind={kind} projects={live} onDone={() => setEditing(null)} />
              )}
            </li>
          );
        })}
      </ul>

      {kinds.data && <AddSource orgId={orgId} kinds={kinds.data} projects={live} />}
    </div>
  );
}

function spacesText(spaces: Spaces, projects: Project[]): string {
  const names = [
    ...(spaces.general ? ["General"] : []),
    ...spaces.projectIds.map((id) => projects.find((p) => p.id === id)?.name).filter((n): n is string => !!n),
  ];
  return names.length ? `Charted in ${names.join(", ")}` : "Not shared with any space yet";
}

function SpacePicker({
  value,
  onChange,
  projects,
}: {
  value: Spaces;
  onChange: (s: Spaces) => void;
  projects: Project[];
}) {
  return (
    <fieldset className="space-y-2">
      <legend className="mb-1 text-sm font-medium">Spaces that can chart it</legend>
      <label className="flex items-center gap-2 text-sm">
        <Checkbox checked={value.general} onCheckedChange={(on) => onChange({ ...value, general: on === true })} />
        General
      </label>
      {projects.map((p) => (
        <label key={p.id} className="flex items-center gap-2 text-sm">
          <Checkbox
            checked={value.projectIds.includes(p.id)}
            onCheckedChange={(on) =>
              onChange({
                ...value,
                projectIds: on === true ? [...value.projectIds, p.id] : value.projectIds.filter((x) => x !== p.id),
              })
            }
          />
          {p.name}
        </label>
      ))}
    </fieldset>
  );
}

/** The kind's settings and secrets. Secrets show as "saved" and stay unless something is typed over them. */
function KindFields({
  kind,
  settings,
  setSettings,
  secrets,
  setSecrets,
  saved,
}: {
  kind: DataSourceKind;
  settings: Record<string, string>;
  setSettings: (s: Record<string, string>) => void;
  secrets: Record<string, string>;
  setSecrets: (s: Record<string, string>) => void;
  saved: string[];
}) {
  return (
    <>
      {kind.fields.map((f) => {
        const kept = f.secret && saved.includes(f.name);
        const common = {
          id: `ds-${f.name}`,
          autoComplete: "off",
          required: f.required && !kept,
          placeholder: kept
            ? f.multiline
              ? "Saved. Paste a new one to replace it."
              : "Saved. Type to replace it."
            : (f.placeholder ?? undefined),
          value: (f.secret ? secrets[f.name] : settings[f.name]) ?? "",
          onChange: (e: { target: { value: string } }) =>
            f.secret
              ? setSecrets({ ...secrets, [f.name]: e.target.value })
              : setSettings({ ...settings, [f.name]: e.target.value }),
        };
        return (
          <Field key={f.name}>
            <FieldLabel htmlFor={common.id}>{f.label}</FieldLabel>
            {f.multiline ? (
              <Textarea
                {...common}
                rows={4}
                spellCheck={false}
                className="max-h-28 font-mono text-xs [-webkit-text-security:disc] [field-sizing:fixed]"
              />
            ) : (
              <Input {...common} type={f.secret ? "password" : "text"} />
            )}
            {f.help && <FieldDescription>{f.help}</FieldDescription>}
          </Field>
        );
      })}
    </>
  );
}

function AddSource({ orgId, kinds, projects }: { orgId: string; kinds: DataSourceKind[]; projects: Project[] }) {
  const [kindName, setKindName] = useState(kinds[0]?.kind ?? "");
  const kind = kinds.find((k) => k.kind === kindName);
  const [name, setName] = useState("");
  const [settings, setSettings] = useState<Record<string, string>>({});
  const [secrets, setSecrets] = useState<Record<string, string>>({});
  const [spaces, setSpaces] = useState<Spaces>({ general: false, projectIds: [] });
  const { run, error, pending } = useAction();

  const add = async (e: FormEvent) => {
    e.preventDefault();
    if (!kind) return;
    const created = await run(() =>
      metricsApi.createSource(orgId, { kind: kind.kind, name: name.trim() || kind.name, settings, secrets, spaces }),
    );
    if (created.ok) {
      setName("");
      setSettings({});
      setSecrets({});
    }
  };

  return (
    <form onSubmit={add} className="space-y-4 rounded-xl border p-4">
      <h3 className="font-heading font-semibold">Connect a data source</h3>
      <div className="flex flex-wrap gap-2">
        {kinds.map((k) => (
          <Button
            key={k.kind}
            type="button"
            variant={kindName === k.kind ? "default" : "outline"}
            size="sm"
            onClick={() => {
              setKindName(k.kind);
              setSettings({});
              setSecrets({});
            }}
          >
            {k.name}
          </Button>
        ))}
      </div>
      {kind?.kind === "sample" && (
        <p className="text-sm text-muted-foreground">
          Made-up numbers for a small shop (visits, orders, page times), to try charts without connecting anything.
        </p>
      )}
      {kind?.thisServerUrl && (
        <div className="flex flex-wrap items-center gap-2 rounded-lg bg-muted/50 p-3 text-sm">
          <span className="min-w-0 flex-1 text-muted-foreground">
            This server has its own Prometheus, watching how Pinmeld is used. As an instance administrator you can
            connect it, to chart the server on a board.
          </span>
          <Button
            type="button"
            size="sm"
            variant="outline"
            onClick={() => {
              setName("This server");
              setSettings({ url: kind.thisServerUrl ?? "" });
              setSecrets({});
            }}
          >
            Use this server's Prometheus
          </Button>
        </div>
      )}
      <Field>
        <FieldLabel htmlFor="ds-name">Name</FieldLabel>
        <Input
          id="ds-name"
          maxLength={100}
          placeholder={kind?.name}
          value={name}
          onChange={(e) => setName(e.target.value)}
        />
      </Field>
      {kind && (
        <KindFields
          kind={kind}
          settings={settings}
          setSettings={setSettings}
          secrets={secrets}
          setSecrets={setSecrets}
          saved={[]}
        />
      )}
      <SpacePicker value={spaces} onChange={setSpaces} projects={projects} />
      <div className="flex items-center gap-3">
        <Button type="submit" disabled={pending || !kind}>
          Connect
        </Button>
        <ErrorText error={error} />
      </div>
    </form>
  );
}

function EditSource({
  orgId,
  source,
  kind,
  projects,
  onDone,
}: {
  orgId: string;
  source: DataSource;
  kind: DataSourceKind;
  projects: Project[];
  onDone: () => void;
}) {
  const [name, setName] = useState(source.name);
  const [settings, setSettings] = useState<Record<string, string>>({ ...source.settings });
  const [secrets, setSecrets] = useState<Record<string, string>>({});
  const [spaces, setSpaces] = useState<Spaces>({
    general: source.spaces.general,
    projectIds: [...source.spaces.projectIds],
  });
  const { run, error, pending } = useAction();

  const save = async (e: FormEvent) => {
    e.preventDefault();
    // Only secrets that were typed change; the rest stay as they are.
    const changed = Object.fromEntries(Object.entries(secrets).filter(([, v]) => v !== ""));
    const saved = await run(async () => {
      await metricsApi.updateSource(orgId, source.id, { name: name.trim(), settings, secrets: changed });
      return metricsApi.setSpaces(orgId, source.id, spaces);
    });
    if (saved.ok) onDone();
  };

  const forget = (field: string) => run(() => metricsApi.updateSource(orgId, source.id, { secrets: { [field]: "" } }));

  return (
    <form onSubmit={save} className="space-y-4 rounded-lg bg-muted/40 p-3">
      <Field>
        <FieldLabel htmlFor="ds-edit-name">Name</FieldLabel>
        <Input id="ds-edit-name" required maxLength={100} value={name} onChange={(e) => setName(e.target.value)} />
      </Field>
      <KindFields
        kind={kind}
        settings={settings}
        setSettings={setSettings}
        secrets={secrets}
        setSecrets={setSecrets}
        saved={source.secretsSet}
      />
      {source.secretsSet.length > 0 && (
        <p className="flex flex-wrap items-center gap-2 text-xs text-muted-foreground">
          Saved:
          {source.secretsSet.map((f) => (
            <Button key={f} type="button" variant="outline" size="xs" onClick={() => void forget(f)}>
              Forget {kind.fields.find((k) => k.name === f)?.label ?? f}
            </Button>
          ))}
        </p>
      )}
      <SpacePicker value={spaces} onChange={setSpaces} projects={projects} />
      <div className="flex items-center gap-3">
        <Button type="submit" disabled={pending}>
          Save
        </Button>
        <Button type="button" variant="ghost" onClick={onDone}>
          Cancel
        </Button>
        <ErrorText error={error} />
      </div>
    </form>
  );
}

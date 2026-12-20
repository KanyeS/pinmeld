import { publicOrigin } from "@pinmeld/docs/host";
import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { Textarea } from "@pinmeld/ui/components/textarea";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  AlertTriangle,
  Ban,
  CheckCircle2,
  ExternalLink,
  FileArchive,
  Info,
  Network,
  ShieldCheck,
  Trash2,
  Upload,
  XCircle,
} from "lucide-react";
import { type DragEvent, useRef, useState } from "react";
import { ConfirmButton } from "@/components/ConfirmButton";
import { ErrorText, Loading } from "@/components/Layout";
import { usePageTour } from "@/components/tour/usePageTour";
import { TitleRow } from "@/docs/doc-view/DocHeader";
import { docsApi } from "@/lib/docsApi";
import { dateTime, formatBytes } from "@/lib/format";
import { useMe } from "@/lib/me";
import { queries } from "@/lib/queries";
import { Link, navigate } from "@/lib/router";
import { useDocVisit } from "../docs/DocActivity";
import { FigmaImport } from "./FigmaImport";
import { MapSiteButton } from "./MapSiteButton";
import {
  MAX_SITE_DESCRIPTION,
  type SiteFinding,
  SiteRefusedError,
  type SiteVersion,
  siteApi,
  siteQueries,
  uploadSite,
} from "./siteApi";

/**
 * A hosted site: a built prototype uploaded as a zip. Shows what can be hosted, takes uploads, lists the versions with
 * what the checks found, and opens the site in a new tab, where people comment on it with the extension.
 */
export function SiteView({ orgId, docId }: { orgId: string; docId: string }) {
  const { me } = useMe();
  const info = useQuery(queries.doc(docId));
  useDocVisit(docId); // counts in the doc's activity, shown on the graph
  const site = useQuery(siteQueries.site(docId));
  usePageTour("site", !!info.data && !!site.data);
  const client = useQueryClient();
  const [error, setError] = useState<Error | null>(null);
  const [refused, setRefused] = useState<SiteFinding[] | null>(null);
  const [uploading, setUploading] = useState(false);
  const [notes, setNotes] = useState<SiteFinding[] | null>(null);

  if (info.error || site.error) return <ErrorText error={info.error ?? site.error} />;
  if (!info.data || !site.data)
    return (
      <div className="p-6 xl:col-span-2">
        <Loading />
      </div>
    );

  const live = site.data.versions.find((v) => v.live);
  const refresh = () =>
    Promise.all([
      client.invalidateQueries({ queryKey: ["sites"] }),
      client.invalidateQueries({ queryKey: queries.doc(docId).queryKey }),
    ]);

  const upload = async (file: File) => {
    setError(null);
    setRefused(null);
    setUploading(true);
    try {
      await uploadSite(docId, file);
      await refresh();
    } catch (e) {
      if (e instanceof SiteRefusedError) setRefused(e.findings);
      else setError(e as Error);
    } finally {
      setUploading(false);
    }
  };

  const makeLive = async (number: number) => {
    setError(null);
    try {
      await siteApi.makeLive(docId, number);
      await refresh();
    } catch (e) {
      setError(e as Error);
    }
  };

  const remove = async () => {
    try {
      await docsApi.delete(info.data.id, info.data.version);
      navigate(`/orgs/${orgId}/docs`);
    } catch (e) {
      setError(e as Error);
    }
  };

  return (
    <main className="mx-auto w-full max-w-3xl px-6 py-6 xl:col-span-2">
      <header className="flex flex-wrap items-center gap-2">
        <div className="min-w-0 flex-1 [&_.doc-title-input]:text-xl [&>div]:mt-0">
          <TitleRow info={info.data} canEdit={site.data.canUpload && !!info.data.canManage} onError={setError} />
        </div>
        {live ? (
          <Button data-tour="site-open" render={<a href={site.data.url} target="_blank" rel="noopener noreferrer" />}>
            <ExternalLink data-icon="inline-start" />
            Open site
          </Button>
        ) : (
          <Button disabled title="Upload a version first" data-tour="site-open">
            <ExternalLink data-icon="inline-start" />
            Open site
          </Button>
        )}
        {live && me.features.siteMaps && (
          <span className="contents" data-tour="site-map">
            <MapSiteButton
              siteUrl={new URL(site.data.url, publicOrigin()).href}
              title={info.data.title}
              orgId={orgId}
              projectId={info.data.projectId ?? null}
            />
          </span>
        )}
        {info.data.canManage && (
          <ConfirmButton
            title={`Delete "${info.data.title}"?`}
            description="The site stops being served, and its address stops working. Comments left on it stay in their product. You can restore it from Deleted docs at the bottom of the sidebar."
            confirmLabel="Delete site"
            onConfirm={() => void remove()}
          >
            <Trash2 />
          </ConfirmButton>
        )}
      </header>

      <Description
        key={site.data.description ?? ""}
        docId={docId}
        initial={site.data.description ?? ""}
        canEdit={site.data.canUpload}
        onSaved={refresh}
        onError={setError}
      />
      <ErrorText error={error} />
      {refused && <Findings title="The upload was refused" findings={refused} />}
      {notes && notes.length > 0 && <Findings title="Built from Figma, but" findings={notes} />}

      {live ? (
        <p className="mt-4 text-sm text-muted-foreground">
          Open the site and comment on it with the Pinmeld extension, as on any page. Everyone sees a short warning that
          it isn't part of Pinmeld before it opens. Comments left on it show next to it in the{" "}
          <Link to={`/orgs/${orgId}/graph`}>graph</Link>.
        </p>
      ) : (
        site.data.versions.length === 0 && <Requirements />
      )}

      {site.data.canUpload && <Dropzone uploading={uploading} onFile={(f) => void upload(f)} />}
      {site.data.canUpload && me.features.figma && (
        <FigmaImport
          docId={docId}
          source={site.data.figma}
          onBuilt={(built) => {
            setRefused(null);
            setNotes(built);
            return refresh();
          }}
          onRefused={(findings) => {
            setNotes(null);
            setRefused(findings);
          }}
          onError={setError}
        />
      )}

      {site.data.versions.length > 0 && (
        <section className="mt-8" data-tour="site-versions">
          <h2 className="mb-3 font-heading text-base font-semibold">Versions</h2>
          <ul className="space-y-3">
            {site.data.versions.map((v) => (
              <VersionCard
                key={v.number}
                version={v}
                canMakeLive={site.data.canUpload && !v.live && v.scanStatus !== "blocked"}
                onMakeLive={() => void makeLive(v.number)}
              />
            ))}
          </ul>
          <p className="mt-3 text-xs text-muted-foreground">
            The three newest uploads are kept. The address stays the same for every version, so comments stay on the
            site.
          </p>
        </section>
      )}

      {site.data.versions.length > 0 && (
        <details className="mt-8 text-sm">
          <summary className="cursor-pointer font-medium">What can be hosted?</summary>
          <Requirements />
        </details>
      )}
    </main>
  );
}

/** What the site is, shown in the list of sites. Saved when the box loses focus. */
function Description({
  docId,
  initial,
  canEdit,
  onSaved,
  onError,
}: {
  docId: string;
  initial: string;
  canEdit: boolean;
  onSaved: () => Promise<unknown>;
  onError: (e: Error | null) => void;
}) {
  const [value, setValue] = useState(initial);
  const [saving, setSaving] = useState(false);
  if (!canEdit)
    return initial ? <p className="mt-3 whitespace-pre-line text-sm text-muted-foreground">{initial}</p> : null;

  const save = async () => {
    const next = value.trim();
    if (next === initial) return;
    setSaving(true);
    try {
      await siteApi.setDescription(docId, next);
      onError(null);
      await onSaved();
    } catch (e) {
      onError(e as Error);
    } finally {
      setSaving(false);
    }
  };
  return (
    <div className="mt-3">
      <Textarea
        aria-label="Description"
        placeholder="What is this prototype, and what should people look at? Shown in the list of sites."
        className="min-h-16 text-sm"
        value={value}
        maxLength={MAX_SITE_DESCRIPTION}
        onChange={(e) => setValue(e.target.value)}
        onBlur={() => void save()}
      />
      {saving && <p className="mt-1 text-xs text-muted-foreground">Saving…</p>}
    </div>
  );
}

/** What a site needs to work here, said before anyone uploads. */
function Requirements() {
  return (
    <div className="mt-4 rounded-lg border bg-muted/40 p-4 text-sm">
      <h2 className="mb-2 flex items-center gap-2 font-medium">
        <Info className="size-4" />
        Before you upload
      </h2>
      <ul className="list-disc space-y-1.5 pl-5 text-muted-foreground">
        <li>
          Upload the <strong className="text-foreground">built</strong> site as a zip, for example Vite's{" "}
          <code>dist</code> folder, with an <code>index.html</code> at the top. Not the source code.
        </li>
        <li>
          It must run as plain files with no backend of its own. Try it first with <code>npx serve dist</code> and your
          backend switched off:{" "}
          <strong className="text-foreground">if it doesn't work that way, it won't work here.</strong>
        </li>
        <li>
          Sites that need sign-in, a database, server code or secret keys won't run. Anything in the files is visible to
          everyone who opens the site.
        </li>
        <li>Saved data (localStorage, cookies) only lasts until the page is reloaded.</li>
        <li>
          For the fewest surprises, build with <code>base: './'</code> in <code>vite.config</code>.
        </li>
      </ul>
      <p className="mt-3 flex items-start gap-2 text-xs text-muted-foreground">
        <ShieldCheck className="mt-0.5 size-3.5 shrink-0" />
        Each site runs sandboxed: it can't reach Pinmeld, your session or anything else here, and it can only load from
        the addresses its own files name.
      </p>
    </div>
  );
}

function Dropzone({ uploading, onFile }: { uploading: boolean; onFile: (file: File) => void }) {
  const input = useRef<HTMLInputElement>(null);
  const [over, setOver] = useState(false);
  const drop = (e: DragEvent) => {
    e.preventDefault();
    setOver(false);
    const file = e.dataTransfer.files[0];
    if (file && !uploading) onFile(file);
  };
  return (
    <button
      type="button"
      disabled={uploading}
      data-tour="site-upload"
      onClick={() => input.current?.click()}
      onDragOver={(e) => {
        e.preventDefault();
        setOver(true);
      }}
      onDragLeave={() => setOver(false)}
      onDrop={drop}
      className={cn(
        "mt-6 flex w-full flex-col items-center gap-2 rounded-lg border-2 border-dashed p-8 text-sm text-muted-foreground transition-colors",
        over ? "border-primary bg-primary/5" : "hover:bg-muted/50",
        uploading && "cursor-wait opacity-70",
      )}
    >
      {uploading ? <Loading /> : <Upload className="size-6" />}
      <span className="font-medium text-foreground">
        {uploading ? "Uploading and checking…" : "Drop the built site's .zip here, or choose one"}
      </span>
      <span className="text-xs">At most 100 MB zipped. A new upload goes live once it passes the checks.</span>
      <input
        ref={input}
        type="file"
        accept=".zip,application/zip"
        className="hidden"
        onChange={(e) => {
          const file = e.target.files?.[0];
          e.target.value = "";
          if (file) onFile(file);
        }}
      />
    </button>
  );
}

const STATUS = {
  clean: { label: "Checks passed", icon: CheckCircle2, className: "text-emerald-600 dark:text-emerald-400" },
  warnings: { label: "Warnings", icon: AlertTriangle, className: "text-amber-600 dark:text-amber-400" },
  blocked: { label: "Blocked", icon: Ban, className: "text-destructive" },
} as const;

function VersionCard({
  version: v,
  canMakeLive,
  onMakeLive,
}: {
  version: SiteVersion;
  canMakeLive: boolean;
  onMakeLive: () => void;
}) {
  const status = STATUS[v.scanStatus];
  const shown = v.findings.filter((f) => f.severity !== "info");
  const notes = v.findings.filter((f) => f.severity === "info");
  return (
    <li className={cn("rounded-lg border p-4", v.live && "border-primary/50")}>
      <div className="flex flex-wrap items-center gap-2">
        <FileArchive className="size-4 text-muted-foreground" />
        <span className="font-medium">Version {v.number}</span>
        {v.live && <Badge>Live</Badge>}
        <span className={cn("flex items-center gap-1 text-xs", status.className)}>
          <status.icon className="size-3.5" />
          {status.label}
        </span>
        <span className="ml-auto text-xs text-muted-foreground">
          {v.fileCount} files · {formatBytes(v.bytes)} · {v.uploadedBy.displayName}, {dateTime(v.createdAt)}
        </span>
        {canMakeLive && (
          <Button size="sm" variant="outline" onClick={onMakeLive}>
            Make live
          </Button>
        )}
      </div>
      {shown.length > 0 && <FindingList findings={shown} />}
      {(notes.length > 0 || v.externalHosts.length > 0) && (
        <details className="mt-2 text-xs text-muted-foreground">
          <summary className="cursor-pointer">More about the checks</summary>
          {notes.length > 0 && <FindingList findings={notes} />}
          {v.externalHosts.length > 0 && (
            <p className="mt-2 flex items-start gap-1.5">
              <Network className="mt-0.5 size-3.5 shrink-0" />
              <span>
                Besides its own files and common font and library hosts, the site may load from:{" "}
                {v.externalHosts.join(", ")}.
              </span>
            </p>
          )}
        </details>
      )}
    </li>
  );
}

function Findings({ title, findings }: { title: string; findings: SiteFinding[] }) {
  return (
    <div className="mt-4 rounded-lg border border-destructive/40 bg-destructive/5 p-4">
      <h2 className="flex items-center gap-2 text-sm font-medium text-destructive">
        <XCircle className="size-4" />
        {title}
      </h2>
      <FindingList findings={findings} />
    </div>
  );
}

const FINDING_ICONS = { refused: XCircle, blocked: Ban, warning: AlertTriangle, info: Info } as const;

function FindingList({ findings }: { findings: SiteFinding[] }) {
  return (
    <ul className="mt-2 space-y-2 text-sm">
      {findings.map((f) => {
        const Icon = FINDING_ICONS[f.severity];
        return (
          <li key={`${f.severity}:${f.title}`} className="flex gap-2">
            <Icon
              className={cn(
                "mt-0.5 size-4 shrink-0",
                f.severity === "warning" && "text-amber-600 dark:text-amber-400",
                (f.severity === "refused" || f.severity === "blocked") && "text-destructive",
                f.severity === "info" && "text-muted-foreground",
              )}
            />
            <div>
              <div className="font-medium">{f.title}</div>
              {f.detail && <div className="text-muted-foreground">{f.detail}</div>}
              {f.link && (
                <a href={f.link} target="_blank" rel="noopener noreferrer" className="text-xs underline">
                  Advisory
                </a>
              )}
            </div>
          </li>
        );
      })}
    </ul>
  );
}

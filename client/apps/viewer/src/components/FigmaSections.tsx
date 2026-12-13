import type { FigmaAvailableFrameResponse, FigmaFileResponse } from "@pinmeld/api";
import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { Field, FieldDescription, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Textarea } from "@pinmeld/ui/components/textarea";
import { useQuery } from "@tanstack/react-query";
import { ExternalLink, Frame, RefreshCw } from "lucide-react";
import { type FormEvent, useState } from "react";
import { ConfirmButton } from "@/components/ConfirmButton";
import { GuideLink } from "@/components/GuideLink";
import { ErrorText, Loading, SectionTitle } from "@/components/Layout";
import { TRACKER_ACCOUNTS_PATH } from "@/components/TrackerAccounts";
import { api } from "@/lib/api";
import { dateTime, timeAgo } from "@/lib/format";
import { queries } from "@/lib/queries";
import { useAction } from "@/lib/query";

/**
 * An organisation's Figma settings (organisation Admins): the account Pinmeld reads files and renders frames with, and the
 * projects that can link Figma files.
 */
export function OrgFigmaSection({ orgId }: { orgId: string }) {
  const connection = useQuery(queries.figmaConnection(orgId));
  const members = useQuery(queries.orgMembers(orgId));
  const projects = useQuery(queries.orgProjects(orgId));
  const action = useAction();
  const [token, setToken] = useState("");
  const [expires, setExpires] = useState<string | null>(null);
  const [renderUser, setRenderUser] = useState<string | null>(null);
  const [allProjects, setAllProjects] = useState<boolean | null>(null);
  const [chosen, setChosen] = useState<string[] | null>(null);

  const c = connection.data;
  if (!c) return connection.error ? <ErrorText error={connection.error} /> : <Loading />;

  const expiresValue = expires ?? c.tokenExpiresAt?.slice(0, 10) ?? "";
  const renderValue = renderUser ?? c.renderUserId ?? "";
  const all = allProjects ?? c.allProjects;
  const projectIds = chosen ?? c.projectIds;

  const save = async (e: FormEvent) => {
    e.preventDefault();
    const result = await action.run(() =>
      api.put("/api/orgs/{orgId}/figma", {
        params: { path: { orgId } },
        body: {
          token: token.trim() || null,
          clearToken: false,
          tokenExpiresAt: expiresValue ? new Date(`${expiresValue}T00:00:00Z`).toISOString() : null,
          renderUserId: renderValue || null,
          allProjects: all,
          projectIds: all ? [] : projectIds,
        },
      }),
    );
    if (result.ok) {
      setToken("");
      setExpires(null);
      setRenderUser(null);
      setAllProjects(null);
      setChosen(null);
    }
  };

  return (
    <section className="max-w-2xl">
      <SectionTitle>Figma</SectionTitle>
      <p className="mb-4 text-sm text-muted-foreground">
        Pinmeld renders the frames of linked Figma files and keeps the pictures until the file changes. Figma gives
        accounts with a View or Collab seat only a few file reads a month, so choose an account with a Full or Dev seat
        to render with. <GuideLink section="figma" />
      </p>
      {!c.appAvailable && (
        <p className="mb-4 rounded-xl border border-dashed px-4 py-3 text-sm text-muted-foreground">
          People can't connect their own Figma accounts yet: a server administrator sets up the Figma app under Admin →
          Tracker apps. A personal access token below works without it.
        </p>
      )}
      <ErrorText error={action.error} />
      <form onSubmit={(e) => void save(e)} className="space-y-4">
        <Field>
          <FieldLabel htmlFor="figma-token">Personal access token</FieldLabel>
          <Input
            id="figma-token"
            type="password"
            autoComplete="off"
            value={token}
            onChange={(e) => setToken(e.target.value)}
            placeholder={
              c.hasToken ? `Saved, for ${c.tokenLogin ?? "a Figma account"}. Paste a new one to replace it.` : "figd_…"
            }
          />
          <FieldDescription>
            From Figma → Settings → Security → Personal access tokens, with File content and File metadata read access.
            Pinmeld checks it with Figma before saving.
          </FieldDescription>
          {c.tokenExpiresSoon && c.tokenExpiresAt && (
            <p className="text-sm text-destructive">The token expires {dateTime(c.tokenExpiresAt)}. Make a new one.</p>
          )}
        </Field>
        {(c.hasToken || token) && (
          <Field>
            <FieldLabel htmlFor="figma-token-expires">Token expires</FieldLabel>
            <Input
              id="figma-token-expires"
              type="date"
              value={expiresValue}
              onChange={(e) => setExpires(e.target.value)}
              className="w-48"
            />
            <FieldDescription>As chosen when it was made, so you're warned two weeks before.</FieldDescription>
          </Field>
        )}
        <Field>
          <FieldLabel htmlFor="figma-render-user">Or render with a member's connected Figma account</FieldLabel>
          <NativeSelect id="figma-render-user" value={renderValue} onChange={(e) => setRenderUser(e.target.value)}>
            <NativeSelectOption value="">Nobody chosen</NativeSelectOption>
            {members.data?.map((m) => (
              <NativeSelectOption key={m.userId} value={m.userId}>
                {m.displayName} ({m.email})
              </NativeSelectOption>
            ))}
          </NativeSelect>
          <FieldDescription>
            Used when there's no token. They connect Figma under Settings → Connected accounts first. With neither,
            files are read with the account of whoever links them.
          </FieldDescription>
        </Field>
        <Field>
          <div className="flex items-center gap-2">
            <Checkbox id="figma-all-projects" checked={all} onCheckedChange={(v) => setAllProjects(v === true)} />
            <FieldLabel htmlFor="figma-all-projects">Every product can link Figma files</FieldLabel>
          </div>
          {!all && (
            <ul className="mt-2 max-h-56 divide-y overflow-auto rounded-xl border">
              {projects.data?.map((p) => (
                <li key={p.id} className="flex items-center gap-2 px-3 py-2">
                  <Checkbox
                    id={`figma-project-${p.id}`}
                    checked={projectIds.includes(p.id)}
                    onCheckedChange={(v) =>
                      setChosen(v === true ? [...projectIds, p.id] : projectIds.filter((id) => id !== p.id))
                    }
                  />
                  <label htmlFor={`figma-project-${p.id}`} className="text-sm">
                    {p.name}
                  </label>
                </li>
              ))}
            </ul>
          )}
        </Field>
        <div className="flex flex-wrap items-center gap-2">
          <Button type="submit" disabled={action.pending}>
            Save
          </Button>
          {c.hasToken && (
            <Button
              type="button"
              variant="ghost"
              disabled={action.pending}
              onClick={() =>
                void action.run(() =>
                  api.put("/api/orgs/{orgId}/figma", {
                    params: { path: { orgId } },
                    body: {
                      token: null,
                      clearToken: true,
                      tokenExpiresAt: null,
                      renderUserId: c.renderUserId ?? null,
                      allProjects: c.allProjects,
                      projectIds: c.projectIds,
                    },
                  }),
                )
              }
            >
              Forget the token
            </Button>
          )}
          {c.exists && (
            <ConfirmButton
              title="Remove the Figma settings?"
              description="Linked files stay linked. Frames not rendered yet are rendered with the account of whoever looks at them, if they've connected Figma."
              confirmLabel="Remove"
              onConfirm={() =>
                void action.run(() => api.delete("/api/orgs/{orgId}/figma", { params: { path: { orgId } } }))
              }
            >
              Remove settings
            </ConfirmButton>
          )}
        </div>
        {c.lastError && <p className="text-sm text-destructive">{c.lastError}</p>}
      </form>
    </section>
  );
}

/** The Figma files linked to a project (project Admins): link one, choose its frames and the pages they're designs for. */
export function ProjectFigmaSection({ projectId }: { projectId: string }) {
  const files = useQuery(queries.figmaFiles(projectId));
  const features = useQuery(queries.features(projectId));
  const action = useAction();
  const [url, setUrl] = useState("");
  const [featureId, setFeatureId] = useState("");
  const [picking, setPicking] = useState<{ fileId: string; available: FigmaAvailableFrameResponse[] } | null>(null);

  const link = async (e: FormEvent) => {
    e.preventDefault();
    const result = await action.run(() =>
      api.post("/api/projects/{projectId}/figma/files", {
        params: { path: { projectId } },
        body: { url: url.trim(), featureId: featureId || null },
      }),
    );
    if (result.ok) {
      setUrl("");
      setPicking({ fileId: result.value.file.id, available: result.value.available });
    }
  };

  return (
    <section className="mt-10 max-w-3xl space-y-4">
      <div>
        <h2 className="flex items-center gap-2 font-heading text-base font-semibold">
          <Frame className="size-4" /> Figma
        </h2>
        <p className="text-sm text-muted-foreground">
          Link the Figma files this product is built from and choose the frames to show. A frame is a design for the
          pages its patterns match, or for its file's feature. <GuideLink section="figma" />
        </p>
      </div>
      <ErrorText error={action.error ?? files.error} />
      <FigmaAccountHint error={action.error} />
      <ul className="space-y-3 empty:hidden">
        {files.data?.map((f) => (
          <FigmaFileRow
            key={f.id}
            projectId={projectId}
            file={f}
            features={features.data ?? []}
            onPick={(available) => setPicking({ fileId: f.id, available })}
            picking={picking?.fileId === f.id ? picking.available : null}
            onPicked={() => setPicking(null)}
          />
        ))}
      </ul>
      <form onSubmit={(e) => void link(e)} className="flex flex-wrap items-end gap-2">
        <Field className="min-w-72 flex-1">
          <FieldLabel htmlFor="figma-url">Figma file or frame address</FieldLabel>
          <Input
            id="figma-url"
            value={url}
            onChange={(e) => setUrl(e.target.value)}
            placeholder="https://www.figma.com/design/…"
            required
          />
        </Field>
        <Field className="w-56">
          <FieldLabel htmlFor="figma-feature">Feature</FieldLabel>
          <NativeSelect id="figma-feature" value={featureId} onChange={(e) => setFeatureId(e.target.value)}>
            <NativeSelectOption value="">The whole product</NativeSelectOption>
            {features.data?.map((x) => (
              <NativeSelectOption key={x.id} value={x.id}>
                {x.name}
              </NativeSelectOption>
            ))}
          </NativeSelect>
        </Field>
        <Button type="submit" disabled={action.pending || !url.trim()}>
          Link file
        </Button>
      </form>
    </section>
  );
}

/** When Figma needs an account Pinmeld doesn't have, says where to connect one. */
function FigmaAccountHint({ error }: { error: Error | null | undefined }) {
  const body = (error as { body?: { type?: string } } | null | undefined)?.body;
  if (body?.type !== "figma-account-needed") return null;
  return (
    <p className="text-sm">
      <a className="underline" href={TRACKER_ACCOUNTS_PATH}>
        Connect your Figma account
      </a>{" "}
      and try again.
    </p>
  );
}

function FigmaFileRow({
  projectId,
  file,
  features,
  picking,
  onPick,
  onPicked,
}: {
  projectId: string;
  file: FigmaFileResponse;
  features: { id: string; name: string }[];
  picking: FigmaAvailableFrameResponse[] | null;
  onPick: (available: FigmaAvailableFrameResponse[]) => void;
  onPicked: () => void;
}) {
  const action = useAction();
  const path = { params: { path: { projectId, fileId: file.id } } };

  /** Saves the file's feature and frames; frames left out are dropped. */
  const save = (frames: { nodeId: string; pagePatterns: string[] }[], featureId = file.featureId ?? null) =>
    action.run(() =>
      api.put("/api/projects/{projectId}/figma/files/{fileId}", { ...path, body: { featureId, frames } }),
    );

  const current = () => file.frames.map((f) => ({ nodeId: f.nodeId, pagePatterns: f.pagePatterns }));

  const choose = async () => {
    const result = await action.run(() => api.get("/api/projects/{projectId}/figma/files/{fileId}/available", path));
    if (result.ok) onPick(result.value);
  };

  return (
    <li className="rounded-xl border px-4 py-3">
      <div className="flex flex-wrap items-start gap-3">
        <div className="min-w-0 flex-1">
          <p className="flex flex-wrap items-center gap-2 font-medium">
            {file.name}
            <a
              href={file.url}
              target="_blank"
              rel="noopener noreferrer"
              className="text-muted-foreground"
              title="Open in Figma"
            >
              <ExternalLink className="size-3.5" />
            </a>
            {file.featureId && (
              <Badge variant="outline">{features.find((x) => x.id === file.featureId)?.name ?? "Feature"}</Badge>
            )}
          </p>
          <p className="text-xs text-muted-foreground">
            {file.frames.length === 1 ? "1 frame" : `${file.frames.length} frames`}
            {file.checkedAt && ` · checked ${timeAgo(file.checkedAt)}`}
          </p>
          {file.lastError && <p className="text-sm text-destructive">{file.lastError}</p>}
        </div>
        <div className="flex flex-wrap items-center gap-1">
          <NativeSelect
            aria-label="Feature"
            value={file.featureId ?? ""}
            disabled={action.pending}
            onChange={(e) => void save(current(), e.target.value || null)}
          >
            <NativeSelectOption value="">The whole product</NativeSelectOption>
            {features.map((x) => (
              <NativeSelectOption key={x.id} value={x.id}>
                {x.name}
              </NativeSelectOption>
            ))}
          </NativeSelect>
          <Button variant="ghost" size="sm" disabled={action.pending} onClick={() => void choose()}>
            Choose frames
          </Button>
          <Button
            variant="ghost"
            size="sm"
            title="Ask Figma whether the file changed"
            disabled={action.pending}
            onClick={() =>
              void action.run(() => api.post("/api/projects/{projectId}/figma/files/{fileId}/check", path))
            }
          >
            <RefreshCw className="size-3.5" />
          </Button>
          <ConfirmButton
            title={`Unlink ${file.name}?`}
            description="Its frames disappear from Pinmeld, with their pictures. Nothing changes in Figma."
            confirmLabel="Unlink"
            onConfirm={() => void action.run(() => api.delete("/api/projects/{projectId}/figma/files/{fileId}", path))}
          >
            Unlink
          </ConfirmButton>
        </div>
      </div>
      <ErrorText error={action.error} />
      <FigmaAccountHint error={action.error} />
      {picking && (
        <FramePicker
          available={picking}
          chosen={file.frames.map((f) => f.nodeId)}
          pending={action.pending}
          onCancel={onPicked}
          onSave={async (nodeIds) => {
            const keep = new Map(file.frames.map((f) => [f.nodeId, f.pagePatterns]));
            const result = await save(nodeIds.map((nodeId) => ({ nodeId, pagePatterns: keep.get(nodeId) ?? [] })));
            if (result.ok) onPicked();
          }}
        />
      )}
      {file.frames.length > 0 && (
        <ul className="mt-3 grid gap-3 sm:grid-cols-2">
          {file.frames.map((f) => (
            <li key={f.id} className="overflow-hidden rounded-lg border">
              <a href={f.figmaUrl} target="_blank" rel="noopener noreferrer" title="Open in Figma">
                <img
                  src={f.imageUrl}
                  alt={f.name}
                  loading="lazy"
                  className="aspect-video w-full bg-muted object-contain object-top"
                />
              </a>
              <div className="space-y-1 p-2">
                <p className="truncate text-sm font-medium">{f.name}</p>
                <PatternsField
                  id={`figma-patterns-${f.id}`}
                  patterns={f.pagePatterns}
                  disabled={action.pending}
                  onSave={(pagePatterns) =>
                    save(
                      file.frames.map((x) => ({
                        nodeId: x.nodeId,
                        pagePatterns: x.id === f.id ? pagePatterns : x.pagePatterns,
                      })),
                    )
                  }
                />
              </div>
            </li>
          ))}
        </ul>
      )}
    </li>
  );
}

/** The page addresses a frame is a design for, one per line; saved when the box loses focus. */
function PatternsField({
  id,
  patterns,
  disabled,
  onSave,
}: {
  id: string;
  patterns: string[];
  disabled: boolean;
  onSave: (patterns: string[]) => Promise<unknown>;
}) {
  const [text, setText] = useState<string | null>(null);
  const value = text ?? patterns.join("\n");
  return (
    <Field>
      <FieldLabel htmlFor={id} className="text-xs font-normal text-muted-foreground">
        Pages (one per line, * for anything; empty: the feature's pages)
      </FieldLabel>
      <Textarea
        id={id}
        rows={2}
        value={value}
        disabled={disabled}
        placeholder="shop.example.com/checkout*"
        onChange={(e) => setText(e.target.value)}
        onBlur={() => {
          if (text === null) return;
          const next = text
            .split("\n")
            .map((p) => p.trim())
            .filter(Boolean);
          setText(null);
          if (next.join("\n") !== patterns.join("\n")) void onSave(next);
        }}
        className="font-mono text-xs"
      />
    </Field>
  );
}

/** Choosing which of a file's frames to show, grouped by the file's pages. */
function FramePicker({
  available,
  chosen,
  pending,
  onSave,
  onCancel,
}: {
  available: FigmaAvailableFrameResponse[];
  chosen: string[];
  pending: boolean;
  onSave: (nodeIds: string[]) => Promise<void>;
  onCancel: () => void;
}) {
  const [picked, setPicked] = useState(chosen);
  const pages = [...new Set(available.map((a) => a.page))];
  return (
    <div className="mt-3 rounded-lg border bg-muted/30 p-3">
      {available.length === 0 ? (
        <p className="text-sm text-muted-foreground">The file has no frames at the top of its pages.</p>
      ) : (
        <div className="max-h-72 space-y-3 overflow-auto">
          {pages.map((page) => (
            <div key={page}>
              <p className="mb-1 text-xs font-medium text-muted-foreground">{page || "Page"}</p>
              <ul className="space-y-1">
                {available
                  .filter((a) => a.page === page)
                  .map((a) => (
                    <li key={a.nodeId} className="flex items-center gap-2">
                      <Checkbox
                        id={`figma-frame-${a.nodeId}`}
                        checked={picked.includes(a.nodeId)}
                        onCheckedChange={(v) =>
                          setPicked(v === true ? [...picked, a.nodeId] : picked.filter((id) => id !== a.nodeId))
                        }
                      />
                      <label htmlFor={`figma-frame-${a.nodeId}`} className="text-sm">
                        {a.name}{" "}
                        <span className="text-xs text-muted-foreground">
                          {Math.round(a.width)}×{Math.round(a.height)}
                        </span>
                      </label>
                    </li>
                  ))}
              </ul>
            </div>
          ))}
        </div>
      )}
      <div className="mt-3 flex gap-2">
        <Button size="sm" disabled={pending} onClick={() => void onSave(picked)}>
          Show {picked.length === 1 ? "1 frame" : `${picked.length} frames`}
        </Button>
        <Button size="sm" variant="ghost" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </div>
  );
}

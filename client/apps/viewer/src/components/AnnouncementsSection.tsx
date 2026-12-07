import type { AnnouncementResponse } from "@pinmeld/api";
import { Badge } from "@pinmeld/ui/components/badge";
import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { Field, FieldDescription, FieldLabel } from "@pinmeld/ui/components/field";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { Textarea } from "@pinmeld/ui/components/textarea";
import { useQuery } from "@tanstack/react-query";
import { type FormEvent, useState } from "react";
import { ConfirmButton } from "@/components/ConfirmButton";
import { ErrorText } from "@/components/Layout";
import { api, type Project } from "@/lib/api";
import { dateTime } from "@/lib/format";
import { fromLocalInput, toLocalInput } from "@/lib/localTime";
import { queries } from "@/lib/queries";
import { useAction } from "@/lib/query";
import { ANNOUNCEMENT_ICONS, AnnouncementText } from "./Announcements";
import { TopBanner } from "./TopBanner";

type Announcement = AnnouncementResponse;
type Tone = Announcement["tone"];

const TONES: { id: Tone; label: string }[] = [
  { id: "info", label: "News (blue)" },
  { id: "warning", label: "Warning (amber)" },
  { id: "success", label: "Good news (green)" },
];

const STATUS: Record<Announcement["status"], { label: string; variant: "default" | "secondary" | "outline" }> = {
  live: { label: "Showing", variant: "default" },
  scheduled: { label: "Scheduled", variant: "outline" },
  ended: { label: "Ended", variant: "secondary" },
};

/**
 * Announcements: notices across the top of everyone's pages and under their bell (in the app and the extension), from a
 * start to an optional end, until each person dismisses them. Admins announce to the whole organisation; product
 * Managers to the people of their products.
 */
export function AnnouncementsSection({
  orgId,
  isAdmin,
  products,
}: {
  orgId: string;
  isAdmin: boolean;
  /** The products the caller can announce to (they manage them). */
  products: Project[];
}) {
  const list = useQuery(queries.orgAnnouncements(orgId));
  const { run, error } = useAction();
  const [editing, setEditing] = useState<Announcement | null>(null);

  const end = (a: Announcement) =>
    void run(() =>
      api.patch("/api/orgs/{orgId}/announcements/{id}", {
        params: { path: { orgId, id: a.id } },
        body: { endNow: true },
      }),
    );

  return (
    <div className="max-w-3xl space-y-6">
      <p className="text-sm text-muted-foreground">
        Announcements show across the top of every page in Pinmeld and under the bell, here and in the browser
        extension, until each person dismisses them.{" "}
        {isAdmin
          ? "Send one to the whole organisation or to the people of one product."
          : "You can send them to the people of the products you manage."}
      </p>
      <ErrorText error={error ?? list.error} />

      <ul className="divide-y rounded-xl border empty:hidden">
        {list.data?.map((a) => (
          <li key={a.id} className="space-y-1 px-4 py-3">
            <div className="flex flex-wrap items-center gap-2 text-sm">
              <Badge variant={STATUS[a.status].variant}>{STATUS[a.status].label}</Badge>
              {!a.dismissable && <Badge variant="outline">Can't be dismissed</Badge>}
              <span className="text-muted-foreground">
                {a.projectName ? `${a.projectName} only` : "Everyone"} · {when(a)}
              </span>
              <div className="ml-auto flex items-center gap-1">
                {a.status !== "ended" && (
                  <>
                    <Button variant="ghost" size="sm" onClick={() => setEditing(a)}>
                      Edit
                    </Button>
                    <Button variant="ghost" size="sm" onClick={() => end(a)}>
                      {a.status === "live" ? "Stop showing" : "Cancel"}
                    </Button>
                  </>
                )}
                <ConfirmButton
                  title={`Delete "${a.title}"?`}
                  description="It goes from everyone's pages and bell, and from this list."
                  confirmLabel="Delete"
                  onConfirm={() =>
                    void run(() =>
                      api.delete("/api/orgs/{orgId}/announcements/{id}", { params: { path: { orgId, id: a.id } } }),
                    )
                  }
                >
                  Delete
                </ConfirmButton>
              </div>
            </div>
            <div className="text-sm">
              <AnnouncementText announcement={a} />
            </div>
            {a.author && <p className="text-xs text-muted-foreground">By {a.author.displayName}</p>}
          </li>
        ))}
      </ul>

      <AnnouncementForm
        key={editing?.id ?? "new"}
        orgId={orgId}
        isAdmin={isAdmin}
        products={products}
        editing={editing}
        onDone={() => setEditing(null)}
      />
    </div>
  );
}

function when(a: Announcement): string {
  if (a.status === "ended") return a.endsAt ? `ended ${dateTime(a.endsAt)}` : "ended";
  const from = a.status === "scheduled" ? `from ${dateTime(a.startsAt)}` : `since ${dateTime(a.startsAt)}`;
  return a.endsAt ? `${from} until ${dateTime(a.endsAt)}` : `${from}, until it's stopped`;
}

function AnnouncementForm({
  orgId,
  isAdmin,
  products,
  editing,
  onDone,
}: {
  orgId: string;
  isAdmin: boolean;
  products: Project[];
  editing: Announcement | null;
  onDone: () => void;
}) {
  const [title, setTitle] = useState(editing?.title ?? "");
  const [body, setBody] = useState(editing?.body ?? "");
  const [link, setLink] = useState(editing?.link ?? "");
  const [tone, setTone] = useState<Tone>(editing?.tone ?? "info");
  const [dismissable, setDismissable] = useState(editing?.dismissable ?? true);
  const [projectId, setProjectId] = useState(
    editing ? (editing.projectId ?? "") : isAdmin ? "" : (products[0]?.id ?? ""),
  );
  // A live one's start is in the past and stays as it is.
  const [startsAt, setStartsAt] = useState(editing?.status === "scheduled" ? toLocalInput(editing.startsAt) : "");
  const [endsAt, setEndsAt] = useState(toLocalInput(editing?.endsAt));
  const { run, error } = useAction();

  const save = async (e: FormEvent) => {
    e.preventDefault();
    const times = { startsAt: fromLocalInput(startsAt), endsAt: fromLocalInput(endsAt) };
    const saved = editing
      ? await run(() =>
          api.patch("/api/orgs/{orgId}/announcements/{id}", {
            params: { path: { orgId, id: editing.id } },
            body: {
              title,
              body,
              link,
              tone,
              dismissable,
              ...times,
              // Emptied start: from now. Emptied end: until it's stopped.
              startsAt: times.startsAt ?? (editing.status === "scheduled" ? new Date().toISOString() : undefined),
              clearEndsAt: !times.endsAt,
            },
          }),
        )
      : await run(() =>
          api.post("/api/orgs/{orgId}/announcements", {
            params: { path: { orgId } },
            body: {
              title,
              body,
              link: link || undefined,
              tone,
              dismissable,
              projectId: projectId || undefined,
              ...times,
            },
          }),
        );
    if (saved.ok) {
      setTitle("");
      setBody("");
      setLink("");
      setStartsAt("");
      setEndsAt("");
      setDismissable(true);
      onDone();
    }
  };

  const preview: Announcement = {
    id: "preview",
    organizationId: orgId,
    organizationName: "",
    projectId: null,
    projectName: null,
    title: title || "Title",
    body,
    link: link || null,
    tone,
    startsAt: "",
    endsAt: null,
    status: "live",
    author: null,
    read: false,
    dismissable,
  };

  return (
    <form onSubmit={save} className="space-y-4 rounded-xl border p-4">
      <h3 className="font-heading font-semibold">{editing ? "Edit the announcement" : "New announcement"}</h3>
      <Field>
        <FieldLabel htmlFor="announcement-title">Title</FieldLabel>
        <Input
          id="announcement-title"
          value={title}
          onChange={(e) => setTitle(e.target.value)}
          required
          maxLength={120}
          placeholder="Maintenance on Saturday"
        />
      </Field>
      <Field>
        <FieldLabel htmlFor="announcement-body">Text</FieldLabel>
        <Textarea
          id="announcement-body"
          value={body}
          onChange={(e) => setBody(e.target.value)}
          maxLength={600}
          rows={2}
          placeholder="Pinmeld will be unavailable from 10:00 to 10:30."
        />
      </Field>
      <div className="grid gap-4 sm:grid-cols-2">
        <Field>
          <FieldLabel htmlFor="announcement-link">Link (optional)</FieldLabel>
          <Input
            id="announcement-link"
            value={link}
            onChange={(e) => setLink(e.target.value)}
            maxLength={500}
            placeholder="https://… or /orgs/…/docs/…"
          />
          <FieldDescription>Shown as "Read more".</FieldDescription>
        </Field>
        <Field>
          <FieldLabel htmlFor="announcement-tone">Look</FieldLabel>
          <NativeSelect id="announcement-tone" value={tone} onChange={(e) => setTone(e.target.value as Tone)}>
            {TONES.map((t) => (
              <NativeSelectOption key={t.id} value={t.id}>
                {t.label}
              </NativeSelectOption>
            ))}
          </NativeSelect>
        </Field>
      </div>
      {!editing && (
        <Field>
          <FieldLabel htmlFor="announcement-audience">Who sees it</FieldLabel>
          <NativeSelect id="announcement-audience" value={projectId} onChange={(e) => setProjectId(e.target.value)}>
            {isAdmin && <NativeSelectOption value="">Everyone in the organisation</NativeSelectOption>}
            {products.map((p) => (
              <NativeSelectOption key={p.id} value={p.id}>
                People who can see {p.name}
              </NativeSelectOption>
            ))}
          </NativeSelect>
        </Field>
      )}
      <div className="grid gap-4 sm:grid-cols-2">
        {editing?.status !== "live" && (
          <Field>
            <FieldLabel htmlFor="announcement-starts">Starts</FieldLabel>
            <Input
              id="announcement-starts"
              type="datetime-local"
              value={startsAt}
              onChange={(e) => setStartsAt(e.target.value)}
            />
            <FieldDescription>Leave empty to show it now.</FieldDescription>
          </Field>
        )}
        <Field>
          <FieldLabel htmlFor="announcement-ends">Ends</FieldLabel>
          <Input
            id="announcement-ends"
            type="datetime-local"
            value={endsAt}
            onChange={(e) => setEndsAt(e.target.value)}
          />
          <FieldDescription>Leave empty to show it until you stop it.</FieldDescription>
        </Field>
      </div>
      <label className="flex items-start gap-2 text-sm">
        <Checkbox checked={dismissable} onCheckedChange={(on) => setDismissable(on === true)} className="mt-0.5" />
        <span>
          People can dismiss it
          <span className="block text-muted-foreground">
            Turn off for notices everyone must keep seeing: it then shows until it ends, and doesn't count as unread
            under the bell.
          </span>
        </span>
      </label>
      <div className="overflow-hidden rounded-lg border">
        <TopBanner tone={tone} icon={ANNOUNCEMENT_ICONS[tone]} onDismiss={dismissable ? () => undefined : undefined}>
          <AnnouncementText announcement={preview} />
        </TopBanner>
      </div>
      <ErrorText error={error} />
      <div className="flex gap-2">
        <Button type="submit">{editing ? "Save" : startsAt ? "Schedule" : "Announce"}</Button>
        {editing && (
          <Button type="button" variant="ghost" onClick={onDone}>
            Cancel
          </Button>
        )}
      </div>
    </form>
  );
}

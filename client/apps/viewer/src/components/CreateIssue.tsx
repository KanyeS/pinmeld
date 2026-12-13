import type { TrackerAccountResponse, TrackerChoiceResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { Input } from "@pinmeld/ui/components/input";
import { NativeSelect, NativeSelectOption } from "@pinmeld/ui/components/native-select";
import { useQuery } from "@tanstack/react-query";
import { ExternalLink, GitPullRequest, Link2, Plus } from "lucide-react";
import { type FormEvent, useState } from "react";
import { TRACKER_NAMES, type TrackerKind } from "@/components/Issues";
import { IssueTypeChoice, ParentField, TYPED_KINDS } from "@/components/IssueTypes";
import { ErrorText } from "@/components/Layout";
import { LinkIssueForm } from "@/components/LinkIssueForm";
import { PLACE_NOUN, PlacePicker, type TrackerPlace } from "@/components/PlacePicker";
import { accountName, connectTrackerUrl } from "@/components/TrackerAccounts";
import { api } from "@/lib/api";
import { queries } from "@/lib/queries";
import { useAction } from "@/lib/query";

/**
 * Making issues from a comment: in one of the project's trackers, or as your own account in a repository, project or
 * team you choose (kept for you alone); and linking existing issues and pull requests.
 */

type IssueMode = "new" | "existing" | "pull";

/** The tracker menu's value for "somewhere of your own" in a tracker, rather than one of the project's connections. */
const PLACE = "place:";

/**
 * "Create issue" and "Link existing issue" for a comment, in one of the project's connected trackers, or (as your own
 * account) in a repository, project or team you choose: that place is kept for you alone. Hidden when the project has no
 * trackers and you've connected no account of your own. Linking searches the tracker's open issues, or takes a pasted
 * address or number.
 */
export function CreateIssueButton({ commentId, projectId }: { commentId: string; projectId: string }) {
  const choices = useQuery(queries.issueTrackerChoices(projectId));
  const accounts = useQuery(queries.trackerAccounts());
  const [mode, setMode] = useState<IssueMode | null>(null);
  const [connectionId, setConnectionId] = useState("");
  // What the server said about the issue just made, such as the screenshot left out from a local address.
  const [notice, setNotice] = useState<string | null>(null);

  const list = choices.data ?? [];
  // Trackers you've connected your own account to: you can create issues anywhere it can.
  // Figma accounts are for designs, not issues.
  const own = (accounts.data ?? []).filter(
    (a): a is typeof a & { kind: TrackerKind } => a.kind !== "figma" && !!a.login,
  );
  const first = list[0];
  if (!choices.data || (!first && own.length === 0)) return null;
  const chosen = connectionId || first?.id || `${PLACE}${own[0]?.kind}`;
  const placeKind = chosen.startsWith(PLACE) ? (chosen.slice(PLACE.length) as TrackerKind) : null;
  const choice = placeKind ? undefined : (list.find((c) => c.id === chosen) ?? first);
  const trackerName = list.length === 1 && own.length === 0 && first ? first.name : "tracker";
  const pulls = list.some((c) => c.pullRequests);

  /** Linking needs one of the project's trackers (or a place of yours used before), not a new place. */
  const switchMode = (m: IssueMode) => {
    const pullTracker = list.find((c) => c.pullRequests);
    if (m === "pull" && pullTracker && !choice?.pullRequests) setConnectionId(pullTracker.id);
    else if (m === "existing" && placeKind && first) setConnectionId(first.id);
    setMode(m);
  };
  const close = (said?: string | null) => {
    setMode(null);
    setNotice(said ?? null);
  };

  if (!mode) {
    return (
      <IssueStartButtons
        canLink={Boolean(first)}
        pulls={pulls}
        notice={notice}
        onDismiss={() => setNotice(null)}
        onMode={switchMode}
      />
    );
  }

  const modes: IssueMode[] = !first ? ["new"] : pulls ? ["new", "existing", "pull"] : ["new", "existing"];
  let body: React.ReactNode = null;
  if (placeKind) {
    body = (
      <OwnPlaceForm
        key={placeKind}
        commentId={commentId}
        kind={placeKind}
        login={own.find((a) => a.kind === placeKind)?.login ?? null}
        onDone={close}
      />
    );
  } else if (choice?.postsAs === "connect") {
    body = <ConnectFirst kind={choice.kind} onCancel={() => close()} />;
  } else if (choice && mode === "pull" && !choice.pullRequests) {
    body = <p className="text-sm text-muted-foreground">{TRACKER_NAMES[choice.kind]} has no pull requests to link.</p>;
  } else if (choice && mode !== "new") {
    body = (
      <LinkIssueForm
        key={`${mode}-${chosen}`}
        commentId={commentId}
        projectId={projectId}
        connectionId={chosen}
        trackerName={trackerName}
        pullRequests={mode === "pull"}
        onDone={close}
      />
    );
  } else if (choice) {
    body = (
      <TrackerIssueForm
        key={chosen}
        commentId={commentId}
        projectId={projectId}
        choice={choice}
        trackerName={trackerName}
        onDone={close}
      />
    );
  }

  return (
    <div className="mt-3 flex w-full flex-col gap-2 rounded-xl border p-3">
      <div className="flex flex-wrap items-center gap-2">
        {modes.length > 1 && <ModeTabs modes={modes} mode={mode} onMode={switchMode} />}
        <TrackerSelect list={list} own={mode === "new" ? own : []} value={chosen} onChange={setConnectionId} />
      </div>
      {body}
    </div>
  );
}

/** The buttons to start, and what the server said about the issue just made (until dismissed). */
function IssueStartButtons({
  canLink,
  pulls,
  notice,
  onDismiss,
  onMode,
}: {
  canLink: boolean;
  pulls: boolean;
  notice: string | null;
  onDismiss: () => void;
  onMode: (mode: IssueMode) => void;
}) {
  return (
    <>
      {notice && (
        <p role="status" className="flex w-full items-start gap-2 text-sm text-amber-700 dark:text-amber-400">
          {notice}
          <Button type="button" variant="link" size="sm" className="h-auto p-0" onClick={onDismiss}>
            Dismiss
          </Button>
        </p>
      )}
      <Button variant="outline" onClick={() => onMode("new")}>
        <Plus data-icon="inline-start" />
        Create issue
      </Button>
      {canLink && (
        <Button variant="outline" onClick={() => onMode("existing")}>
          <Link2 data-icon="inline-start" />
          Link existing issue
        </Button>
      )}
      {pulls && (
        <Button variant="outline" onClick={() => onMode("pull")}>
          <GitPullRequest data-icon="inline-start" />
          Link pull request
        </Button>
      )}
    </>
  );
}

function ModeTabs({ modes, mode, onMode }: { modes: IssueMode[]; mode: IssueMode; onMode: (mode: IssueMode) => void }) {
  return (
    <div className="flex gap-1" role="tablist" aria-label="Issue">
      {modes.map((m) => (
        <Button
          key={m}
          type="button"
          role="tab"
          aria-selected={mode === m}
          size="sm"
          variant={mode === m ? "secondary" : "ghost"}
          onClick={() => onMode(m)}
        >
          {m === "new" ? "New issue" : m === "existing" ? "Existing issue" : "Pull request"}
        </Button>
      ))}
    </div>
  );
}

/** The project's trackers (and places of yours used before), then "another place of yours" in each of your trackers. */
function TrackerSelect({
  list,
  own,
  value,
  onChange,
}: {
  list: TrackerChoiceResponse[];
  own: (TrackerAccountResponse & { kind: TrackerKind })[];
  value: string;
  onChange: (value: string) => void;
}) {
  if (list.length + own.length < 2) return null;
  return (
    <NativeSelect aria-label="Tracker" value={value} onChange={(e) => onChange(e.target.value)}>
      {list.map((c) => (
        <NativeSelectOption key={c.id} value={c.id}>
          {TRACKER_NAMES[c.kind]}: {c.name}
          {c.personal ? " (yours)" : ""}
        </NativeSelectOption>
      ))}
      {own.map((a) => (
        <NativeSelectOption key={a.kind} value={`${PLACE}${a.kind}`}>
          {TRACKER_NAMES[a.kind]}: another {PLACE_NOUN[a.kind]} of yours…
        </NativeSelectOption>
      ))}
    </NativeSelect>
  );
}

function ConnectFirst({ kind, onCancel }: { kind: TrackerKind; onCancel: () => void }) {
  return (
    <div className="flex flex-col items-start gap-2 text-sm">
      <p className="text-muted-foreground">
        Issues here are created and linked as your own {TRACKER_NAMES[kind]} account. Connect it first; you come
        straight back here.
      </p>
      <div className="flex items-center gap-2">
        <Button nativeButton={false} render={<a href={connectTrackerUrl(kind)} />}>
          <ExternalLink data-icon="inline-start" />
          Connect {TRACKER_NAMES[kind]}
        </Button>
        <Button type="button" variant="ghost" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </div>
  );
}

/** A new issue in one of the project's trackers: a title, and for Jira and Azure DevOps a type and an optional parent. */
function TrackerIssueForm({
  commentId,
  projectId,
  choice,
  trackerName,
  onDone,
}: {
  commentId: string;
  projectId: string;
  choice: TrackerChoiceResponse;
  trackerName: string;
  onDone: (notice?: string | null) => void;
}) {
  const [title, setTitle] = useState("");
  // The parent to create the issue under: picked, or typed as a number or address. Other words are only a search.
  const [parent, setParent] = useState({ reference: "", ok: true });
  const [issueType, setIssueType] = useState("");
  const { run, error, pending: busy } = useAction();
  const typed = TYPED_KINDS.has(choice.kind);

  const create = async (e: FormEvent) => {
    e.preventDefault();
    const created = await run(() =>
      api.post("/api/annotations/{annotationId}/issues", {
        params: { path: { annotationId: commentId } },
        body: {
          connectionId: choice.id,
          title: title.trim() || undefined,
          parent: typed ? parent.reference || undefined : undefined,
          type: typed ? issueType || undefined : undefined,
        },
      }),
    );
    if (created.ok) onDone(created.value.notice);
  };

  return (
    <form onSubmit={create} className="flex flex-col gap-2">
      <Input
        aria-label="Issue title"
        placeholder="Title (defaults to the comment's first line)"
        value={title}
        maxLength={120}
        onChange={(e) => setTitle(e.target.value)}
      />
      {typed && (
        <IssueTypeChoice projectId={projectId} connectionId={choice.id} value={issueType} onChange={setIssueType} />
      )}
      {typed && (
        <ParentField
          projectId={projectId}
          connectionId={choice.id}
          label={choice.kind === "jira" ? "Sub-task of (optional)" : "Child of (optional)"}
          onChange={setParent}
        />
      )}
      <p className="text-xs text-muted-foreground">
        The issue gets the comment, its replies, the page and its details. Closing the issue resolves the comment.{" "}
        <PostsAs choice={choice} />
      </p>
      <div className="flex items-center gap-2">
        <Button type="submit" disabled={busy || (typed && !parent.ok)}>
          Create in {trackerName}
        </Button>
        <Button type="button" variant="ghost" onClick={() => onDone()}>
          Cancel
        </Button>
        <ErrorText error={error} />
      </div>
    </form>
  );
}

/**
 * Creating an issue as your own account in a repository, project or team you pick, which the project hasn't
 * connected: the place is kept for you alone.
 */
function OwnPlaceForm({
  commentId,
  kind,
  login,
  onDone,
}: {
  commentId: string;
  kind: TrackerKind;
  login: string | null;
  onDone: (notice?: string | null) => void;
}) {
  const [place, setPlace] = useState<TrackerPlace | null>(null);
  const [title, setTitle] = useState("");
  const { run, error, pending: busy } = useAction();
  const noun = PLACE_NOUN[kind];

  const create = async (e: FormEvent) => {
    e.preventDefault();
    if (!place) return;
    const created = await run(() =>
      api.post("/api/annotations/{annotationId}/issues/personal", {
        params: { path: { annotationId: commentId } },
        body: { kind, settings: place.settings, name: place.name, title: title.trim() || undefined },
      }),
    );
    if (created.ok) onDone(created.value.notice);
  };

  return (
    <form onSubmit={create} className="flex flex-col gap-2">
      <PlacePicker kind={kind} value={place} onChange={setPlace} />
      {place && (
        <Input
          aria-label="Issue title"
          placeholder="Title (defaults to the comment's first line)"
          value={title}
          maxLength={120}
          onChange={(e) => setTitle(e.target.value)}
        />
      )}
      <p className="text-xs text-muted-foreground">
        Created as {login ? accountName(kind, login) : "your own account"}, with the comment, its replies, the page and
        its details. Closing the issue resolves the comment. The project's trackers don't change: only you are offered
        this {noun} again.
      </p>
      <div className="flex items-center gap-2">
        <Button type="submit" disabled={busy || !place}>
          {place ? `Create in ${place.name}` : `Choose a ${noun}`}
        </Button>
        <Button type="button" variant="ghost" onClick={() => onDone()}>
          Cancel
        </Button>
        <ErrorText error={error} />
      </div>
    </form>
  );
}

/** Who an issue or note will come from in the tracker. */
function PostsAs({ choice }: { choice: { postsAs: string; login?: string | null; kind: TrackerKind } }) {
  if (choice.postsAs === "you" && choice.login) return <>Posted as {accountName(choice.kind, choice.login)}.</>;
  if (choice.postsAs === "shared") return <>Posted as the project's shared {TRACKER_NAMES[choice.kind]} account.</>;
  return null;
}

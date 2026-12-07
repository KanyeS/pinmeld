import type { TrackerPlaceResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { Input } from "@pinmeld/ui/components/input";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { ErrorText } from "@/components/Layout";
import { queries } from "@/lib/queries";

export type TrackerPlace = TrackerPlaceResponse;

/** What each tracker calls a place to create issues in. */
export const PLACE_NOUN: Record<string, string> = {
  github: "repository",
  gitlab: "project",
  forgejo: "repository",
  jira: "project",
  linear: "team",
  azuredevops: "project",
};

/** `value` once it has stopped changing for a moment, so typing doesn't ask the tracker on every key. */
function useSettled(value: string, ms = 300) {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const timer = window.setTimeout(() => setSettled(value), ms);
    return () => window.clearTimeout(timer);
  }, [value, ms]);
  return settled;
}

/**
 * Picks somewhere the person's own tracker account can create issues: a repository, project or team, listed by the
 * tracker as them. Typing narrows the list; `owner/repo` finds one beyond the first page. Azure DevOps asks for the
 * organisation when it can't find theirs.
 */
export function PlacePicker({
  kind,
  value,
  onChange,
}: {
  kind: string;
  value: TrackerPlace | null;
  onChange: (place: TrackerPlace | null) => void;
}) {
  const [q, setQ] = useState("");
  const [site, setSite] = useState("");
  const query = useSettled(q.trim());
  const organisation = useSettled(site.trim());
  const places = useQuery({ ...queries.trackerPlaces(kind, query, organisation), enabled: !value });
  const noun = PLACE_NOUN[kind] ?? "place";

  if (value) {
    return (
      <div className="flex items-center gap-2 text-sm">
        <span className="text-muted-foreground">In</span>
        <strong>{value.name}</strong>
        {value.detail && <span className="text-muted-foreground">({value.detail})</span>}
        <Button type="button" variant="link" size="sm" className="px-1" onClick={() => onChange(null)}>
          Change
        </Button>
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-2">
      {kind === "azuredevops" && (
        <Input
          aria-label="Azure DevOps organisation"
          placeholder="Organisation (optional): acme, or https://dev.azure.com/acme"
          value={site}
          onChange={(e) => setSite(e.target.value)}
        />
      )}
      <Input
        aria-label={`Find a ${noun}`}
        placeholder={
          kind === "github" || kind === "forgejo" ? "Find a repository, or type owner/repo" : `Find a ${noun}`
        }
        value={q}
        onChange={(e) => setQ(e.target.value)}
      />
      {places.isPending ? (
        <span className="inline-flex items-center gap-1.5 text-sm text-muted-foreground">
          <Spinner className="size-3.5" /> Asking as your account…
        </span>
      ) : places.error ? (
        <ErrorText error={places.error} />
      ) : (
        <>
          {places.data.places.length > 0 ? (
            <ul className="max-h-56 overflow-y-auto rounded-lg border" aria-label={`Your ${noun}s`}>
              {places.data.places.map((p) => (
                <li key={`${p.detail ?? ""}/${p.name}`}>
                  <button
                    type="button"
                    className="flex w-full items-baseline gap-2 px-3 py-1.5 text-left text-sm hover:bg-muted"
                    onClick={() => onChange(p)}
                  >
                    {p.name}
                    {p.detail && <span className="text-xs text-muted-foreground">{p.detail}</span>}
                  </button>
                </li>
              ))}
            </ul>
          ) : (
            !places.data.note && (
              <p className="text-sm text-muted-foreground">
                No {noun}s {query ? `matching "${query}"` : ""} that {places.data.login} can create issues in.
              </p>
            )
          )}
          {places.data.note && <p className="text-sm text-muted-foreground">{places.data.note}</p>}
        </>
      )}
    </div>
  );
}

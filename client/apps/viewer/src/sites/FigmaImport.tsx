import type { SiteFindingResponse, SiteResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { Input } from "@pinmeld/ui/components/input";
import { Frame, RefreshCw } from "lucide-react";
import { type FormEvent, useState } from "react";
import { ApiError, api } from "@/lib/api";
import { dateTime } from "@/lib/format";

/** Problem details from an import the checks refused, with what they found. */
function refusedFindings(e: unknown): SiteFindingResponse[] | null {
  if (!(e instanceof ApiError) || e.status !== 422) return null;
  const body = e.body as { findings?: SiteFindingResponse[] } | null;
  return body?.findings ?? null;
}

/**
 * Builds the site from a Figma prototype: a page per frame of a Figma page, with the prototype's links. Once built, it
 * can be built again from the same file (a new version), or from another one.
 */
export function FigmaImport({
  docId,
  source,
  onBuilt,
  onRefused,
  onError,
}: {
  docId: string;
  source: SiteResponse["figma"];
  onBuilt: (notes: SiteFindingResponse[]) => Promise<unknown>;
  onRefused: (findings: SiteFindingResponse[]) => void;
  onError: (error: Error | null) => void;
}) {
  const [url, setUrl] = useState("");
  const [busy, setBusy] = useState(false);
  const [changing, setChanging] = useState(!source);

  const build = async (address: string | null) => {
    onError(null);
    setBusy(true);
    try {
      const built = await api.post("/api/figma/sites/{docId}", {
        params: { path: { docId } },
        body: { url: address },
      });
      setUrl("");
      setChanging(false);
      await onBuilt(built.findings.filter((f) => f.severity === "info"));
    } catch (e) {
      const findings = refusedFindings(e);
      if (findings) onRefused(findings);
      else onError(e as Error);
    } finally {
      setBusy(false);
    }
  };

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (url.trim()) void build(url.trim());
  };

  return (
    <section className="mt-6 rounded-lg border p-4 text-sm">
      <h2 className="mb-1 flex items-center gap-2 font-heading text-base font-semibold">
        <Frame className="size-4" aria-hidden />
        {source ? "Built from Figma" : "Or build it from a Figma prototype"}
      </h2>
      {source ? (
        <div className="flex flex-wrap items-center gap-2">
          <p className="min-w-0 flex-1 text-muted-foreground">
            <a href={source.figmaUrl} target="_blank" rel="noopener noreferrer" className="font-medium text-foreground">
              {source.fileName}
            </a>
            , {source.screens.length} {source.screens.length === 1 ? "page" : "pages"}, built{" "}
            {dateTime(source.importedAt)}.
          </p>
          <Button size="sm" variant="outline" disabled={busy} onClick={() => void build(null)}>
            <RefreshCw data-icon="inline-start" className={busy ? "animate-spin" : undefined} />
            {busy ? "Building…" : "Build again"}
          </Button>
          {!changing && (
            <Button size="sm" variant="ghost" onClick={() => setChanging(true)}>
              Another file…
            </Button>
          )}
        </div>
      ) : (
        <p className="mb-2 text-muted-foreground">
          Each frame of a Figma page becomes a page of the site, with the prototype's links as real links, so people can
          click through it and comment on it like any site. Paste the file's address, or a frame's (Copy link to
          selection) to start the site at that frame.
        </p>
      )}
      {changing && (
        <form className="mt-2 flex gap-2" onSubmit={submit}>
          <Input
            value={url}
            onChange={(e) => setUrl(e.target.value)}
            placeholder="https://www.figma.com/design/…"
            aria-label="Figma file or frame address"
            disabled={busy}
          />
          <Button type="submit" disabled={busy || !url.trim()}>
            {busy ? "Building…" : "Build site"}
          </Button>
        </form>
      )}
    </section>
  );
}

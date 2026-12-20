import type { SiteMapScreenshotResponse } from "@pinmeld/api";
import { Button } from "@pinmeld/ui/components/button";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { Popover, PopoverContent, PopoverTrigger } from "@pinmeld/ui/components/popover";
import { Textarea } from "@pinmeld/ui/components/textarea";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { ExternalLink, EyeOff } from "lucide-react";
import { useState } from "react";
import { ErrorText } from "@/components/Layout";
import { siteMapApi } from "./siteMapApi";

/**
 * The map's switch for full-page screenshots of its pages. Off unless someone turns it on: they're kept as files, and only
 * the latest finished run's are kept.
 */
export function ScreenshotSwitch({
  docId,
  on,
  hide,
}: {
  docId: string;
  on: boolean;
  hide?: string[] | null | undefined;
}) {
  const client = useQueryClient();
  const set = useMutation({
    mutationFn: (value: boolean) => siteMapApi.setScreenshots(docId, value),
    onSuccess: () => client.invalidateQueries({ queryKey: ["sitemaps", docId] }),
  });
  return (
    <span className="inline-flex flex-col">
      <span className="inline-flex items-center gap-2">
        <label
          className="inline-flex cursor-pointer items-center gap-2 text-sm"
          title="Each run takes a full-page screenshot of every page it reads. Only the latest finished run's are kept, and they count towards storage. Runs from the extension need it allowed to take screenshots."
        >
          <Checkbox checked={on} disabled={set.isPending} onCheckedChange={(v) => set.mutate(v === true)} />
          Take screenshots
        </label>
        {on && <HideInScreenshots docId={docId} on={on} hide={hide ?? []} />}
      </span>
      <ErrorText error={set.error} />
    </span>
  );
}

/**
 * What runs leave out of screenshots. Cookie banners, chat bubbles, sign-up boxes and other dialogs over the page are
 * hidden by themselves; a site's own pop-ups that slip through are named here as CSS selectors, one a line.
 */
function HideInScreenshots({ docId, on, hide }: { docId: string; on: boolean; hide: string[] }) {
  const client = useQueryClient();
  const [text, setText] = useState(hide.join("\n"));
  const save = useMutation({
    mutationFn: () =>
      siteMapApi.setScreenshots(
        docId,
        on,
        text
          .split("\n")
          .map((s) => s.trim())
          .filter(Boolean),
      ),
    onSuccess: () => client.invalidateQueries({ queryKey: ["sitemaps", docId] }),
  });
  const changed = text.trim() !== hide.join("\n").trim();
  return (
    <Popover onOpenChange={(open) => open && setText(hide.join("\n"))}>
      <PopoverTrigger className="inline-flex items-center gap-1 rounded-md px-1.5 py-0.5 text-xs text-muted-foreground hover:bg-muted hover:text-foreground">
        <EyeOff className="size-3.5" aria-hidden />
        Pop-ups{hide.length > 0 ? ` (${hide.length})` : ""}
      </PopoverTrigger>
      <PopoverContent className="w-96 space-y-2" align="end">
        <p className="text-sm font-medium">Leave out of screenshots</p>
        <p className="text-xs text-muted-foreground">
          Runs hide cookie banners, chat bubbles, sign-up boxes and other dialogs over the page by themselves. If one of
          this site's still shows, name it here as a CSS selector, one a line (like <code>#promo-modal</code> or{" "}
          <code>.newsletter-popup</code>). Used from the next run.
        </p>
        <Textarea
          rows={5}
          className="font-mono text-xs"
          placeholder={"#promo-modal\n.newsletter-popup"}
          aria-label="Selectors to hide, one a line"
          value={text}
          onChange={(e) => setText(e.target.value)}
        />
        <div className="flex items-center gap-2">
          <Button size="sm" disabled={!changed || save.isPending} onClick={() => save.mutate()}>
            {save.isSuccess && !changed ? "Saved" : "Save"}
          </Button>
          <ErrorText error={save.error} />
        </div>
      </PopoverContent>
    </Popover>
  );
}

/** The page's full-page screenshot from the run, shown scaled to the panel; it opens full size in a new tab. */
export function PageScreenshot({
  docId,
  runId,
  url,
  size,
}: {
  docId: string;
  runId: string;
  url: string;
  size: SiteMapScreenshotResponse;
}) {
  const [failed, setFailed] = useState(false);
  const src = `/api/docs/${docId}/sitemap/runs/${runId}/screenshot?url=${encodeURIComponent(url)}`;
  if (failed) return <p className="text-xs text-muted-foreground">The screenshot isn't kept any more.</p>;
  return (
    <div className="flex flex-col gap-1">
      <div className="max-h-[28rem] shrink-0 overflow-y-auto rounded-md border bg-muted/30">
        <img
          src={src}
          alt={`The whole of ${url}, as the run saw it`}
          loading="lazy"
          className="block w-full"
          style={size.width && size.height ? { aspectRatio: `${size.width} / ${size.height}` } : undefined}
          onError={() => setFailed(true)}
        />
      </div>
      <a
        href={src}
        target="_blank"
        rel="noopener noreferrer"
        className="inline-flex items-center gap-1 self-start text-xs text-muted-foreground hover:text-foreground"
      >
        Open full size
        <ExternalLink className="size-3" />
      </a>
    </div>
  );
}

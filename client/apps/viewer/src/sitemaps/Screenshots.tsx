import type { SiteMapScreenshotResponse } from "@pinmeld/api";
import { Checkbox } from "@pinmeld/ui/components/checkbox";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { ExternalLink } from "lucide-react";
import { useState } from "react";
import { ErrorText } from "@/components/Layout";
import { siteMapApi } from "./siteMapApi";

/**
 * The map's switch for full-page screenshots of its pages. Off unless someone turns it on: they're kept as files, and only
 * the latest finished run's are kept.
 */
export function ScreenshotSwitch({ docId, on }: { docId: string; on: boolean }) {
  const client = useQueryClient();
  const set = useMutation({
    mutationFn: (value: boolean) => siteMapApi.setScreenshots(docId, value),
    onSuccess: () => client.invalidateQueries({ queryKey: ["sitemaps", docId] }),
  });
  return (
    <span className="inline-flex flex-col">
      <label
        className="inline-flex cursor-pointer items-center gap-2 text-sm"
        title="Each run takes a full-page screenshot of every page it reads. Only the latest finished run's are kept, and they count towards storage. Runs from the extension need it allowed to take screenshots."
      >
        <Checkbox checked={on} disabled={set.isPending} onCheckedChange={(v) => set.mutate(v === true)} />
        Take screenshots
      </label>
      <ErrorText error={set.error} />
    </span>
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

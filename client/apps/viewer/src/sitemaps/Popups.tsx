import { Button } from "@pinmeld/ui/components/button";
import { Popover, PopoverContent, PopoverTrigger } from "@pinmeld/ui/components/popover";
import { Textarea } from "@pinmeld/ui/components/textarea";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { MousePointerClick } from "lucide-react";
import { useState } from "react";
import { ErrorText } from "@/components/Layout";
import { siteMapApi } from "./siteMapApi";

/** As the server keeps them: at most this many, each at most this long. */
const MAX_SELECTORS = 10;
const MAX_LENGTH = 300;

/**
 * A site's own pop-ups that come up on every page (a consent box, a newsletter offer): the map names the button that
 * closes each, as a CSS selector, and runs (from the extension and the server) click it before reading each page. Most
 * sites remember the choice, so the pop-up is gone for the rest of the run, rather than read, checked and counted on
 * every page.
 */
export function PopupButtons({ docId, selectors }: { docId: string; selectors: string[] }) {
  const client = useQueryClient();
  const [text, setText] = useState(selectors.join("\n"));
  const lines = text
    .split("\n")
    .map((s) => s.trim())
    .filter(Boolean);
  const save = useMutation({
    mutationFn: () => siteMapApi.setDismiss(docId, lines),
    onSuccess: () => client.invalidateQueries({ queryKey: ["sitemaps", docId] }),
  });
  const changed = lines.join("\n") !== selectors.join("\n");
  const tooMany = lines.length > MAX_SELECTORS || lines.some((l) => l.length > MAX_LENGTH);
  return (
    <Popover onOpenChange={(open) => open && setText(selectors.join("\n"))}>
      <PopoverTrigger
        className="inline-flex items-center gap-1 rounded-md px-1.5 py-0.5 text-sm text-muted-foreground hover:bg-muted hover:text-foreground"
        title="Buttons that close the site's pop-ups, clicked before each page is read"
      >
        <MousePointerClick className="size-3.5" aria-hidden />
        Close pop-ups{selectors.length > 0 ? ` (${selectors.length})` : ""}
      </PopoverTrigger>
      <PopoverContent className="w-96 space-y-2" align="end">
        <p className="text-sm font-medium">Close pop-ups before reading pages</p>
        <p className="text-xs text-muted-foreground">
          If the site puts up a pop-up on every page (a cookie box, a newsletter offer), name the button that closes it,
          as a CSS selector, one a line (like <code>#onetrust-accept-btn-handler</code> or{" "}
          <code>.newsletter-modal .close</code>). Before reading each page, runs click the first one showing. Most sites
          remember the choice, so the pop-up is gone for the rest of the run, and isn't read, checked and counted on
          every page. Used from the next run, in the extension and on the server.
        </p>
        <p className="text-xs text-muted-foreground">
          To find one, right-click the button on the site, choose <strong>Inspect</strong>, then right-click the
          highlighted element and choose <strong>Copy › Copy selector</strong>.
        </p>
        <Textarea
          rows={4}
          className="font-mono text-xs"
          placeholder={"#onetrust-accept-btn-handler\n.newsletter-modal .close"}
          aria-label="Buttons to click, one CSS selector a line"
          value={text}
          onChange={(e) => setText(e.target.value)}
        />
        {tooMany && (
          <p className="text-xs text-destructive">
            At most {MAX_SELECTORS} buttons, each selector at most {MAX_LENGTH} characters.
          </p>
        )}
        <div className="flex items-center gap-2">
          <Button size="sm" disabled={!changed || tooMany || save.isPending} onClick={() => save.mutate()}>
            {save.isSuccess && !changed ? "Saved" : "Save"}
          </Button>
          <ErrorText error={save.error} />
        </div>
      </PopoverContent>
    </Popover>
  );
}

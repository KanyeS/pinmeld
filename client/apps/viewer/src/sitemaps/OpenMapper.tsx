import { Button } from "@pinmeld/ui/components/button";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@pinmeld/ui/components/dialog";
import { type ReactNode, useState } from "react";

/** Pinmeld's Chrome extension: the same address for the store's and unpacked builds (its manifest carries the key). */
export const EXTENSION_ID = "ijoiodhgbgfnjaogjhnbfibnagjcbhjg";
const STORE_URL = `https://chromewebstore.google.com/detail/${EXTENSION_ID}`;

/** Whether this browser runs Chrome's extensions, so a link to the extension's mapper can open. */
const chromium = () => /\bChrome\//.test(navigator.userAgent) && !/\bFirefox\//.test(navigator.userAgent);

/** What the extension's "Map this site" page is opened with. */
export interface MapperLink {
  /** The page to start from. */
  url: string;
  orgId: string;
  /** Keep to this folder (a hosted site's). */
  scope?: string;
  /** A new map's title and space. */
  title?: string;
  projectId?: string | null;
  /** An existing map to run again, and its title. */
  map?: { docId: string; title: string };
}

/** The extension's mapper page, filled in. Only the extension can crawl (in the person's browser): this just opens it. */
export function mapperUrl(link: MapperLink): string {
  const query = new URLSearchParams({ url: link.url, org: link.orgId });
  if (link.scope) query.set("scope", link.scope);
  if (link.title) query.set("title", link.title);
  if (link.projectId) query.set("project", link.projectId);
  if (link.map) {
    query.set("map", link.map.docId);
    query.set("mapTitle", link.map.title);
  }
  return `chrome-extension://${EXTENSION_ID}/sitemap.html?${query}`;
}

/**
 * A button that opens the extension's mapper in a new tab, after a dialog saying what will happen (and, outside Chrome,
 * how to start it from the extension instead).
 */
export function OpenMapperButton({
  link,
  label,
  icon,
  title,
  children,
  firefoxHint,
  beforeOpen,
}: {
  link: MapperLink;
  label: string;
  icon: ReactNode;
  title: string;
  /** What happens, in the dialog. */
  children: ReactNode;
  /** How to do it without the link, in browsers that can't open it. */
  firefoxHint: ReactNode;
  /** Runs as the mapper opens (accepting a hosted site's warning, say). */
  beforeOpen?: () => void;
}) {
  const [open, setOpen] = useState(false);
  const go = () => {
    // Opened first, inside the click, so it isn't blocked as a popup.
    window.open(mapperUrl(link), "_blank", "noopener");
    beforeOpen?.();
    setOpen(false);
  };

  return (
    <>
      <Button variant="outline" onClick={() => setOpen(true)}>
        {icon}
        {label}
      </Button>
      <Dialog open={open} onOpenChange={setOpen}>
        <DialogContent className="sm:max-w-lg">
          <DialogHeader>
            <DialogTitle>{title}</DialogTitle>
            <DialogDescription render={<div className="flex flex-col gap-2" />}>{children}</DialogDescription>
          </DialogHeader>
          {chromium() ? (
            <>
              <p className="text-sm text-muted-foreground">
                The Pinmeld extension opens in a new tab, where you check the details and start it. Nothing happens? The
                extension isn't installed in this browser.{" "}
                <a href={STORE_URL} target="_blank" rel="noopener noreferrer" className="text-primary hover:underline">
                  Get it from the Chrome Web Store
                </a>
                .
              </p>
              <div className="flex justify-end gap-2">
                <Button variant="ghost" onClick={() => setOpen(false)}>
                  Cancel
                </Button>
                <Button onClick={go}>Open the mapper</Button>
              </div>
            </>
          ) : (
            <>
              <p className="text-sm text-muted-foreground">{firefoxHint}</p>
              <div className="flex justify-end">
                <Button onClick={() => setOpen(false)}>OK</Button>
              </div>
            </>
          )}
        </DialogContent>
      </Dialog>
    </>
  );
}

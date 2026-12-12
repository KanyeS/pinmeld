import { desktopHost } from "@pinmeld/docs/host";
import { Button } from "@pinmeld/ui/components/button";
import { X } from "lucide-react";
import { useEffect, useState } from "react";

/**
 * In the desktop app: the viewer opens from the copy kept on disk, and the app checks with the server behind it. When
 * the server has a newer one (it was upgraded), this offers to load it. Not on its own: the person may be mid-edit.
 */
export function UpdateNotice() {
  const [updated, setUpdated] = useState(false);
  const [dismissed, setDismissed] = useState(false);

  useEffect(() => {
    if (!desktopHost()) return;
    let stop: (() => void) | undefined;
    let gone = false;
    void Promise.all([import("@tauri-apps/api/event"), import("@tauri-apps/api/core")]).then(
      async ([{ listen }, { invoke }]) => {
        const unlisten = await listen("pinmeld://viewer-updated", () => setUpdated(true));
        if (gone) return unlisten();
        stop = unlisten;
        // The news may have come before this was listening (the app checks while the page loads).
        if (await invoke<boolean>("viewer_updated").catch(() => false)) setUpdated(true);
      },
    );
    return () => {
      gone = true;
      stop?.();
    };
  }, []);

  if (!updated || dismissed) return null;
  return (
    <div
      role="status"
      className="fixed right-4 bottom-4 z-50 flex items-center gap-3 rounded-lg border bg-popover py-2 pr-2 pl-4 text-popover-foreground text-sm shadow-lg"
    >
      <span>This server has a newer version of Pinmeld.</span>
      <Button size="sm" onClick={() => location.reload()}>
        Reload
      </Button>
      <Button variant="ghost" size="icon" className="size-7" aria-label="Not now" onClick={() => setDismissed(true)}>
        <X className="size-4" />
      </Button>
    </div>
  );
}

import { desktopHost, isDesktop } from "@pinmeld/docs/host";
import { cn } from "@pinmeld/ui/lib/utils";
import { Copy, Minus, Square, X } from "lucide-react";
import { useEffect, useState } from "react";

/**
 * In the desktop app the viewer's top bar is the window's title bar: drag the window by the bar's empty space
 * (double-click to maximise), and on Windows and Linux use the buttons here. On a Mac the window keeps its traffic
 * lights over the bar's left end. The app only drops its native title bar once the viewer says it drew its own
 * (`use_own_title_bar`), so a server with an older viewer keeps a window that can still be moved.
 *
 * The Tauri API is loaded only in the desktop app, so it costs a browser nothing.
 */

const tauriWindow = () => import("@tauri-apps/api/window").then((m) => m.getCurrentWindow());

/** Says the bar is drawn, once per page load. */
let announced = false;
function announceOwnTitleBar(): void {
  if (announced) return;
  announced = true;
  void import("@tauri-apps/api/core")
    .then(({ invoke }) => invoke("use_own_title_bar"))
    .catch(() => {
      announced = false;
    });
}

/** Attributes that make an element a place to drag the window by (only the element itself, not what's in it). */
export const dragRegion = (): { "data-tauri-drag-region"?: true } =>
  isDesktop() ? { "data-tauri-drag-region": true } : {};

/** Room on the left for a Mac's traffic lights, in the bar. */
export const trafficLightRoom = (): string => (desktopHost()?.platform === "macos" ? "pl-[84px]" : "");

/** Whether the desktop app's window is maximised, kept up to date (always false elsewhere, and on a Mac). */
function useMaximized(): boolean {
  const host = desktopHost();
  const [maximized, setMaximized] = useState(false);
  useEffect(() => {
    if (!host || host.platform === "macos") return;
    let stop: (() => void) | undefined;
    let gone = false;
    void tauriWindow().then(async (win) => {
      setMaximized(await win.isMaximized());
      const unlisten = await win.onResized(async () => setMaximized(await win.isMaximized()));
      if (gone) unlisten();
      else stop = unlisten;
    });
    return () => {
      gone = true;
      stop?.();
    };
  }, [host]);
  return maximized;
}

/** Minimise, maximise and close, for the right end of the bar (not on a Mac, nor in a browser). */
export function WindowControls({ className }: { className?: string }) {
  const host = desktopHost();
  const maximized = useMaximized();

  useEffect(() => {
    if (host) announceOwnTitleBar();
  }, [host]);

  if (!host || host.platform === "macos") return null;
  // No focus ring after a click (the button keeps focus); a background for keyboard focus instead.
  const button =
    "grid h-8 w-10 place-items-center rounded-md text-muted-foreground outline-none transition-colors hover:text-foreground focus-visible:bg-muted focus-visible:text-foreground";
  return (
    <div className={cn("flex shrink-0 items-center gap-0.5 px-1.5", className)}>
      <button
        type="button"
        className={cn(button, "hover:bg-muted")}
        title="Minimise"
        aria-label="Minimise"
        onClick={() => void tauriWindow().then((w) => w.minimize())}
      >
        <Minus className="size-4" />
      </button>
      <button
        type="button"
        className={cn(button, "hover:bg-muted")}
        title={maximized ? "Restore" : "Maximise"}
        aria-label={maximized ? "Restore" : "Maximise"}
        onClick={() => void tauriWindow().then((w) => w.toggleMaximize())}
      >
        {maximized ? <Copy className="size-3.5 -scale-x-100" /> : <Square className="size-3.5" />}
      </button>
      <button
        type="button"
        className={cn(button, "hover:bg-destructive hover:text-white")}
        title="Close"
        aria-label="Close"
        onClick={() => void tauriWindow().then((w) => w.close())}
      >
        <X className="size-4" />
      </button>
    </div>
  );
}

/**
 * A thin line around the frameless window, so its edges don't run into what's behind it, as a native frame's would.
 * Not while maximised (no edges to show), nor on a Mac (which keeps its frame), nor in a browser.
 */
export function WindowFrame() {
  const host = desktopHost();
  const maximized = useMaximized();
  if (!host || host.platform === "macos" || maximized) return null;
  return <div aria-hidden className="pointer-events-none fixed inset-0 z-[100] border border-foreground/20" />;
}

/**
 * The title bar on its own, for what's shown without the app's top bar (signing in, loading, a share link). Nothing in
 * a browser.
 */
export function DesktopTitleBar() {
  if (!isDesktop()) return null;
  return (
    <div
      {...dragRegion()}
      className={cn("fixed inset-x-0 top-0 z-50 flex h-10 items-stretch justify-end", trafficLightRoom())}
    >
      <WindowControls />
    </div>
  );
}

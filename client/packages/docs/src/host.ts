/**
 * Where the viewer is running. In a browser tab it is the server's own origin. In the desktop app (client/apps/desktop)
 * the page comes from the app's own origin (pinmeld-app://localhost), which proxies /api to the server, and the app says
 * which server that is before any script runs.
 */
export interface DesktopHost {
  /** The server's public origin, e.g. https://pinmeld.example.com. */
  serverOrigin: string;
  platform: "linux" | "macos" | "windows";
  version: string;
}

declare global {
  var __PINMELD_DESKTOP__: DesktopHost | undefined;
}

/** The desktop app's details, or undefined in a browser. */
export const desktopHost = (): DesktopHost | undefined => globalThis.__PINMELD_DESKTOP__;

export const isDesktop = (): boolean => desktopHost() !== undefined;

/**
 * The server's address as people know it: for links that are copied, exported or shared, links in docs that point back
 * at the server, and connections the desktop app can't proxy (WebSockets). Same as location.origin in a browser.
 */
export const publicOrigin = (): string => desktopHost()?.serverOrigin ?? globalThis.location?.origin ?? "";

/** Prints an exported page where a hidden frame can't: the desktop app on macOS, where WebKit ignores print(). */
export type Printer = (title: string, html: string) => Promise<void>;
let printer: Printer | undefined;

/** Set by the viewer when the desktop app prints for it. */
export function setPrinter(print: Printer | undefined): void {
  printer = print;
}

export const hostPrinter = (): Printer | undefined => printer;

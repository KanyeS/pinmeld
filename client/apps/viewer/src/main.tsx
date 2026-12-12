import { desktopHost, isDesktop, setPrinter } from "@pinmeld/docs/host";
import { QueryClientProvider } from "@tanstack/react-query";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "./App";
import { applyRememberedAccent } from "./lib/appearance";
import { rememberLastPageOnDesktop } from "./lib/lastPage";
import { keepCache, restoreCache } from "./lib/persistCache";
import { prefetchPages, reloadWhenPagesAreGone } from "./lib/prefetch";
import { queryClient } from "./lib/query";
import { followTheme } from "./lib/theme";
import { applyRememberedZoom } from "./lib/zoom";
import "./styles.css";

// Light, dark or the system's, as chosen in the account menu; the theme's dark palette applies under the .dark class.
followTheme();
// The instance's accent colour from the last visit, before the first paint (the app checks for a newer one).
applyRememberedAccent();

// In the desktop app: back to the page the person was last on, before the first render.
rememberLastPageOnDesktop();
applyRememberedZoom();

reloadWhenPagesAreGone();

// WebKit on macOS ignores print() in a frame, so exports to PDF go through the app, which prints them in a window.
if (desktopHost()?.platform === "macos") {
  setPrinter(async (title, html) => {
    const { invoke } = await import("@tauri-apps/api/core");
    await invoke("print_html", { title, html });
  });
}

function render() {
  createRoot(document.getElementById("root")!).render(
    <StrictMode>
      <QueryClientProvider client={queryClient}>
        <App />
      </QueryClientProvider>
    </StrictMode>,
  );
  void prefetchPages();
}

// In the desktop app, the data from last time first (a moment at most), so the app opens onto it.
if (isDesktop()) {
  void restoreCache(queryClient).then(() => {
    keepCache(queryClient);
    render();
  });
} else {
  render();
}

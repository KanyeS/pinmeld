import { followColorScheme } from "@pinmeld/overlay";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { followAccent } from "@/lib/accent";
import { followStoredTheme } from "@/lib/theme";
import { Popup } from "./Popup";
import "./popup.css";

// Light, dark or the system's, as chosen in Settings; the theme's dark palette applies under the .dark class.
followStoredTheme();
followColorScheme(document.documentElement);
// The server's accent colour, as the background last read it.
followAccent();

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <Popup />
  </StrictMode>,
);

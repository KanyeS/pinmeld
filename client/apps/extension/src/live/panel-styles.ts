import { shadowTokens } from "@pinmeld/overlay";
import themeTokens from "@pinmeld/ui/tokens.css?inline";
import { withAccent } from "./accent-css";
import panelCss from "./styles/panel.css?inline";

/** The panel's and bubbles' styles: the theme's tokens scoped to the shadow root, then the panel's own CSS. */
export const PANEL_STYLES = `${shadowTokens(themeTokens)}\n${panelCss}`;

/** The panel's styles in the organization's accent colour, when it has one. */
export function panelStyles(accent: string | null | undefined): string {
  return withAccent(PANEL_STYLES, accent);
}

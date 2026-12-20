import type { DocTheme } from "@pinmeld/api";
import { applyAccent } from "@pinmeld/ui/lib/accent";
import { useQuery } from "@tanstack/react-query";
import { createContext, type ReactNode, useContext, useEffect, useMemo } from "react";
import { DEFAULT_ICONS, ICON_COLORS } from "./builtInLook";
import { queries } from "./queries";

/**
 * How things look. Instance administrators choose the accent colour (buttons, links, highlights) and a default docs look;
 * each organisation's admins can give their docs their own look on top. A docs look is the colours the icon picker
 * offers, and a default icon and colour for each kind of thing (docs, boards, kanbans, sites, and comments and tags on
 * the graph): what shows where a doc or tag hasn't chosen its own. What an organisation leaves out comes from the
 * instance, and what that leaves out from the built-in look.
 */

export { textOn } from "@pinmeld/ui/lib/accent";
export type { DocTheme };

/** The kinds a docs look sets defaults for. */
export type LookKind = keyof typeof DEFAULT_ICONS;
export const LOOK_KINDS = Object.keys(DEFAULT_ICONS) as LookKind[];

/** A docs look with nothing left out. A null colour means the theme's own (the text colour, or the graph's). */
export interface DocLook {
  palette: readonly string[];
  icons: Record<LookKind, string>;
  colors: Record<LookKind, string | null>;
}

export const BUILT_IN_LOOK: DocLook = {
  palette: ICON_COLORS,
  icons: { ...DEFAULT_ICONS },
  colors: { doc: null, board: null, kanban: null, site: null, comment: null, tag: null },
};

/** An organisation's look on top of the instance's, on top of the built-in one: the first that sets each thing wins. */
export function resolveDocLook(...themes: (DocTheme | null | undefined)[]): DocLook {
  const pick = <T,>(get: (t: DocTheme) => T | null | undefined, fallback: T): T => {
    for (const t of themes) {
      const v = t ? get(t) : undefined;
      if (v !== null && v !== undefined) return v;
    }
    return fallback;
  };
  const icons = {} as Record<LookKind, string>;
  const colors = {} as Record<LookKind, string | null>;
  for (const kind of LOOK_KINDS) {
    icons[kind] = pick((t) => t.icons?.[kind], BUILT_IN_LOOK.icons[kind]);
    colors[kind] = pick<string | null>((t) => t.colors?.[kind], BUILT_IN_LOOK.colors[kind]);
  }
  return { palette: pick((t) => (t.palette?.length ? t.palette : null), BUILT_IN_LOOK.palette), icons, colors };
}

const DocLookContext = createContext<DocLook>(BUILT_IN_LOOK);

/** The docs look where this is shown: the current organisation's (or the built-in one outside the signed-in app). */
export function useDocLook(): DocLook {
  return useContext(DocLookContext);
}

/** Provides the docs look of an organisation (the one you're in), resolved over the instance's. */
export function DocLookProvider({ orgId, children }: { orgId: string | undefined; children: ReactNode }) {
  const appearance = useQuery({ ...queries.appearance(), staleTime: 5 * 60_000 });
  const own = useQuery({ ...queries.docTheme(orgId ?? ""), enabled: !!orgId, staleTime: 5 * 60_000 });
  const orgTheme = orgId ? own.data?.theme : null;
  const siteTheme = appearance.data?.docs;
  const look = useMemo(() => resolveDocLook(orgTheme, siteTheme), [orgTheme, siteTheme]);
  return <DocLookContext.Provider value={look}>{children}</DocLookContext.Provider>;
}

const ACCENT_KEY = "pinmeld.accent";
/** The accent remembered from the last visit, applied before the first paint so it doesn't flash violet. */
export function applyRememberedAccent(): void {
  try {
    applyAccent(localStorage.getItem(ACCENT_KEY));
  } catch {
    // Storage blocked: the accent arrives with the appearance request instead.
  }
}

/** Keeps the app's accent colour in step with the instance's, and remembers it for the next visit. */
export function AccentColor() {
  const appearance = useQuery({ ...queries.appearance(), staleTime: 5 * 60_000 });
  const accent = appearance.data ? appearance.data.accent : undefined;
  useEffect(() => {
    if (accent === undefined) return;
    applyAccent(accent);
    try {
      if (accent) localStorage.setItem(ACCENT_KEY, accent);
      else localStorage.removeItem(ACCENT_KEY);
    } catch {
      // Storage blocked: nothing to remember.
    }
  }, [accent]);
  return null;
}

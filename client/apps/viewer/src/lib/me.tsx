import { createContext, type ReactNode, useContext, useMemo } from "react";
import type { Me } from "./api";

const MeContext = createContext<{ me: Me } | null>(null);

/** Provides the signed-in person to everything below. */
export function MeProvider({ me, children }: { me: Me; children: ReactNode }) {
  const value = useMemo(() => ({ me }), [me]);
  return <MeContext.Provider value={value}>{children}</MeContext.Provider>;
}

export function useMe() {
  const value = useContext(MeContext);
  if (!value) throw new Error("useMe outside a signed-in page");
  return value;
}

/** The signed-in person, or null on pages anyone can open. */
export function useOptionalMe(): Me | null {
  return useContext(MeContext)?.me ?? null;
}

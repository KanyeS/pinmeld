import { useCallback, useSyncExternalStore } from "react";
import type * as Y from "yjs";
import { boardRange, metaOf } from "./boardModel";

/** The time range the board's charts show (unless a chart has its own), kept current as anyone changes it. */
export function useBoardRange(doc: Y.Doc): string {
  const subscribe = useCallback(
    (changed: () => void) => {
      const meta = metaOf(doc);
      meta.observe(changed);
      return () => meta.unobserve(changed);
    },
    [doc],
  );
  return useSyncExternalStore(subscribe, () => boardRange(doc));
}

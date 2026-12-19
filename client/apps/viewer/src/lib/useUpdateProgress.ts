import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { ApiError } from "./api";
import { queries } from "./queries";
import { isUpdating, nextProgress, type UpdateProgress } from "./updateProgress";

/** How often the server is asked while an update is under way. */
const WHILE_UPDATING_MS = 3000;

/**
 * Pinmeld's updates, for instance administrators, followed closely while one installs: the server is asked every few
 * seconds, also through its restart. Otherwise it's asked every `idleMs`.
 */
export function useUpdateProgress({ enabled = true, idleMs }: { enabled?: boolean; idleMs: number }) {
  const [progress, setProgress] = useState<UpdateProgress | null>(null);
  const updating = isUpdating(progress);
  const updates = useQuery({
    ...queries.admin.updates(),
    enabled,
    refetchInterval: updating ? WHILE_UPDATING_MS : idleMs,
    ...(updating && { retry: false }),
  });
  const { data, error, dataUpdatedAt, errorUpdatedAt } = updates;
  // biome-ignore lint/correctness/useExhaustiveDependencies: the times are what say the server was asked again
  useEffect(() => {
    if (!data) return;
    const unreachable = error !== null && !(error instanceof ApiError && error.status < 500);
    setProgress((p) => nextProgress(p, data, !unreachable));
  }, [data, error, dataUpdatedAt, errorUpdatedAt]);
  return { updates, progress, updating };
}

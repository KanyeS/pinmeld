import { useQuery } from "@tanstack/react-query";
import { Flame } from "lucide-react";
import { docsApi } from "@/lib/docsApi";

/**
 * Counts this open of the doc in its activity (once a person a day, and anonymously: only totals are kept) and gives back
 * how busy the doc has been this week. Once per doc while the page is open.
 */
export function useDocVisit(docId: string) {
  return useQuery({
    queryKey: ["docs", docId, "visit"],
    queryFn: () => docsApi.visit(docId),
    staleTime: Number.POSITIVE_INFINITY,
    gcTime: Number.POSITIVE_INFINITY,
    refetchOnWindowFocus: false,
    refetchOnReconnect: false,
    retry: false,
  });
}

/**
 * "12 views · 3 edits this week", with a flame: how hot the doc is. Counts this open too. `separated` puts a "·" before it
 * (once it has loaded), to follow other text on a line.
 */
export function DocActivityCount({ docId, separated }: { docId: string; separated?: boolean }) {
  const { data } = useDocVisit(docId);
  if (!data) return null;
  return (
    <>
      {separated && <span aria-hidden>·</span>}
      <span
        className="inline-flex items-center gap-1 tabular-nums"
        title={`In the last ${data.days} days: opened ${plural(data.views, "time")}, edited ${plural(data.edits, "time")}. Each person counts once a day, and who isn't recorded.`}
      >
        <Flame className="size-3.5" aria-hidden />
        {plural(data.views, "view")}
        {data.edits > 0 && ` · ${plural(data.edits, "edit")}`} this week
      </span>
    </>
  );
}

function plural(n: number, word: string): string {
  return `${n} ${word}${n === 1 ? "" : "s"}`;
}

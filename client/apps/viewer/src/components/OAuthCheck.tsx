import { Button } from "@pinmeld/ui/components/button";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { useQuery } from "@tanstack/react-query";
import { CircleAlertIcon, CircleCheckIcon, CircleXIcon, RefreshCwIcon } from "lucide-react";
import { queries } from "@/lib/queries";

const LOOK = {
  working: { Icon: CircleCheckIcon, label: "Working", className: "text-emerald-700 dark:text-emerald-400" },
  failed: { Icon: CircleXIcon, label: "Not working", className: "text-destructive" },
  unknown: { Icon: CircleAlertIcon, label: "Couldn't tell", className: "text-amber-700 dark:text-amber-400" },
  error: { Icon: CircleAlertIcon, label: "Check didn't run", className: "text-amber-700 dark:text-amber-400" },
} as const;

/**
 * Whether an OAuth app (a tracker app or a sign-in provider) really works: the server tries its client ID and secret
 * against the provider. A tick when the provider accepted them; otherwise what the provider said, and a way to check again.
 */
export function OAuthCheck({
  tracker,
  provider,
}: { tracker: string; provider?: never } | { provider: string; tracker?: never }) {
  const check = useQuery(
    tracker != null ? queries.admin.oauthCheck("tracker", tracker) : queries.admin.oauthCheck("provider", provider),
  );
  if (check.isPending) {
    return (
      <span className="inline-flex items-center gap-1.5 text-sm text-muted-foreground">
        <Spinner className="size-3.5" /> Checking…
      </span>
    );
  }

  // The request to Pinmeld failed, so nothing was asked of the provider: say so, rather than look like its answer.
  const result: { status: keyof typeof LOOK; message: string } = check.data ?? {
    status: "error",
    message: `Pinmeld's server couldn't run the check (${check.error?.message ?? "no answer"}).`,
  };
  const { Icon, label, className } = LOOK[result.status];
  return (
    <div className="max-w-sm">
      <span className={`inline-flex items-center gap-1.5 text-sm font-medium ${className}`} title={result.message}>
        <Icon className="size-4" aria-hidden />
        {label}
        <Button
          type="button"
          variant="ghost"
          size="icon"
          className="size-6 text-muted-foreground"
          aria-label="Check again"
          title="Check again"
          disabled={check.isFetching}
          onClick={() => void check.refetch()}
        >
          <RefreshCwIcon className={`size-3.5 ${check.isFetching ? "animate-spin" : ""}`} />
        </Button>
      </span>
      {result.status !== "working" && <p className="mt-0.5 text-xs text-muted-foreground">{result.message}</p>}
    </div>
  );
}

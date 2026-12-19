import { Button } from "@pinmeld/ui/components/button";
import { Spinner } from "@pinmeld/ui/components/spinner";
import { cn } from "@pinmeld/ui/lib/utils";
import { Check, Circle, TriangleAlert } from "lucide-react";
import { progressText, type UpdateProgress, type UpdateStep } from "@/lib/updateProgress";

const STEPS: { step: UpdateStep; label: string }[] = [
  { step: "waiting", label: "Wait for the updater" },
  { step: "backup", label: "Back up the database" },
  { step: "download", label: "Download the new version" },
  { step: "restart", label: "Restart the server" },
];

/** An update of Pinmeld as it installs: each step ticked off, then how it went. */
export function UpdateProgressCard({ progress }: { progress: UpdateProgress }) {
  const { step, version } = progress;
  const failed = step === "failed";
  const done = step === "done";
  const at = done ? STEPS.length : STEPS.findIndex((s) => s.step === (step === "check" ? "restart" : step));
  const title = done
    ? `Updated to Pinmeld ${version}`
    : failed
      ? `Couldn't update to Pinmeld ${version}`
      : `Updating to Pinmeld ${version}`;
  return (
    <div
      className={cn(
        "space-y-3 rounded-xl border px-4 py-3 text-sm",
        failed ? "border-destructive/50" : "border-primary/40",
      )}
    >
      <p className="flex items-center gap-2 font-medium">
        {failed && <TriangleAlert className="size-4 text-destructive" aria-hidden />}
        {title}
      </p>
      {!failed && (
        <ol className="space-y-1.5">
          {STEPS.map(({ step: s, label }, i) => (
            <li
              key={s}
              aria-current={i === at ? "step" : undefined}
              className={cn("flex items-center gap-2", i !== at && "text-muted-foreground")}
            >
              {i < at ? (
                <Check className="size-4 text-primary" aria-label="Done:" />
              ) : i === at ? (
                <Spinner className="size-4" aria-hidden />
              ) : (
                <Circle className="size-4 opacity-40" aria-hidden />
              )}
              {label}
            </li>
          ))}
        </ol>
      )}
      <p role="status" className="text-muted-foreground">
        {progressText(progress, Date.now())}
      </p>
      {done && (
        <Button size="sm" onClick={() => window.location.reload()}>
          Reload the page
        </Button>
      )}
    </div>
  );
}

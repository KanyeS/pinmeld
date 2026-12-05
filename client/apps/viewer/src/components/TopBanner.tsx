import { cn } from "@pinmeld/ui/lib/utils";
import type { LucideIcon } from "lucide-react";
import { X } from "lucide-react";
import type { ReactNode } from "react";

export type BannerTone = "info" | "warning" | "success" | "demo";

const TONES: Record<BannerTone, { box: string; icon: string }> = {
  info: { box: "border-sky-500/40 bg-sky-500/10", icon: "text-sky-600" },
  warning: { box: "border-amber-500/50 bg-amber-500/10", icon: "text-amber-600" },
  success: { box: "border-emerald-500/40 bg-emerald-500/10", icon: "text-emerald-600" },
  demo: { box: "border-violet-500/40 bg-violet-500/10", icon: "text-violet-600" },
};

/** A strip across the top of every page, under the header: the demo notice and announcements. */
export function TopBanner({
  tone,
  icon: Icon,
  children,
  onDismiss,
}: {
  tone: BannerTone;
  icon: LucideIcon;
  children: ReactNode;
  /** Shows a close button. */
  onDismiss?: () => void;
}) {
  const look = TONES[tone];
  return (
    <div role="status" className={cn("border-b text-sm", look.box)}>
      <div className="mx-auto flex max-w-6xl items-start gap-3 px-5 py-2">
        <Icon className={cn("mt-0.5 size-4 shrink-0", look.icon)} />
        <div className="min-w-0 flex-1">{children}</div>
        {onDismiss && (
          <button
            type="button"
            aria-label="Dismiss"
            title="Dismiss"
            onClick={onDismiss}
            className="-my-0.5 rounded-md p-0.5 text-muted-foreground hover:bg-foreground/10 hover:text-foreground"
          >
            <X className="size-4" />
          </button>
        )}
      </div>
    </div>
  );
}

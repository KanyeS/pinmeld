import { Button } from "@pinmeld/ui/components/button";
import { RefreshCw, X } from "lucide-react";
import { useState } from "react";
import { Link } from "@/lib/router";
import { progressText } from "@/lib/updateProgress";
import { useUpdateProgress } from "@/lib/useUpdateProgress";

const DISMISSED = "pinmeld.updateBannerDismissed";
const RECENT_MS = 7 * 24 * 60 * 60 * 1000;

/**
 * For instance administrators: a new release of Pinmeld is out, one is installing (and how far it's got), or one was just installed (or failed to). Each is shown
 * until dismissed; the next release or install shows again.
 */
export function UpdateBanner({ enabled }: { enabled: boolean }) {
  const { updates, progress, updating } = useUpdateProgress({ enabled, idleMs: 60 * 60 * 1000 });
  const [dismissed, setDismissed] = useState(() => localStorage.getItem(DISMISSED) ?? "");
  const u = updates.data;
  if (!u) return null;

  const last = u.lastInstall;
  const recent = last && Date.now() - new Date(last.at).getTime() < RECENT_MS ? last : null;
  let key: string;
  let text: string;
  if (progress && (updating || progress.step === "done")) {
    key = `progress:${progress.version}:${updating ? "updating" : "done"}`;
    text = updating
      ? `Updating to Pinmeld ${progress.version}. ${progressText(progress, Date.now())}`
      : progressText(progress, Date.now());
  } else if (recent) {
    key = `install:${recent.to}:${recent.ok}:${recent.at}`;
    text = recent.ok
      ? `Pinmeld was updated to ${recent.to}.`
      : `Pinmeld couldn't update to ${recent.to}, so ${recent.from} is still running.`;
  } else if (u.updateAvailable && u.latest) {
    key = `available:${u.latest.version}`;
    const automatic = u.auto && u.updater.connected && !u.updater.problem;
    text = `Pinmeld ${u.latest.version} is available.${automatic ? ` It installs automatically at ${String(u.installHour).padStart(2, "0")}:00.` : ""}`;
  } else {
    return null;
  }
  if (key === dismissed) return null;

  const dismiss = () => {
    localStorage.setItem(DISMISSED, key);
    setDismissed(key);
  };

  return (
    <div role="status" className="border-b border-primary/30 bg-primary/5 text-sm">
      <div className="mx-auto flex max-w-6xl items-center gap-3 px-5 py-2">
        <RefreshCw
          className={`size-4 shrink-0 text-primary${updating ? " animate-spin motion-reduce:animate-none" : ""}`}
        />
        <p className="flex-1">
          {text}{" "}
          <Link to="/admin/updates" className="font-medium underline underline-offset-2">
            Updates
          </Link>
        </p>
        <Button variant="ghost" size="icon-sm" aria-label="Hide update notice" onClick={dismiss}>
          <X />
        </Button>
      </div>
    </div>
  );
}

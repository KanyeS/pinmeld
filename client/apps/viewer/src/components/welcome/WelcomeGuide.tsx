import { Button } from "@pinmeld/ui/components/button";
import { cn } from "@pinmeld/ui/lib/utils";
import { useQuery } from "@tanstack/react-query";
import { X } from "lucide-react";
import {
  type CSSProperties,
  type KeyboardEvent,
  useCallback,
  useEffect,
  useId,
  useLayoutEffect,
  useRef,
  useState,
} from "react";
import { createPortal } from "react-dom";
import { useMe } from "@/App";
import { useAssistantName } from "@/claude/ClaudePanel";
import { useSetupOpen } from "@/components/setup/setup-store";
import { api } from "@/lib/api";
import { queries } from "@/lib/queries";
import { queryClient } from "@/lib/query";
import { type TourStep, tourSteps } from "./steps";
import { closeWelcome, openWelcome, useWelcomeOpen } from "./welcome-store";

/** Records that they've seen it, so it doesn't open by itself again (on this or any other device). */
async function markWelcomed() {
  try {
    await api.patch("/api/me", { body: { welcomed: true } });
    await queryClient.invalidateQueries({ queryKey: queries.me().queryKey });
  } catch {
    // Not worth bothering anyone about: at worst it opens once more.
  }
}

/** The element a step points at, if it's on screen now (the top bar hides some buttons on small screens). */
function findTarget(target: string): HTMLElement | null {
  for (const el of document.querySelectorAll<HTMLElement>(`[data-tour="${target}"]`)) {
    const r = el.getBoundingClientRect();
    if (r.width > 0 && r.height > 0) return el;
  }
  return null;
}

const shown = (step: TourStep) => !step.target || findTarget(step.target) !== null;

/** Where the highlighted element is, kept up to date as the window resizes or scrolls. */
function useTargetRect(target: string | undefined, active: boolean): DOMRect | null {
  const [rect, setRect] = useState<DOMRect | null>(null);
  useLayoutEffect(() => {
    if (!active || !target) {
      setRect(null);
      return;
    }
    const el = findTarget(target);
    if (!el) {
      setRect(null);
      return;
    }
    el.scrollIntoView({ block: "nearest", inline: "nearest" });
    let frame = 0;
    const measure = () => {
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(() => setRect(el.getBoundingClientRect()));
    };
    setRect(el.getBoundingClientRect());
    const observer = new ResizeObserver(measure);
    observer.observe(el);
    window.addEventListener("resize", measure);
    window.addEventListener("scroll", measure, true);
    return () => {
      cancelAnimationFrame(frame);
      observer.disconnect();
      window.removeEventListener("resize", measure);
      window.removeEventListener("scroll", measure, true);
    };
  }, [target, active]);
  return rect;
}

const PAD = 6; // Room around the highlighted button.
const GAP = 12; // Between it and the bubble.
const EDGE = 12; // Closest the bubble comes to the window's edge.

/**
 * The welcome tour: the page dims and a bubble points at each of the top bar's buttons in turn, saying what it's for,
 * following the features that are on and their roles. It opens by itself the first time they sign in (in the browser
 * or the desktop app, whichever is first), unless an administrator turned it off, and from the account menu any time.
 */
export function WelcomeGuide() {
  const { me } = useMe();
  const isOpen = useWelcomeOpen();
  const setupOpen = useSetupOpen().isOpen;
  // A new server's first administrator sets the server up first; the welcome comes after.
  const setup = useQuery({ ...queries.admin.setup(), enabled: me.isSystemAdmin });
  const setupFirst = me.isSystemAdmin && (setup.isPending || setup.data?.state === "new");
  const autoOpened = useRef(false);
  const assistant = useAssistantName();

  useEffect(() => {
    if (me.features.welcomeGuide && !me.welcomed && !setupOpen && !setupFirst && !autoOpened.current) {
      autoOpened.current = true;
      openWelcome();
    }
  }, [me.features.welcomeGuide, me.welcomed, setupOpen, setupFirst]);

  // Closing it however (the X, Escape, a link, Done) counts as having seen it.
  const wasOpen = useRef(false);
  useEffect(() => {
    if (wasOpen.current && !isOpen && !me.welcomed) void markWelcomed();
    wasOpen.current = isOpen;
  }, [isOpen, me.welcomed]);

  // The setup guide's dialog comes first; the tour waits for it to close.
  if (!isOpen || setupOpen) return null;
  return createPortal(<Tour steps={tourSteps(me, assistant)} />, document.body);
}

function Tour({ steps: all }: { steps: TourStep[] }) {
  // Only the steps whose buttons are on screen, worked out when the tour starts.
  const [steps] = useState(() => all.filter(shown));
  const [index, setIndex] = useState(0);
  const at = Math.min(index, steps.length - 1);
  const step = steps[at];
  const rect = useTargetRect(step?.target, true);
  const card = useRef<HTMLDivElement>(null);
  const titleId = useId();
  const last = at === steps.length - 1;

  const go = useCallback((to: number) => setIndex(Math.max(0, Math.min(to, steps.length - 1))), [steps.length]);

  // Focus follows the bubble, and goes back where it was when the tour ends.
  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    return () => before?.focus?.();
  }, []);
  // biome-ignore lint/correctness/useExhaustiveDependencies: on each new step
  useEffect(() => {
    card.current?.focus({ preventScroll: true });
  }, [at]);

  if (!step) return null;

  const onKeyDown = (e: KeyboardEvent) => {
    if (e.key === "Escape") {
      e.preventDefault();
      closeWelcome();
    } else if (e.key === "ArrowRight" && !last) go(at + 1);
    else if (e.key === "ArrowLeft") go(at - 1);
    else if (e.key === "Tab") {
      // Keep Tab inside the bubble while the page behind is dimmed.
      const focusable = card.current?.querySelectorAll<HTMLElement>("a[href], button:not([disabled])");
      if (!focusable?.length) return;
      const first = focusable[0]!;
      const end = focusable[focusable.length - 1]!;
      if (e.shiftKey && (document.activeElement === first || document.activeElement === card.current)) {
        e.preventDefault();
        end.focus();
      } else if (!e.shiftKey && document.activeElement === end) {
        e.preventDefault();
        first.focus();
      }
    }
  };

  const vw = window.innerWidth;
  const vh = window.innerHeight;
  const width = Math.min(360, vw - EDGE * 2);
  let position: CSSProperties;
  let arrow: { left: number; side: "top" | "bottom" } | null = null;
  if (rect) {
    const centre = rect.left + rect.width / 2;
    const left = Math.max(EDGE, Math.min(centre - width / 2, vw - width - EDGE));
    // Below the button when it's in the top half of the window (the top bar always is), above it otherwise.
    const below = rect.top + rect.height / 2 < vh / 2;
    position = below
      ? { left, top: rect.bottom + PAD + GAP, width, maxHeight: vh - rect.bottom - PAD - GAP - EDGE }
      : { left, bottom: vh - rect.top + PAD + GAP, width, maxHeight: rect.top - PAD - GAP - EDGE };
    arrow = { left: Math.max(20, Math.min(centre - left, width - 20)), side: below ? "top" : "bottom" };
  } else {
    position = { left: (vw - width) / 2, top: "50%", width, maxHeight: vh - EDGE * 2, transform: "translateY(-50%)" };
  }

  return (
    <div className="fixed inset-0 z-[100]" onKeyDown={onKeyDown}>
      {/* Catches clicks on the dimmed page, so the tour isn't lost by accident. */}
      <div className="absolute inset-0" aria-hidden />
      {rect ? (
        <div
          aria-hidden
          className="pointer-events-none absolute rounded-xl ring-2 ring-primary/70 transition-all duration-200 ease-out motion-reduce:transition-none"
          style={{
            left: rect.left - PAD,
            top: rect.top - PAD,
            width: rect.width + PAD * 2,
            height: rect.height + PAD * 2,
            boxShadow: "0 0 0 9999px rgb(0 0 0 / 0.5)",
          }}
        />
      ) : (
        <div aria-hidden className="pointer-events-none absolute inset-0 bg-black/50" />
      )}

      <div
        ref={card}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        className={cn(
          "absolute flex flex-col rounded-2xl bg-popover text-popover-foreground shadow-xl ring-1 ring-foreground/10 outline-none",
          "animate-in fade-in-0 zoom-in-95 duration-150",
        )}
        style={position}
        key={step.id}
      >
        {arrow && (
          <span
            aria-hidden
            className={cn(
              "absolute size-3 -translate-x-1/2 rotate-45 border-foreground/10 bg-popover",
              arrow.side === "top" ? "-top-1.5 border-t border-l" : "-bottom-1.5 border-r border-b",
            )}
            style={{ left: arrow.left }}
          />
        )}
        <header className="flex items-start gap-2 px-4 pt-3.5">
          <h2 id={titleId} className="min-w-0 flex-1 pt-1 font-heading text-base font-semibold">
            {step.title}
          </h2>
          <Button variant="ghost" size="icon-sm" aria-label="Close the welcome guide" onClick={closeWelcome}>
            <X />
          </Button>
        </header>
        <div className="min-h-0 flex-1 overflow-y-auto px-4 pt-1 pb-3">{step.body}</div>
        <footer className="flex items-center gap-2 border-t px-4 py-2.5">
          <span className="mr-auto flex items-center gap-1">
            <span className="sr-only">
              Step {at + 1} of {steps.length}
            </span>
            {steps.map((s, i) => (
              <span
                key={s.id}
                aria-hidden
                className={cn(
                  "size-1.5 rounded-full transition-colors",
                  i === at ? "bg-primary" : i < at ? "bg-primary/40" : "bg-muted-foreground/25",
                )}
              />
            ))}
          </span>
          {at === 0 ? (
            <Button variant="ghost" size="sm" onClick={closeWelcome}>
              Skip
            </Button>
          ) : (
            <Button variant="outline" size="sm" onClick={() => go(at - 1)}>
              Back
            </Button>
          )}
          {last ? (
            <Button size="sm" onClick={closeWelcome}>
              Done
            </Button>
          ) : (
            <Button size="sm" onClick={() => go(at + 1)}>
              {at === 0 ? "Show me" : "Next"}
            </Button>
          )}
        </footer>
      </div>
    </div>
  );
}

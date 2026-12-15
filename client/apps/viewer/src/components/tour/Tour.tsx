import { Button } from "@pinmeld/ui/components/button";
import { cn } from "@pinmeld/ui/lib/utils";
import { X } from "lucide-react";
import {
  type CSSProperties,
  type KeyboardEvent,
  type ReactNode,
  useCallback,
  useEffect,
  useId,
  useLayoutEffect,
  useRef,
  useState,
} from "react";

/** One stop on a tour: a bubble pointing at something on the page, or (with no target) a card in the middle. */
export interface TourStep {
  id: string;
  /** A CSS selector for what it points at, such as `[data-tour="nav-home"]`. Left out while nothing it matches is on screen. */
  target?: string;
  title: string;
  body: ReactNode;
}

/**
 * Where an element is on screen. A `display: contents` wrapper (a way to mark a group of buttons without changing the
 * layout) has no box of its own, so it's the box around its children.
 */
function rectOf(el: HTMLElement): DOMRect {
  if (getComputedStyle(el).display !== "contents") return el.getBoundingClientRect();
  const boxes = [...el.children].map((c) => rectOf(c as HTMLElement)).filter((r) => r.width > 0 && r.height > 0);
  if (boxes.length === 0) return new DOMRect();
  const left = Math.min(...boxes.map((r) => r.left));
  const top = Math.min(...boxes.map((r) => r.top));
  const right = Math.max(...boxes.map((r) => r.right));
  const bottom = Math.max(...boxes.map((r) => r.bottom));
  return new DOMRect(left, top, right - left, bottom - top);
}

/**
 * The element a step points at: the first one its selector matches that's on screen now (the top bar hides some
 * buttons on small screens, and a page shows some only to editors).
 */
function findTarget(target: string): HTMLElement | null {
  for (const el of document.querySelectorAll<HTMLElement>(target)) {
    const r = rectOf(el);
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
      frame = requestAnimationFrame(() => setRect(rectOf(el)));
    };
    setRect(rectOf(el));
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

const MIN_ROOM = 220; // The least height worth putting the bubble in, above or below.

type Side = "top" | "bottom" | "left" | "right";

/** Which edge of the bubble its arrow is on, pointing back at the element. */
const ARROW_SIDES: Record<Side, string> = {
  top: "-top-1.5 -translate-x-1/2 border-t border-l",
  bottom: "-bottom-1.5 -translate-x-1/2 border-r border-b",
  left: "-left-1.5 -translate-y-1/2 border-b border-l",
  right: "-right-1.5 -translate-y-1/2 border-t border-r",
};

/**
 * Where the bubble goes: below or above the element when there's room (below first in the top half of the window),
 * else beside it (a tall sidebar), else inside it at the bottom (a canvas filling the window). With no element, in the
 * middle of the window.
 */
function place(
  rect: DOMRect | null,
  vw: number,
  vh: number,
): { position: CSSProperties; arrow: { side: Side; at: number } | null } {
  const width = Math.min(360, vw - EDGE * 2);
  if (!rect) {
    return {
      position: { left: (vw - width) / 2, top: "50%", width, maxHeight: vh - EDGE * 2, transform: "translateY(-50%)" },
      arrow: null,
    };
  }
  const clamp = (n: number, min: number, max: number) => Math.max(min, Math.min(n, max));
  const centreX = rect.left + rect.width / 2;
  const left = clamp(centreX - width / 2, EDGE, vw - width - EDGE);
  const roomBelow = vh - rect.bottom - PAD - GAP - EDGE;
  const roomAbove = rect.top - PAD - GAP - EDGE;
  const arrowX = clamp(centreX - left, 20, width - 20);
  const below = { left, top: rect.bottom + PAD + GAP, width, maxHeight: roomBelow };
  const above = { left, bottom: vh - rect.top + PAD + GAP, width, maxHeight: roomAbove };
  const order = rect.top + rect.height / 2 < vh / 2 ? (["below", "above"] as const) : (["above", "below"] as const);
  for (const where of order) {
    if (where === "below" && roomBelow >= MIN_ROOM) return { position: below, arrow: { side: "top", at: arrowX } };
    if (where === "above" && roomAbove >= MIN_ROOM) return { position: above, arrow: { side: "bottom", at: arrowX } };
  }
  // Beside it, pointing near its top (the middle of a tall sidebar is just more sidebar).
  const anchorY = clamp(rect.top + Math.min(rect.height / 2, 48), EDGE + 20, vh - EDGE - 20);
  const top = clamp(anchorY - 32, EDGE, Math.max(EDGE, vh - EDGE - 280));
  const beside = { top, width, maxHeight: vh - top - EDGE };
  const arrowY = clamp(anchorY - top, 20, 260);
  if (vw - rect.right - PAD - GAP - EDGE >= width) {
    return { position: { ...beside, left: rect.right + PAD + GAP }, arrow: { side: "left", at: arrowY } };
  }
  if (rect.left - PAD - GAP - EDGE >= width) {
    return { position: { ...beside, left: rect.left - PAD - GAP - width }, arrow: { side: "right", at: arrowY } };
  }
  const bottom = vh - Math.min(rect.bottom, vh) + 24;
  return { position: { left, bottom, width, maxHeight: vh - bottom - EDGE }, arrow: null };
}

/**
 * A guided tour: the page dims and a bubble points at one element after another, saying what it's for. Steps whose
 * element isn't on screen when the tour starts are left out. Closing it any way (X, Escape, Done, a link in it) calls
 * `onClose`.
 */
export function Tour({ steps: all, onClose }: { steps: TourStep[]; onClose: () => void }) {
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

  // Nothing it points at is on screen: there's nothing to show.
  useEffect(() => {
    if (steps.length === 0) onClose();
  }, [steps.length, onClose]);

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
      onClose();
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

  const { position, arrow } = place(rect, window.innerWidth, window.innerHeight);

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
            className={cn("absolute size-3 rotate-45 border-foreground/10 bg-popover", ARROW_SIDES[arrow.side])}
            style={arrow.side === "top" || arrow.side === "bottom" ? { left: arrow.at } : { top: arrow.at }}
          />
        )}
        <header className="flex items-start gap-2 px-4 pt-3.5">
          <h2 id={titleId} className="min-w-0 flex-1 pt-1 font-heading text-base font-semibold">
            {step.title}
          </h2>
          <Button variant="ghost" size="icon-sm" aria-label="Close the tour" onClick={onClose}>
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
            <Button variant="ghost" size="sm" onClick={onClose}>
              Skip
            </Button>
          ) : (
            <Button variant="outline" size="sm" onClick={() => go(at - 1)}>
              Back
            </Button>
          )}
          {last ? (
            <Button size="sm" onClick={onClose}>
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

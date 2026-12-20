/**
 * What you can do with a drawn diagram: it plays step by step where it is (flowcharts and sequence diagrams, over and over
 * while on screen, with a button to pause); open it full screen (to pan and zoom, and step through it), copy it as SVG,
 * download it as a PNG or an animated GIF, copy its text, animate a flowchart's arrows (in the editor), and (where the app
 * offers it) turn a flowchart into a board. Plain DOM, so the viewer and the showcase
 * site share it, in the reading view and under the editor's diagrams alike.
 *
 * The same buttons and full-screen view work on any picture drawn as SVG that says what it can do (a {@link Picture}),
 * such as a board's picture in a doc.
 */

import {
  Copy,
  createElement as createIcon,
  Download,
  FileCode,
  Film,
  LayoutDashboard,
  Maximize2,
  Pause,
  Play,
  Sparkles,
} from "lucide";
import { hasAnimatedArrows, isFlowchartSource, stopArrowAnimation } from "./diagramGraph";
import {
  checkedAnimation,
  copyText,
  downloadGif,
  downloadPng,
  holdStillIfAsked,
  iconButton,
  mermaidPicture,
  type Picture,
} from "./diagramPicture";
import { GHOST_OPACITY, type StepPlan } from "./diagramSteps";
import type { DiagramError } from "./diagrams";
import { openPictureViewer, PLAY_STEP_MS } from "./diagramViewer";

/** What the app around a diagram can do with it. */
export interface DiagramHooks {
  /** Makes a board of a flowchart's boxes and arrows (and opens it). Without it, there's no "Make a board". */
  toBoard?: ((source: string) => Promise<void> | void) | undefined;
}

/**
 * Adds the diagram's buttons to `frame` (shown when it's hovered or focused), and opens the full-screen view when the
 * diagram is clicked. `frame` holds the drawn SVG.
 */
export function addDiagramTools(
  frame: HTMLElement,
  source: string,
  hooks: DiagramHooks = {},
  { editSource }: { editSource?: ((next: string) => boolean) | undefined } = {},
): void {
  addPictureTools(frame, mermaidPicture(source), (status) => {
    const afterPlay: HTMLElement[] = [];
    const end: HTMLElement[] = [];
    if (editSource && isFlowchartSource(source)) {
      const animated = hasAnimatedArrows(source);
      afterPlay.push(
        iconButton(Sparkles, animated ? "Stop animating the arrows" : "Animate the arrows", async (b) => {
          if (b.disabled) return;
          b.disabled = true;
          try {
            const next = animated ? stopArrowAnimation(source) : await checkedAnimation(source);
            if (!editSource(next)) status.textContent = "The diagram has changed: try again.";
          } catch (e) {
            status.textContent = (e as Error).message;
          } finally {
            b.disabled = false;
          }
        }),
      );
    }
    const toBoard = hooks.toBoard;
    if (toBoard && isFlowchartSource(source)) {
      end.push(
        iconButton(LayoutDashboard, "Make a board of this flowchart", async (b) => {
          if (b.disabled) return;
          b.disabled = true;
          status.textContent = "Making a board…";
          try {
            await toBoard(source);
            status.textContent = "";
          } catch (e) {
            status.textContent = `Couldn't make a board: ${(e as Error).message}`;
          } finally {
            b.disabled = false;
          }
        }),
      );
    }
    return { afterPlay, end };
  });
}

/**
 * Adds a picture's buttons to `frame` (shown when it's hovered or focused), and opens the full-screen view when the
 * picture is clicked. `frame` holds the drawn SVG as a child. `extra` adds buttons of the caller's own: after Play, and
 * at the end; they can write to the toolbar's status line.
 */
export function addPictureTools(
  frame: HTMLElement,
  picture: Picture,
  extra?: (status: HTMLElement) => { afterPlay?: HTMLElement[]; end?: HTMLElement[] },
): void {
  frame.querySelector(":scope > .diagram-tools")?.remove();
  frame.classList.add("diagram-frame");
  const tools = document.createElement("div");
  tools.className = "diagram-tools";
  tools.setAttribute("role", "toolbar");
  tools.setAttribute("aria-label", picture.noun[0]!.toUpperCase() + picture.noun.slice(1));

  const status = document.createElement("span");
  status.className = "diagram-status";
  status.setAttribute("aria-live", "polite");
  const more = extra?.(status) ?? {};

  const open = () => {
    const svg = frame.querySelector<SVGSVGElement>(":scope > svg");
    if (svg) openPictureViewer(wholePicture(svg), picture);
  };

  tools.append(
    status,
    iconButton(Maximize2, "Open full screen (pan and zoom, step by step)", () => open()),
  );
  // Pictures that step play in the page (unless people ask for less motion); full screen has its own controls.
  const playsHere = picture.canStep && !reducedMotion() && typeof IntersectionObserver !== "undefined";
  const pause = playsHere ? iconButton(Pause, "Pause", () => player?.toggle()) : null;
  if (pause) tools.append(pause);
  tools.append(
    ...(more.afterPlay ?? []),
    iconButton(Copy, picture.text.label, (b) => void copyText(b, picture.text.get)),
    iconButton(FileCode, "Copy as SVG", (b) => void copyText(b, picture.exportSvg)),
    iconButton(Download, "Download as PNG", (b) => void downloadPng(b, picture)),
  );
  if (picture.canAnimate) {
    tools.append(iconButton(Film, "Download as animated GIF", (b) => void downloadGif(b, picture, status)));
  }
  tools.append(...(more.end ?? []));
  frame.append(tools);

  const svg = frame.querySelector<SVGSVGElement>(":scope > svg");
  let player: InlinePlayer | null = null;
  if (svg) {
    holdStillIfAsked(svg);
    svg.classList.add("diagram-zoomable");
    svg.addEventListener("click", (e) => {
      // Links inside the picture still work.
      if ((e.target as Element).closest("a")) return;
      open();
    });
    if (pause) {
      void picture.steps(svg).then((plan) => {
        if (plan && svg.isConnected) player = playInline(frame, svg, plan, pause);
        else pause.remove();
      });
    }
  }
}

/* ------------------------------------------------------------------ playing in the page */

/** How long the whole picture stays before it plays again from the start. */
const INLINE_HOLD_MS = 4000;

interface InlinePlayer {
  /** Pauses (showing the whole picture), or plays again from the start. */
  toggle(): void;
}

const reducedMotion = () => window.matchMedia?.("(prefers-reduced-motion: reduce)").matches ?? false;

/**
 * Plays a picture step by step where it is in the page, over and over: a step at a time, then the whole picture for a
 * moment, then again. Only while it's on screen; it stops for good once the picture leaves the page (it's redrawn).
 * `button` pauses and plays it.
 */
function playInline(frame: HTMLElement, svg: SVGSVGElement, plan: StepPlan, button: HTMLButtonElement): InlinePlayer {
  let step = -1;
  let timer = 0;
  let paused = false;
  let visible = false;
  frame.classList.add("diagram-stepping");

  const label = () => {
    const text = paused ? "Play step by step" : "Pause";
    button.replaceChildren(createIcon(paused ? Play : Pause));
    button.title = text;
    button.setAttribute("aria-label", text);
  };
  const halt = () => {
    clearTimeout(timer);
    timer = 0;
  };
  const advance = () => {
    timer = 0;
    if (!svg.isConnected) return observer.disconnect();
    step = step >= plan.count - 1 ? 0 : step + 1;
    plan.show(step);
    timer = window.setTimeout(advance, step === plan.count - 1 ? INLINE_HOLD_MS : PLAY_STEP_MS);
  };
  const resume = () => {
    if (paused || !visible || timer) return;
    // Back on screen: carry on from where it was (or start).
    timer = window.setTimeout(advance, step < 0 ? 0 : PLAY_STEP_MS);
  };

  const observer = new IntersectionObserver(
    ([entry]) => {
      if (!svg.isConnected) return observer.disconnect();
      visible = entry?.isIntersecting ?? false;
      if (visible) resume();
      else halt();
    },
    { threshold: 0.4 },
  );
  observer.observe(frame);
  label();

  return {
    toggle() {
      paused = !paused;
      halt();
      if (paused) plan.show(null);
      else step = -1;
      label();
      resume();
    },
  };
}

/** The picture's markup with every part showing (it may be partway through playing in the page). */
function wholePicture(svg: SVGSVGElement): string {
  const copy = svg.cloneNode(true) as SVGSVGElement;
  for (const el of copy.querySelectorAll<SVGElement>("[style]")) {
    if (el.style.opacity === GHOST_OPACITY) el.style.removeProperty("opacity");
  }
  return copy.outerHTML;
}

/** "Couldn't draw this diagram (line 3): …", with mermaid's full message under a toggle. */
export function diagramErrorNote(error: DiagramError): HTMLElement {
  const note = document.createElement("div");
  note.className = "mermaid-error";
  const summary = document.createElement("p");
  summary.textContent = `Couldn't draw this diagram${error.line ? ` (line ${error.line})` : ""}: ${error.message}`;
  note.append(summary);
  if (error.detail && error.detail !== error.message) {
    const details = document.createElement("details");
    const more = document.createElement("summary");
    more.textContent = "Details";
    const text = document.createElement("pre");
    text.textContent = error.detail;
    details.append(more, text);
    note.append(details);
  }
  return note;
}

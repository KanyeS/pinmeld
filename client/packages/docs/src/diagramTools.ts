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
  Check,
  Copy,
  createElement as createIcon,
  Download,
  FileCode,
  Film,
  type IconNode,
  LayoutDashboard,
  Maximize2,
  Pause,
  Play,
  Scan,
  Sparkles,
  StepBack,
  StepForward,
  X,
  ZoomIn,
  ZoomOut,
} from "lucide";
import { svgGif, svgPng, svgSize } from "./diagramExport";
import { animateArrows, hasAnimatedArrows, isFlowchartSource, stopArrowAnimation } from "./diagramGraph";
import { canStep, GHOST_OPACITY, planSteps, type StepPlan } from "./diagramSteps";
import { type DiagramError, diagramBackground, renderDiagram } from "./diagrams";

/** A picture the diagram tools work on: a mermaid diagram, or something else drawn as SVG (such as a board). */
export interface Picture {
  /** What it is, for the buttons: "diagram", "board". */
  noun: string;
  /** Downloads' name, without the extension. */
  fileName: string;
  /** Its text, to copy (a diagram's mermaid, a board's outline), and the button's label. */
  text: { label: string; get: () => string | Promise<string> };
  /** The SVG to copy and to make the PNG and GIF from: SVG text, not HTML labels, so a canvas can paint it. */
  exportSvg: () => Promise<string>;
  /** Painted behind it in the PNG and GIF. */
  background: () => string;
  /** Whether it can be played step by step, known before it's drawn. */
  canStep: boolean;
  /** Its steps, found in a drawn copy (on screen, or detached for the GIF). */
  steps: (svg: SVGSVGElement) => Promise<StepPlan | null>;
  /** Whether a GIF of it would move (it has steps or animated arrows). */
  canAnimate: boolean;
}

/** A mermaid diagram, as a {@link Picture}. */
export function mermaidPicture(source: string): Picture {
  return {
    noun: "diagram",
    fileName: "diagram",
    text: { label: "Copy the diagram's text", get: () => source },
    exportSvg: () => renderDiagram(source, { exportable: true }),
    background: () => diagramBackground(),
    canStep: canStep(source),
    steps: (svg) => planSteps(svg, source),
    canAnimate: canStep(source) || hasAnimatedArrows(source),
  };
}

/** What the app around a diagram can do with it. */
export interface DiagramHooks {
  /** Makes a board of a flowchart's boxes and arrows (and opens it). Without it, there's no "Make a board". */
  toBoard?: ((source: string) => Promise<void> | void) | undefined;
}

function iconButton(icon: IconNode, label: string, onClick: (button: HTMLButtonElement) => void): HTMLButtonElement {
  const button = document.createElement("button");
  button.type = "button";
  button.className = "diagram-button";
  button.title = label;
  button.setAttribute("aria-label", label);
  button.append(createIcon(icon));
  button.addEventListener("mousedown", (e) => e.preventDefault()); // keep the editor's selection
  button.addEventListener("click", (e) => {
    e.stopPropagation();
    onClick(button);
  });
  return button;
}

/** Shows a tick on the button for a moment, or a short message in its tooltip. */
function flash(button: HTMLButtonElement, ok: boolean, message?: string) {
  const label = button.getAttribute("aria-label") ?? "";
  const icon = button.firstElementChild;
  if (ok) {
    const tick = createIcon(Check);
    if (icon) button.replaceChild(tick, icon);
    setTimeout(() => icon && tick.isConnected && button.replaceChild(icon, tick), 1400);
  }
  button.title = message ?? label;
  setTimeout(() => {
    button.title = label;
  }, 3000);
}

async function copyText(button: HTMLButtonElement, text: () => Promise<string> | string) {
  try {
    await navigator.clipboard.writeText(await text());
    flash(button, true, "Copied");
  } catch (e) {
    flash(button, false, `Couldn't copy: ${(e as Error).message}`);
  }
}

function save(blob: Blob, name: string) {
  const a = document.createElement("a");
  a.href = URL.createObjectURL(blob);
  a.download = name;
  a.click();
  setTimeout(() => URL.revokeObjectURL(a.href), 10_000);
}

async function downloadPng(button: HTMLButtonElement, picture: Picture) {
  try {
    save(await svgPng(await picture.exportSvg(), picture.background()), `${picture.fileName}.png`);
    flash(button, true, "Downloaded");
  } catch (e) {
    flash(button, false, `Couldn't make a picture: ${(e as Error).message}`);
  }
}

async function downloadGif(button: HTMLButtonElement, picture: Picture, status?: HTMLElement) {
  if (button.disabled) return;
  button.disabled = true;
  if (status) status.textContent = "Making a GIF…";
  try {
    save(await svgGif(await picture.exportSvg(), picture.background(), picture.steps), `${picture.fileName}.gif`);
    if (status) status.textContent = "";
    flash(button, true, "Downloaded");
  } catch (e) {
    const message = `Couldn't make a GIF: ${(e as Error).message}`;
    if (status) status.textContent = message;
    flash(button, false, message);
  } finally {
    button.disabled = false;
  }
}

/**
 * The flowchart with every arrow animated, checked by mermaid: the same arrows, all animated. Arrows written in ways the
 * rewrite doesn't know (such as A & B --> C) would come out wrong, so then it asks for ids by hand instead.
 */
async function checkedAnimation(source: string): Promise<string> {
  const next = animateArrows(source);
  const fail = new Error(
    "Couldn't animate every arrow: give them ids by hand, like A e1@--> B, then e1@{ animate: true }.",
  );
  let svg: string;
  try {
    svg = await renderDiagram(next);
  } catch {
    throw fail;
  }
  // Every arrow mermaid drew (other than invisible ones) should now be animated.
  const links = [...svg.matchAll(/<path\b[^>]*class="([^"]*\bflowchart-link\b[^"]*)"/g)].map((m) => m[1]!);
  const visible = links.filter((c) => !c.includes("invisible"));
  if (visible.length === 0 || visible.some((c) => !c.includes("edge-animation-"))) throw fail;
  return next;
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

/**
 * Stops SVG's own animations (<animate>, as a board's moving arrows use) for people who ask for less motion. The
 * stylesheets stop CSS animations (mermaid's) themselves.
 */
function holdStillIfAsked(svg: SVGSVGElement) {
  if (window.matchMedia?.("(prefers-reduced-motion: reduce)").matches) svg.pauseAnimations?.();
}

/* ------------------------------------------------------------------ full screen */

const MIN_ZOOM = 0.1;
const MAX_ZOOM = 8;

/** How long each step shows when playing. */
const PLAY_STEP_MS = 1300;

/**
 * Shows a diagram over the page, to pan (drag) and zoom (wheel, pinch, + and −), and to play step by step (space, ← and
 * →) where it can. `autoplay` starts playing at once. Esc or the X closes it.
 */
export function openDiagramViewer(markup: string, source: string, options: { autoplay?: boolean } = {}): void {
  openPictureViewer(markup, mermaidPicture(source), options);
}

/** {@link openDiagramViewer} for any {@link Picture}. */
export function openPictureViewer(markup: string, picture: Picture, { autoplay = false } = {}): void {
  const before = document.activeElement as HTMLElement | null;
  const overlay = document.createElement("div");
  overlay.className = "diagram-viewer";
  overlay.setAttribute("role", "dialog");
  overlay.setAttribute("aria-modal", "true");
  overlay.setAttribute("aria-label", picture.noun[0]!.toUpperCase() + picture.noun.slice(1));
  overlay.tabIndex = -1;

  const stage = document.createElement("div");
  stage.className = "diagram-viewer-stage";
  const layer = document.createElement("div");
  layer.className = "diagram-viewer-layer";
  layer.innerHTML = markup;
  stage.append(layer);
  const svg = layer.querySelector("svg");
  const size = svg ? svgSize(svg) : { w: 800, h: 600 };
  if (svg) {
    svg.removeAttribute("style");
    svg.setAttribute("width", String(size.w));
    svg.setAttribute("height", String(size.h));
    svg.classList.remove("diagram-zoomable");
    holdStillIfAsked(svg);
  }

  let zoom = 1;
  let x = 0;
  let y = 0;
  const zoomLabel = document.createElement("span");
  zoomLabel.className = "diagram-viewer-zoom";
  const apply = () => {
    layer.style.transform = `translate(${x}px, ${y}px) scale(${zoom})`;
    zoomLabel.textContent = `${Math.round(zoom * 100)}%`;
  };
  const fit = () => {
    const box = stage.getBoundingClientRect();
    zoom = Math.min(2, Math.max(MIN_ZOOM, Math.min(box.width / size.w, box.height / size.h) * 0.92));
    x = (box.width - size.w * zoom) / 2;
    y = (box.height - size.h * zoom) / 2;
    apply();
  };
  /** Zooms by `factor`, keeping the point (px, py) in the stage where it is. */
  const zoomAt = (factor: number, px?: number, py?: number) => {
    const box = stage.getBoundingClientRect();
    const cx = px ?? box.width / 2;
    const cy = py ?? box.height / 2;
    const next = Math.min(MAX_ZOOM, Math.max(MIN_ZOOM, zoom * factor));
    x = cx - ((cx - x) * next) / zoom;
    y = cy - ((cy - y) * next) / zoom;
    zoom = next;
    apply();
  };

  stage.addEventListener(
    "wheel",
    (e) => {
      e.preventDefault();
      const box = stage.getBoundingClientRect();
      // Pinches arrive as ctrl+wheel with small steps; plain wheels zoom too, gently.
      const factor = Math.exp(-e.deltaY * (e.ctrlKey ? 0.01 : 0.0025));
      zoomAt(factor, e.clientX - box.left, e.clientY - box.top);
    },
    { passive: false },
  );
  let drag: { id: number; sx: number; sy: number; x: number; y: number } | null = null;
  stage.addEventListener("pointerdown", (e) => {
    if (e.button !== 0) return;
    drag = { id: e.pointerId, sx: e.clientX, sy: e.clientY, x, y };
    stage.setPointerCapture(e.pointerId);
    stage.classList.add("dragging");
  });
  stage.addEventListener("pointermove", (e) => {
    if (!drag || drag.id !== e.pointerId) return;
    x = drag.x + e.clientX - drag.sx;
    y = drag.y + e.clientY - drag.sy;
    apply();
  });
  const endDrag = () => {
    drag = null;
    stage.classList.remove("dragging");
  };
  stage.addEventListener("pointerup", endDrag);
  stage.addEventListener("pointercancel", endDrag);
  stage.addEventListener("dblclick", (e) => {
    const box = stage.getBoundingClientRect();
    zoomAt(2, e.clientX - box.left, e.clientY - box.top);
  });

  let stepping: ReturnType<typeof stepControls> | null = null;
  const close = () => {
    stepping?.stop();
    overlay.remove();
    document.removeEventListener("keydown", onKey, true);
    window.removeEventListener("resize", fit);
    before?.focus?.();
  };
  const onKey = (e: KeyboardEvent) => {
    if (e.key === "Escape") {
      e.preventDefault();
      e.stopPropagation();
      close();
    } else if (e.key === "+" || e.key === "=") zoomAt(1.25);
    else if (e.key === "-" || e.key === "_") zoomAt(0.8);
    else if (e.key === "0") fit();
    else if (stepping && (e.key === " " || e.key === "ArrowRight" || e.key === "ArrowLeft")) {
      e.preventDefault();
      if (e.key === " ") stepping.toggle();
      else stepping.move(e.key === "ArrowRight" ? 1 : -1);
    }
  };

  const bar = document.createElement("div");
  bar.className = "diagram-viewer-bar";
  const closeButton = iconButton(X, "Close (Esc)", close);
  bar.append(
    iconButton(ZoomOut, "Zoom out (−)", () => zoomAt(0.8)),
    zoomLabel,
    iconButton(ZoomIn, "Zoom in (+)", () => zoomAt(1.25)),
    iconButton(Scan, "Fit to screen (0)", fit),
    iconButton(Copy, picture.text.label, (b) => void copyText(b, picture.text.get)),
    iconButton(Download, "Download as PNG", (b) => void downloadPng(b, picture)),
  );
  if (picture.canAnimate) {
    bar.append(iconButton(Film, "Download as animated GIF", (b) => void downloadGif(b, picture)));
  }
  bar.append(closeButton);
  overlay.append(stage, bar);
  // Step by step, once the diagram's steps are known.
  if (svg && picture.canStep) {
    void picture.steps(svg).then((plan) => {
      if (!plan || !overlay.isConnected) return;
      stepping = stepControls(plan);
      layer.classList.add("diagram-stepping");
      bar.prepend(stepping.element);
      if (autoplay) stepping.toggle();
    });
  }
  document.body.append(overlay);
  document.addEventListener("keydown", onKey, true);
  window.addEventListener("resize", fit);
  fit();
  closeButton.focus();
}

/** Play, pause and step buttons for a diagram's steps, with "2 / 5". */
function stepControls(plan: Awaited<ReturnType<typeof planSteps>> & object) {
  let step: number | null = null;
  let timer = 0;
  const element = document.createElement("div");
  element.className = "diagram-viewer-steps";
  const label = document.createElement("span");
  label.className = "diagram-viewer-zoom";
  label.setAttribute("aria-live", "polite");
  const play = iconButton(Play, "Play step by step (space)", () => toggle());

  const render = () => {
    plan.show(step);
    label.textContent = step === null ? `${plan.count} steps` : `${step + 1} / ${plan.count}`;
    const playing = timer !== 0;
    play.replaceChildren(createIcon(playing ? Pause : Play));
    const text = playing ? "Pause (space)" : "Play step by step (space)";
    play.title = text;
    play.setAttribute("aria-label", text);
  };
  const stop = () => {
    clearInterval(timer);
    timer = 0;
    render();
  };
  /** One step on or back. Back from the first step shows everything again; back from there does nothing. */
  const move = (by: number) => {
    clearInterval(timer);
    timer = 0;
    if (step === null) step = by > 0 ? 0 : null;
    else step = step + by < 0 ? null : Math.min(plan.count - 1, step + by);
    render();
  };
  const toggle = () => {
    if (timer) return stop();
    if (step === null || step >= plan.count - 1) step = 0;
    timer = window.setInterval(() => {
      if (step !== null && step < plan.count - 1) step++;
      if (step === plan.count - 1) {
        clearInterval(timer);
        timer = 0;
      }
      render();
    }, PLAY_STEP_MS);
    render();
  };

  element.append(
    iconButton(StepBack, "Step back (←)", () => move(-1)),
    play,
    iconButton(StepForward, "Step forward (→)", () => move(1)),
    label,
  );
  render();
  return { element, stop, move, toggle };
}

import {
  Copy,
  createElement as createIcon,
  Download,
  Film,
  Pause,
  Play,
  Scan,
  StepBack,
  StepForward,
  X,
  ZoomIn,
  ZoomOut,
} from "lucide";
import { svgSize } from "./diagramExport";
import {
  copyText,
  downloadGif,
  downloadPng,
  holdStillIfAsked,
  iconButton,
  mermaidPicture,
  type Picture,
} from "./diagramPicture";
import type { planSteps } from "./diagramSteps";

/** A diagram full screen, to zoom, move around in and step through. */

/* ------------------------------------------------------------------ full screen */

const MIN_ZOOM = 0.1;
const MAX_ZOOM = 8;

/** How long each step shows when playing. */
export const PLAY_STEP_MS = 1300;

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

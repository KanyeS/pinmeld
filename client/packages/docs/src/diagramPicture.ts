import { Check, createElement as createIcon, type IconNode } from "lucide";
import { svgGif, svgPng } from "./diagramExport";
import { animateArrows, hasAnimatedArrows } from "./diagramGraph";
import { canStep, planSteps, type StepPlan } from "./diagramSteps";
import { diagramBackground, renderDiagram } from "./diagrams";

/** A diagram as a picture: copying it, and saving it as PNG or animated GIF. */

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

export function iconButton(
  icon: IconNode,
  label: string,
  onClick: (button: HTMLButtonElement) => void,
): HTMLButtonElement {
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

export async function copyText(button: HTMLButtonElement, text: () => Promise<string> | string) {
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

export async function downloadPng(button: HTMLButtonElement, picture: Picture) {
  try {
    save(await svgPng(await picture.exportSvg(), picture.background()), `${picture.fileName}.png`);
    flash(button, true, "Downloaded");
  } catch (e) {
    flash(button, false, `Couldn't make a picture: ${(e as Error).message}`);
  }
}

export async function downloadGif(button: HTMLButtonElement, picture: Picture, status?: HTMLElement) {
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
export async function checkedAnimation(source: string): Promise<string> {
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
 * Stops SVG's own animations (<animate>, as a board's moving arrows use) for people who ask for less motion. The
 * stylesheets stop CSS animations (mermaid's) themselves.
 */
export function holdStillIfAsked(svg: SVGSVGElement) {
  if (window.matchMedia?.("(prefers-reduced-motion: reduce)").matches) svg.pauseAnimations?.();
}

/// <reference path="./gifenc.d.ts" />
/**
 * Diagrams as files: a PNG, or an animated GIF that plays the diagram step by step (diagramSteps.ts) with its animated
 * arrows moving. Both are drawn from the export version of the SVG (SVG text, not HTML labels), so the browser can
 * paint it onto a canvas. The same works for any such SVG (svgPng, svgGif), such as a board's picture.
 */

import { planSteps, type StepPlan } from "./diagramSteps";
import { type DiagramTheme, diagramBackground, renderDiagram } from "./diagrams";

/** The diagram's natural size, from its viewBox. */
export function svgSize(svg: SVGSVGElement): { w: number; h: number } {
  const box = svg.viewBox?.baseVal;
  if (box && box.width > 0 && box.height > 0) return { w: box.width, h: box.height };
  const w = Number.parseFloat(svg.getAttribute("width") ?? "") || 800;
  const h = Number.parseFloat(svg.getAttribute("height") ?? "") || 600;
  return { w, h };
}

/** An export SVG, parsed, at its natural size. */
function parseSvg(markup: string): { svg: SVGSVGElement; w: number; h: number } {
  const svg = new DOMParser().parseFromString(markup, "image/svg+xml").documentElement as unknown as SVGSVGElement;
  if (svg?.nodeName !== "svg") throw new Error("the diagram has no picture");
  const { w, h } = svgSize(svg);
  svg.setAttribute("width", String(w));
  svg.setAttribute("height", String(h));
  svg.removeAttribute("style");
  return { svg, w, h };
}

/** Paints the SVG, as it is now, onto `canvas` (sized for it at `scale`, with `padding` round it, on `background`). */
async function paint(
  svg: SVGSVGElement,
  canvas: HTMLCanvasElement,
  scale: number,
  padding: number,
  background: string,
): Promise<void> {
  const { w, h } = svgSize(svg);
  const url = URL.createObjectURL(
    new Blob([new XMLSerializer().serializeToString(svg)], { type: "image/svg+xml;charset=utf-8" }),
  );
  try {
    const image = new Image();
    await new Promise<void>((resolve, reject) => {
      image.onload = () => resolve();
      image.onerror = () => reject(new Error("the browser couldn't read the diagram's picture"));
      image.src = url;
    });
    canvas.width = Math.ceil((w + padding * 2) * scale);
    canvas.height = Math.ceil((h + padding * 2) * scale);
    const ctx = canvas.getContext("2d", { willReadFrequently: true });
    if (!ctx) throw new Error("no canvas");
    ctx.fillStyle = background;
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    ctx.drawImage(image, padding * scale, padding * scale, w * scale, h * scale);
  } finally {
    URL.revokeObjectURL(url);
  }
}

/** The diagram as a PNG at twice its size, on the theme's background (the page's, or always light). */
export async function diagramPng(source: string, { theme = "page" }: { theme?: DiagramTheme } = {}): Promise<Blob> {
  return svgPng(await renderDiagram(source, { exportable: true, theme }), diagramBackground(theme));
}

/** An export SVG as a PNG at twice its size (at most 8,000 pixels across or down), on `background`. */
export async function svgPng(markup: string, background: string): Promise<Blob> {
  const { svg, w, h } = parseSvg(markup);
  const canvas = document.createElement("canvas");
  await paint(svg, canvas, Math.min(2, 8000 / (w + 32), 8000 / (h + 32)), 16, background);
  return new Promise<Blob>((resolve, reject) =>
    canvas.toBlob((b) => (b ? resolve(b) : reject(new Error("couldn't make the picture"))), "image/png"),
  );
}

/* ------------------------------------------------------------------ animated GIF */

/** Milliseconds per frame while arrows move. */
const FRAME_MS = 100;
/** How long each step is held, and the last one before it starts again. */
const STEP_MS = 1100;
const LAST_STEP_MS = 2600;
/**
 * Mermaid's arrow dashes repeat every 14 px (9 on, 5 off). Fast arrows move one repeat every 3 frames and slow ones every
 * 8 (about mermaid's own speeds), so a 24-frame loop of arrows alone repeats without a jump.
 */
const DASH_REPEAT = 14;
const FAST_FRAMES = 3;
const SLOW_FRAMES = 8;
const LOOP_FRAMES = 24;
/** GIFs get big quickly: at most this wide. */
const MAX_GIF_WIDTH = 1400;

/** Whether the drawn diagram has anything to animate. */
export function animatedArrowsIn(svg: Element): Element[] {
  return [...svg.querySelectorAll(".edge-animation-fast, .edge-animation-slow")];
}

/** Arrows that move by SVG's own <animate> (a board's picture) stop, to be moved frame by frame instead. */
function holdArrowsStill(arrows: Element[]) {
  for (const motion of arrows.flatMap((arrow) => [...arrow.querySelectorAll("animate")])) motion.remove();
}

/**
 * The diagram as an animated GIF: step by step if it has steps (a flowchart or sequence diagram), with its animated
 * arrows moving throughout. Loops forever.
 */
export async function diagramGif(source: string): Promise<Blob> {
  const markup = await renderDiagram(source, { exportable: true });
  return svgGif(markup, diagramBackground(), (svg) => planSteps(svg, source));
}

/**
 * An export SVG as an animated GIF: step by step if `steps` finds steps in it, with its animated arrows (the
 * edge-animation-fast and -slow classes, dashes repeating every 14 px) moving throughout. Loops forever.
 */
export async function svgGif(
  markup: string,
  background: string,
  planOf: (svg: SVGSVGElement) => Promise<StepPlan | null>,
): Promise<Blob> {
  const { svg, w } = parseSvg(markup);
  const [{ GIFEncoder, quantize, applyPalette }, steps] = await Promise.all([import("gifenc"), planOf(svg)]);
  const arrows = animatedArrowsIn(svg);
  if (!steps && arrows.length === 0) throw new Error("there is nothing to play: no steps and no animated arrows");

  // The frames: which step shows, and how far the dashes have moved.
  const frames: { step: number | null; tick: number; delay: number }[] = [];
  let tick = 0;
  if (steps) {
    for (let step = 0; step < steps.count; step++) {
      const hold = step === steps.count - 1 ? LAST_STEP_MS : STEP_MS;
      if (arrows.length === 0) frames.push({ step, tick: 0, delay: hold });
      else for (let t = 0; t < hold / FRAME_MS; t++) frames.push({ step, tick: tick++, delay: FRAME_MS });
    }
  } else {
    for (let t = 0; t < LOOP_FRAMES; t++) frames.push({ step: null, tick: t, delay: FRAME_MS });
  }

  holdArrowsStill(arrows);

  const scale = Math.min(1.5, MAX_GIF_WIDTH / (w + 32));
  const canvas = document.createElement("canvas");
  const pixels: Uint8ClampedArray[] = [];
  for (const frame of frames) {
    steps?.show(frame.step);
    for (const arrow of arrows) {
      const repeatFrames = arrow.classList.contains("edge-animation-slow") ? SLOW_FRAMES : FAST_FRAMES;
      const style = (arrow as SVGElement).style;
      style.setProperty("animation", "none");
      style.setProperty("stroke-dashoffset", String(-((frame.tick * DASH_REPEAT) / repeatFrames)));
    }
    await paint(svg, canvas, scale, 16, background);
    const ctx = canvas.getContext("2d", { willReadFrequently: true })!;
    pixels.push(ctx.getImageData(0, 0, canvas.width, canvas.height).data);
  }

  // One palette for every frame, from the first (mostly ghosted) and the last (everything showing).
  const first = pixels[0]!;
  const last = pixels[pixels.length - 1]!;
  const sample = new Uint8ClampedArray(first.length + last.length);
  sample.set(first);
  sample.set(last, first.length);
  const palette = quantize(sample, 256);
  const gif = GIFEncoder();
  pixels.forEach((data, i) => {
    const index = applyPalette(data, palette);
    gif.writeFrame(index, canvas.width, canvas.height, {
      palette: i === 0 ? palette : undefined,
      delay: frames[i]!.delay,
      repeat: 0,
    });
  });
  gif.finish();
  return new Blob([gif.bytes()], { type: "image/gif" });
}

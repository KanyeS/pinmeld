/**
 * Showing a diagram a step at a time: a flowchart layer by layer along its flow (each box with the arrows into it), a
 * sequence diagram one message at a time (with the notes and activations that go with it). Works on the SVG mermaid drew,
 * live in the full-screen view or detached for an animated export, so it reads only elements and their attributes.
 */

import { flowLayers, isFlowchartSource } from "./diagramGraph";
import { flowchartGraph } from "./diagrams";

/** How visible the parts still to come are: faint, so you can see where it's going. */
export const GHOST_OPACITY = "0.1";

export interface StepPlan {
  /** How many steps there are. */
  count: number;
  /** Shows steps 0…`step` and ghosts the rest; null shows everything. */
  show(step: number | null): void;
}

/** Whether a diagram's text is a sequence diagram. */
export function isSequenceSource(source: string): boolean {
  const first = source
    .replace(/^\s*---\n[\s\S]*?\n---\s*\n/, "")
    .split("\n")
    .map((l) => l.trim())
    .find((l) => l && !l.startsWith("%%"));
  return !!first && /^sequenceDiagram\b/.test(first);
}

/** Whether a diagram can be shown step by step (it's a flowchart or a sequence diagram). */
export function canStep(source: string): boolean {
  return isFlowchartSource(source) || isSequenceSource(source);
}

function plan(groups: Element[][]): StepPlan | null {
  const steps = groups.filter((g) => g.length > 0);
  if (steps.length < 2) return null;
  return {
    count: steps.length,
    show(step) {
      steps.forEach((group, i) => {
        const hidden = step !== null && i > step;
        for (const el of group) {
          const style = (el as SVGElement).style;
          if (hidden) style.setProperty("opacity", GHOST_OPACITY);
          else style.removeProperty("opacity");
        }
      });
    },
  };
}

/** The steps for a drawn diagram, or null if it can't be shown step by step. */
export async function planSteps(svg: Element, source: string): Promise<StepPlan | null> {
  if (isFlowchartSource(source)) return flowchartSteps(svg, source);
  if (isSequenceSource(source)) return sequenceSteps(svg);
  return null;
}

async function flowchartSteps(svg: Element, source: string): Promise<StepPlan | null> {
  const graph = await flowchartGraph(source).catch(() => null);
  if (!graph) return null;
  const layers = flowLayers(graph);
  const layerOf = new Map<string, number>();
  layers.forEach((row, i) => {
    for (const id of row) layerOf.set(id, i);
  });

  const groups: Element[][] = layers.map(() => []);
  // Boxes: <g class="node" id="<svg id>-flowchart-<node id>-<n>">.
  for (const node of svg.querySelectorAll("g.node")) {
    const id = /-flowchart-(.+)-\d+$/.exec(node.id)?.[1];
    const layer = id === undefined ? undefined : layerOf.get(id);
    if (layer !== undefined) groups[layer]!.push(node);
  }
  // Arrows (and their labels) appear with the later of the two boxes they join.
  for (const edge of graph.edges) {
    if (!edge.id) continue;
    const layer = Math.max(layerOf.get(edge.from) ?? 0, layerOf.get(edge.to) ?? 0);
    for (const el of svg.querySelectorAll(`[data-id="${CSS.escape(edge.id)}"]`)) {
      groups[layer]!.push(el.closest(".edgeLabel") ?? el);
    }
  }
  return plan(groups);
}

/** A number attribute, or null. */
const attr = (el: Element, name: string) => {
  const v = Number.parseFloat(el.getAttribute(name) ?? "");
  return Number.isFinite(v) ? v : null;
};

/** The top of an element, from its attributes (works on detached SVG, unlike getBBox). */
function topOf(el: Element): number | null {
  const y = attr(el, "y") ?? attr(el, "y1") ?? attr(el, "cy");
  if (y !== null) return y;
  const d = el.getAttribute("d");
  const m = d ? /M\s*-?[\d.]+[\s,]+(-?[\d.]+)/.exec(d) : null;
  return m ? Number.parseFloat(m[1]!) : null;
}

function sequenceSteps(svg: Element): StepPlan | null {
  // Each message's line marks a step; everything else that moves with the story joins the first step at or below it.
  const lines = [...svg.querySelectorAll(".messageLine0, .messageLine1")];
  const ys = [...new Set(lines.map(topOf).filter((y): y is number => y !== null))].sort((a, b) => a - b);
  if (ys.length < 2) return null;
  const groups: Element[][] = ys.map(() => []);
  groups.push([]); // notes after the last message
  const parts = svg.querySelectorAll(
    ".messageLine0, .messageLine1, .messageText, .note, .noteText, [class^='activation'], .sequenceNumber",
  );
  for (const el of parts) {
    const y = topOf(el);
    if (y === null) continue;
    // A note's text sits inside its box: keep them together by the box's top.
    const index = ys.findIndex((line) => line >= y - 1);
    groups[index === -1 ? groups.length - 1 : index]!.push(el);
  }
  return plan(groups);
}

/**
 * Steps marked in the SVG itself: each element with data-step="n" shows from step n (counted from 0). For pictures drawn
 * here rather than by mermaid, such as a board's.
 */
export function markedSteps(svg: Element): StepPlan | null {
  const groups: Element[][] = [];
  for (const el of svg.querySelectorAll("[data-step]")) {
    const n = Number(el.getAttribute("data-step"));
    if (!Number.isInteger(n) || n < 0) continue;
    while (groups.length <= n) groups.push([]);
    groups[n]!.push(el);
  }
  return plan(groups);
}

/**
 * Flowcharts as plain graphs, and laying them out as cards: what turns a diagram into a board. Pure functions, so they're
 * easy to test; diagrams.ts gets the graph from mermaid.
 */

export type GraphDirection = "TB" | "BT" | "LR" | "RL";

export interface GraphNode {
  id: string;
  label: string;
  /** Mermaid's shape: undefined for a plain box, else "diamond", "round", "stadium", "circle", "cylinder"… */
  shape?: string | undefined;
}

export interface GraphEdge {
  /** Mermaid's id for the arrow: the one given (A e1@--> B) or its own (L_A_B_0). Its SVG path has it as data-id. */
  id?: string | undefined;
  from: string;
  to: string;
  label: string;
}

export interface DiagramGraph {
  direction: GraphDirection;
  nodes: GraphNode[];
  edges: GraphEdge[];
}

const ENTITIES: Record<string, string> = { amp: "&", lt: "<", gt: ">", quot: '"', "#39": "'", apos: "'", nbsp: " " };

/** A label as plain text: <br> as a new line, other tags and Markdown emphasis dropped, entities decoded. */
export function cleanLabel(text: string): string {
  return text
    .replace(/<br\s*\/?>/gi, "\n")
    .replace(/<[^>]*>/g, "")
    .replace(/&(amp|lt|gt|quot|#39|apos|nbsp);/g, (_m, name: string) => ENTITIES[name] ?? "")
    .replace(/(\*\*|__)(.+?)\1/g, "$2")
    .replace(/(^|[^*])\*([^*\n]+)\*/g, "$1$2")
    .replace(/^"(.*)"$/s, "$1")
    .split("\n")
    .map((l) => l.trim())
    .join("\n")
    .trim();
}

/** Whether a diagram's text is a flowchart (ignoring front matter, %% comments and %%{init}%%). */
export function isFlowchartSource(source: string): boolean {
  const body = source.replace(/^\s*---\n[\s\S]*?\n---\s*\n/, "");
  const first = body
    .split("\n")
    .map((l) => l.trim())
    .find((l) => l && !l.startsWith("%%"));
  return !!first && /^(flowchart|graph)\b/i.test(first);
}

/**
 * The nodes in layers along the flow: a node is one layer past the furthest of the nodes that lead to it. Arrows that
 * loop back are left out of the layering, so cycles still work. Within a layer, nodes sit near the ones leading to them,
 * else in the diagram's order.
 */
export function flowLayers(graph: DiagramGraph): string[][] {
  const ids = graph.nodes.map((n) => n.id);
  const known = new Set(ids);
  const out = new Map<string, string[]>(ids.map((id) => [id, []]));
  for (const e of graph.edges) if (known.has(e.from) && known.has(e.to) && e.from !== e.to) out.get(e.from)!.push(e.to);

  // Arrows that close a loop (found depth first, in the diagram's order) don't push nodes further along.
  const forward = new Map<string, string[]>(ids.map((id) => [id, []]));
  const state = new Map<string, 1 | 2>();
  const visit = (id: string) => {
    state.set(id, 1);
    for (const next of out.get(id)!) {
      if (state.get(next) === 1) continue; // back to a node still being visited: a loop
      forward.get(id)!.push(next);
      if (!state.has(next)) visit(next);
    }
    state.set(id, 2);
  };
  for (const id of ids) if (!state.has(id)) visit(id);

  const into = new Map<string, number>(ids.map((id) => [id, 0]));
  for (const targets of forward.values()) for (const t of targets) into.set(t, into.get(t)! + 1);
  const layer = new Map<string, number>(ids.map((id) => [id, 0]));
  const ready = ids.filter((id) => into.get(id) === 0);
  while (ready.length > 0) {
    const id = ready.shift()!;
    for (const t of forward.get(id)!) {
      layer.set(t, Math.max(layer.get(t)!, layer.get(id)! + 1));
      into.set(t, into.get(t)! - 1);
      if (into.get(t) === 0) ready.push(t);
    }
  }

  const layers: string[][] = [];
  for (const id of ids) {
    const depth = layer.get(id)!;
    layers[depth] = [...(layers[depth] ?? []), id];
  }
  const slot = new Map<string, number>();
  const parents = new Map<string, string[]>(ids.map((id) => [id, []]));
  for (const [from, targets] of forward) for (const t of targets) parents.get(t)!.push(from);
  layers.forEach((row, depth) => {
    if (depth > 0) {
      const weight = (id: string) => {
        const p = parents.get(id)!.filter((x) => slot.has(x));
        return p.length ? p.reduce((s, x) => s + slot.get(x)!, 0) / p.length : Number.POSITIVE_INFINITY;
      };
      const order = new Map(row.map((id, i) => [id, i]));
      row.sort((a, b) => weight(a) - weight(b) || order.get(a)! - order.get(b)!);
    }
    row.forEach((id, i) => {
      slot.set(id, i);
    });
  });
  return layers;
}

/** Where each node's card goes: its flow layer along the diagram's direction, side by side across. Top-left corners. */
export function layoutGraph(
  graph: DiagramGraph,
  card = { w: 220, h: 120 },
  gap = { along: 90, across: 50 },
): Map<string, { x: number; y: number }> {
  const layers = flowLayers(graph);
  const horizontal = graph.direction === "LR" || graph.direction === "RL";
  const reversed = graph.direction === "BT" || graph.direction === "RL";
  const alongSize = horizontal ? card.w : card.h;
  const acrossSize = horizontal ? card.h : card.w;
  const widest = Math.max(1, ...layers.map((r) => r?.length ?? 0));
  const positions = new Map<string, { x: number; y: number }>();
  layers.forEach((row, depth) => {
    const d = reversed ? layers.length - 1 - depth : depth;
    // Centre shorter layers against the widest.
    const offset = ((widest - row.length) * (acrossSize + gap.across)) / 2;
    row.forEach((id, i) => {
      const along = d * (alongSize + gap.along);
      const across = offset + i * (acrossSize + gap.across);
      positions.set(id, horizontal ? { x: along, y: across } : { x: across, y: along });
    });
  });
  return positions;
}

/* ------------------------------------------------------------------ animated arrows */

/** A line that sets an arrow's animation: e1@{ animate: true } or e1@{ animation: slow }. */
const ANIMATION_LINE = /^(\s*)([\w-]+)@\{([^}]*)\}\s*;?\s*$/;
const ANIMATION_KEY = /\banimat(?:e|ion)\s*:/;

/** Whether a flowchart's text animates any of its arrows. */
export function hasAnimatedArrows(source: string): boolean {
  return source.split("\n").some((l) => {
    const m = ANIMATION_LINE.exec(l);
    return !!m && ANIMATION_KEY.test(m[3]!);
  });
}

/** Statements that aren't links between nodes. */
const NOT_LINKS =
  /^\s*(%%|flowchart\b|graph\b|classDef\b|class\b|style\b|linkStyle\b|click\b|subgraph\b|end\b|direction\b|accTitle|accDescr|title\b|---)/;

/** A link, at the start of a string: labelled (A -- text --> B) first, then plain ones (-->, ---, -.->, ==>, --x…). */
const LABELLED_LINK =
  /^<?(?:--|==|-\.)\s+(?:(?!--|==|\.-).)+?\s*(?:-{2,}[>xo]|-{3,}|={2,}[>xo]|={3,}|\.-+[>xo]?)(?=[\s\w"([{|]|$)/;
const PLAIN_LINK = /^<?(?:-{2,}[>xo]|-{3,}|={2,}[>xo]|={3,}|-\.+-+[>xo]?)/;
const INVISIBLE_LINK = /^~{3,}/;

interface LinkSpot {
  /** Where an id goes (just before the link). */
  at: number;
  /** The id already there, if any. */
  id?: string | undefined;
}

const CLOSE: Record<string, string> = { "[": "]", "(": ")", "{": "}" };

/**
 * If a quote, |label| or node text (in brackets, which may nest) starts at `i`, where it ends; else -1. An unclosed one
 * runs to the end of the line.
 */
function skipText(line: string, i: number): number {
  const c = line[i]!;
  if (c === '"' || c === "|") {
    const end = line.indexOf(c, i + 1);
    return end === -1 ? line.length : end;
  }
  if (!CLOSE[c]) return -1;
  const stack = [CLOSE[c]!];
  for (let j = i + 1; j < line.length; j++) {
    const d = line[j]!;
    if (d === '"') {
      const end = line.indexOf('"', j + 1);
      if (end === -1) return line.length;
      j = end;
    } else if (d === stack[stack.length - 1]) {
      stack.pop();
      if (stack.length === 0) return j;
    } else if (CLOSE[d]) stack.push(CLOSE[d]!);
  }
  return line.length;
}

/** The links in one statement, outside node text, quotes and |labels|. */
function linksIn(line: string): LinkSpot[] {
  const spots: LinkSpot[] = [];
  for (let i = 0; i < line.length; i++) {
    const skip = skipText(line, i);
    if (skip !== -1) {
      i = skip;
      continue;
    }
    const rest = line.slice(i);
    const invisible = INVISIBLE_LINK.exec(rest);
    if (invisible) {
      i += invisible[0].length - 1;
      continue;
    }
    const link = LABELLED_LINK.exec(rest) ?? PLAIN_LINK.exec(rest);
    if (!link) continue;
    // An id already given: "A e1@-->".
    const before = /([A-Za-z_][\w-]*)@$/.exec(line.slice(0, i));
    spots.push(before ? { at: i - before[0].length, id: before[1] } : { at: i });
    i += link[0].length - 1;
  }
  return spots;
}

/**
 * Animates every arrow in a flowchart: gives each one an id where it has none (A e1@--> B) and adds an
 * `e1@{ animate: true }` line for it at the end. Invisible links (~~~) are left alone.
 */
export function animateArrows(source: string): string {
  const lines = source.replace(/\n$/, "").split("\n");
  const taken = new Set(source.match(/[A-Za-z_][\w-]*/g) ?? []);
  let n = 0;
  const freshId = () => {
    let id: string;
    do id = `e${++n}`;
    while (taken.has(id));
    taken.add(id);
    return id;
  };
  const animated = new Set<string>();
  for (const l of lines) {
    const m = ANIMATION_LINE.exec(l);
    if (m && ANIMATION_KEY.test(m[3]!)) animated.add(m[2]!);
  }

  const ids: string[] = [];
  let inFrontMatter = lines[0]?.trim() === "---";
  const out = lines.map((line, index) => {
    if (inFrontMatter) {
      if (index > 0 && line.trim() === "---") inFrontMatter = false;
      return line;
    }
    if (NOT_LINKS.test(line) || ANIMATION_LINE.test(line)) return line;
    // Ids left to right, then put in from the end, so earlier positions stay put.
    const spots = linksIn(line).map((spot) => ({ ...spot, fresh: !spot.id, id: spot.id ?? freshId() }));
    ids.push(...spots.map((s) => s.id));
    let result = line;
    for (const spot of spots.reverse()) {
      if (!spot.fresh) continue;
      const pad = spot.at > 0 && !/\s/.test(result[spot.at - 1]!) ? " " : "";
      result = `${result.slice(0, spot.at)}${pad}${spot.id}@${result.slice(spot.at)}`;
    }
    return result;
  });
  const indent = /^(\s+)\S/.exec(lines.find((l, i) => i > 0 && l.trim()) ?? "")?.[1] ?? "  ";
  const added = ids.filter((id) => !animated.has(id)).map((id) => `${indent}${id}@{ animate: true }`);
  return `${[...out, ...added].join("\n")}\n`;
}

/** Stops every arrow's animation: takes animate/animation out of the arrows' @{ } lines (and drops lines left empty). */
export function stopArrowAnimation(source: string): string {
  const out: string[] = [];
  for (const line of source.replace(/\n$/, "").split("\n")) {
    const m = ANIMATION_LINE.exec(line);
    if (!m || !ANIMATION_KEY.test(m[3]!)) {
      out.push(line);
      continue;
    }
    const rest = m[3]!
      .split(",")
      .map((p) => p.trim())
      .filter((p) => p && !ANIMATION_KEY.test(p));
    if (rest.length > 0) out.push(`${m[1]}${m[2]}@{ ${rest.join(", ")} }`);
  }
  return `${out.join("\n")}\n`;
}

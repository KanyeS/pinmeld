import { forceCenter, forceLink, forceManyBody, forceSimulation } from "d3-force";
import { useEffect, useRef } from "react";
import { navigate } from "@/lib/router";
import { type IconLibrary, useIcons } from "../docIcons";
import { drawGraph, readPalette, type Scene } from "./drawGraph";
import {
  centreOn,
  type Edge,
  forceRoom,
  type Highlight,
  LABEL_PX,
  layoutForces,
  type Node,
  neighboursOf,
  nodeAt,
  shortLabel,
  toWorld,
  type View,
  zoomView,
} from "./graphModel";

/** A press that moves less than this (screen pixels) is a click, not a drag. */
const CLICK_SLOP_PX = 3;
/** How long the view takes to glide to a node chosen from the search. */
const GLIDE_MS = 350;
/**
 * How long the layout may run before the graph is first drawn, so it opens settled instead of flying into place. A
 * graph too big to settle in this time finishes live, with only small moves left.
 */
const SETTLE_FIRST_MS = 200;

/** A node chosen from the search; `seq` changes on every choice, so choosing the same node again glides back to it. */
export interface GraphFocus {
  id: string;
  seq: number;
}

export interface GraphCanvasProps {
  /** The nodes and links to show (from buildGraph). The simulation moves the nodes in place. */
  data: { nodes: Node[]; edges: Edge[] };
  /** The nodes the search found, drawn lit while the rest fade; null while nothing is searched for. */
  highlight: Highlight;
  /** The node chosen from the search: the view glides to it, and it's lit with its links. */
  focus: GraphFocus | null;
  /** A click on empty space: let go of the chosen node. */
  onClearFocus: () => void;
  /** How big nodes are drawn, as a multiple of their usual radius (1 when left out). */
  nodeSize?: number;
  /** How far apart nodes settle, as a multiple of the usual (1 when left out). */
  spacing?: number;
  /** Titles at every zoom, not only when zoomed in. */
  allTitles?: boolean;
  /** Docs' activity this week on the graph: a count on each, and a glow on the hottest. */
  showActivity?: boolean;
  /**
   * A click on a node. Without it, a node with an address opens it (in a new tab with Ctrl or Cmd); with it, this is
   * called instead, for graphs of things that aren't pages of the app (a site map's pages, a board's cards).
   */
  onOpen?: (node: Node, newTab: boolean) => void;
  /** What the graph shows, for screen readers. */
  ariaLabel?: string;
}

interface Drag {
  node: Node | null;
  startX: number;
  startY: number;
  moved: boolean;
  viewX: number;
  viewY: number;
}

/**
 * The force-directed graph on a canvas: drag to pan, scroll to zoom, drag a node to move it, click to open it. A node
 * chosen from the search is glided to and lit.
 */
export function GraphCanvas(props: GraphCanvasProps) {
  const { data, highlight, focus, onClearFocus, nodeSize = 1, spacing = 1, allTitles = false } = props;
  const showActivity = props.showActivity ?? false;
  const onOpenRef = useRef(props.onOpen);
  onOpenRef.current = props.onOpen;
  const canvasRef = useRef<HTMLCanvasElement>(null);
  const highlightRef = useRef(highlight);
  highlightRef.current = highlight;
  const focusId = focus?.id ?? null;
  const focusRef = useRef(focusId);
  focusRef.current = focusId;
  const onClearFocusRef = useRef(onClearFocus);
  onClearFocusRef.current = onClearFocus;
  const nodeSizeRef = useRef(nodeSize);
  nodeSizeRef.current = nodeSize;
  const redraw = useRef<() => void>(() => undefined);
  const resizeNodes = useRef<(size: number) => void>(() => undefined);
  const allTitlesRef = useRef(allTitles);
  allTitlesRef.current = allTitles;
  const showActivityRef = useRef(showActivity);
  showActivityRef.current = showActivity;
  const spacingRef = useRef(spacing);
  spacingRef.current = spacing;
  const respace = useRef<(spacing: number) => void>(() => undefined);
  const glideTo = useRef<(id: string) => void>(() => undefined);
  // The icon set loads after the page; until then nodes are plain dots.
  const library = useIcons();
  const libraryRef = useRef<IconLibrary | null>(library);
  libraryRef.current = library;

  useEffect(() => {
    const canvas = canvasRef.current;
    const ctx = canvas?.getContext("2d");
    if (!canvas || !ctx) return;
    const { nodes, edges } = data;
    const scene: Scene = {
      nodes,
      edges,
      neighbours: neighboursOf(nodes, edges),
      view: { x: 0, y: 0, k: 1 },
      width: 0,
      height: 0,
      hover: null,
      selected: null,
      highlight: null,
      palette: readPalette(),
      icons: null,
      allTitles: allTitlesRef.current,
      showActivity: showActivityRef.current,
    };
    let dragging: Drag | null = null;
    let frame = 0;
    let glide = 0;
    const byId = new Map(nodes.map((n) => [n.id, n]));

    const draw = () => {
      scene.highlight = highlightRef.current;
      scene.selected = focusRef.current ? (byId.get(focusRef.current) ?? null) : null;
      scene.icons = libraryRef.current;
      scene.allTitles = allTitlesRef.current;
      scene.showActivity = showActivityRef.current;
      drawGraph(ctx, scene);
    };
    const schedule = () => {
      if (frame) return;
      frame = requestAnimationFrame(() => {
        frame = 0;
        draw();
      });
    };
    const resize = () => {
      const rect = canvas.getBoundingClientRect();
      scene.width = rect.width;
      scene.height = rect.height;
      const dpr = window.devicePixelRatio || 1;
      canvas.width = rect.width * dpr;
      canvas.height = rect.height * dpr;
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      if (scene.view.x === 0 && scene.view.y === 0) scene.view = { x: rect.width / 2, y: rect.height / 2, k: 1 };
      draw();
    };

    for (const n of nodes) n.size = nodeSizeRef.current;
    // Titles' widths, so the layout can leave room for them.
    ctx.font = `${LABEL_PX}px system-ui, sans-serif`;
    for (const n of nodes) n.labelWidth = n.kind === "comment" ? 0 : ctx.measureText(shortLabel(n.label)).width;

    const forces = layoutForces(spacingRef.current);
    const link = forceLink<Node, Edge>(edges)
      .id((n) => n.id)
      .distance(forces.linkDistance)
      .strength(0.4);
    const charge = forceManyBody<Node>().strength(forces.charge);
    let laidOutAt = spacingRef.current;
    const simulation = forceSimulation(nodes)
      .force("link", link)
      .force("charge", charge)
      .force("center", forceCenter(0, 0))
      .force("room", forceRoom())
      .stop();
    const settleBy = performance.now() + SETTLE_FIRST_MS;
    while (simulation.alpha() > simulation.alphaMin() && performance.now() < settleBy) simulation.tick();
    simulation.on("tick", schedule);
    if (simulation.alpha() > simulation.alphaMin()) simulation.restart();

    const worldAt = (e: { clientX: number; clientY: number }) => {
      const rect = canvas.getBoundingClientRect();
      return toWorld(scene.view, { x: e.clientX - rect.left, y: e.clientY - rect.top });
    };
    const hit = (e: PointerEvent) => nodeAt(nodes, worldAt(e), scene.view.k);

    /** Eases the view to centre the node, following it as the simulation still moves it. */
    const glideToNode = (id: string) => {
      const node = byId.get(id);
      if (!node) return;
      cancelAnimationFrame(glide);
      const from: View = { ...scene.view };
      const start = performance.now();
      const step = (now: number) => {
        const t = Math.min(1, (now - start) / GLIDE_MS);
        const ease = 1 - (1 - t) ** 3;
        const to = centreOn(from, { x: node.x ?? 0, y: node.y ?? 0 }, scene);
        scene.view = {
          x: from.x + (to.x - from.x) * ease,
          y: from.y + (to.y - from.y) * ease,
          k: from.k + (to.k - from.k) * ease,
        };
        draw();
        if (t < 1) glide = requestAnimationFrame(step);
      };
      glide = requestAnimationFrame(step);
    };

    const onPointerDown = (e: PointerEvent) => {
      cancelAnimationFrame(glide);
      canvas.setPointerCapture(e.pointerId);
      const node = hit(e);
      const { x: viewX, y: viewY } = scene.view;
      dragging = { node, startX: e.clientX, startY: e.clientY, moved: false, viewX, viewY };
      if (node) {
        simulation.alphaTarget(0.3).restart();
        node.fx = node.x;
        node.fy = node.y;
      }
    };
    const onPointerMove = (e: PointerEvent) => {
      if (dragging) {
        drag(dragging, e);
        schedule();
        return;
      }
      const node = hit(e);
      if (node === scene.hover) return;
      scene.hover = node;
      canvas.style.cursor = node && (node.href || onOpenRef.current) ? "pointer" : "grab";
      schedule();
    };
    /** Moves the dragged node, or pans the view when the drag started on empty space. */
    const drag = (d: Drag, e: PointerEvent) => {
      if (Math.hypot(e.clientX - d.startX, e.clientY - d.startY) > CLICK_SLOP_PX) d.moved = true;
      if (d.node) {
        const p = worldAt(e);
        d.node.fx = p.x;
        d.node.fy = p.y;
      } else {
        scene.view.x = d.viewX + (e.clientX - d.startX);
        scene.view.y = d.viewY + (e.clientY - d.startY);
      }
    };
    const onPointerUp = (e: PointerEvent) => {
      const current = dragging;
      dragging = null;
      if (current?.node) {
        simulation.alphaTarget(0);
        current.node.fx = null;
        current.node.fy = null;
      }
      if (current && !current.moved && !current.node) onClearFocusRef.current();
      if (onOpenRef.current) {
        if (current && !current.moved && current.node) onOpenRef.current(current.node, e.metaKey || e.ctrlKey);
        return;
      }
      const href = current && !current.moved ? current.node?.href : null;
      if (!href) return;
      if (e.metaKey || e.ctrlKey) window.open(href, "_blank", "noopener");
      else navigate(href);
    };
    const onWheel = (e: WheelEvent) => {
      e.preventDefault();
      cancelAnimationFrame(glide);
      const rect = canvas.getBoundingClientRect();
      scene.view = zoomView(scene.view, { x: e.clientX - rect.left, y: e.clientY - rect.top }, e.deltaY);
      schedule();
    };
    const onScheme = () => {
      scene.palette = readPalette();
      schedule();
    };

    /** Draws the nodes at a new size, and lets the layout settle again so bigger nodes make room for each other. */
    const setNodeSize = (size: number) => {
      if (nodes.every((n) => n.size === size)) return;
      for (const n of nodes) n.size = size;
      simulation.alpha(Math.max(simulation.alpha(), 0.2)).restart();
      schedule();
    };

    /** Lets the layout settle again with longer or shorter links and a stronger or weaker push between nodes. */
    const setSpacing = (next: number) => {
      if (next === laidOutAt) return;
      laidOutAt = next;
      const f = layoutForces(next);
      link.distance(f.linkDistance);
      charge.strength(f.charge);
      simulation.alpha(Math.max(simulation.alpha(), 0.3)).restart();
    };

    redraw.current = schedule;
    respace.current = setSpacing;
    resizeNodes.current = setNodeSize;
    glideTo.current = glideToNode;
    const observer = new ResizeObserver(resize);
    observer.observe(canvas);
    canvas.addEventListener("pointerdown", onPointerDown);
    canvas.addEventListener("pointermove", onPointerMove);
    canvas.addEventListener("pointerup", onPointerUp);
    canvas.addEventListener("wheel", onWheel, { passive: false });
    // Light/dark changes (the person's choice, or the system's) show as the page's dark class.
    const scheme = new MutationObserver(onScheme);
    scheme.observe(document.documentElement, { attributes: true, attributeFilter: ["class"] });
    return () => {
      simulation.stop();
      observer.disconnect();
      cancelAnimationFrame(frame);
      cancelAnimationFrame(glide);
      canvas.removeEventListener("pointerdown", onPointerDown);
      canvas.removeEventListener("pointermove", onPointerMove);
      canvas.removeEventListener("pointerup", onPointerUp);
      canvas.removeEventListener("wheel", onWheel);
      scheme.disconnect();
    };
  }, [data]);

  // Redraw when the search's results or chosen node change, when the icons arrive, and when titles or activity are turned
  // on or off.
  // biome-ignore lint/correctness/useExhaustiveDependencies: these are what the drawing depends on; redraw is a ref
  useEffect(() => redraw.current(), [highlight, focusId, library, allTitles, showActivity]);

  useEffect(() => resizeNodes.current(nodeSize), [nodeSize]);
  useEffect(() => respace.current(spacing), [spacing]);

  // Glide to each node chosen from the search (again when the same one is chosen again).
  // biome-ignore lint/correctness/useExhaustiveDependencies: seq is what asks for a glide; glideTo is a ref
  useEffect(() => {
    if (focus) glideTo.current(focus.id);
  }, [focus?.seq, data]);

  return (
    <canvas
      ref={canvasRef}
      className="block size-full cursor-grab touch-none"
      aria-label={props.ariaLabel ?? "Graph of docs and links"}
      data-tour={props.ariaLabel ? undefined : "graph-canvas"}
    />
  );
}

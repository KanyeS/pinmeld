/**
 * Boards: a canvas of doc cards, notes, a link and a kanban card, in columns, joined by arrows. Rosie drags a note into
 * a column with her selection box showing her name, John draws an arrow and animates it, and Leo adds a note. The arrow
 * between the two docs is drawn by itself, as the app does for `[[links]]`. The visitor can drag the cards; doing so
 * ends the demo, and the arrows follow.
 *
 * The canvas is a fixed size (it scrolls sideways on narrow screens), so nothing around it moves.
 */
import { $, $$, h } from "../lib/dom";
import { JOHN, LEO, type Person, ROSIE } from "../lib/people";
import { type Ctx, scene } from "../lib/scene";
import { Stage } from "../lib/stage";

interface Edge {
  from: string;
  to: string;
  label?: string;
  /** Drawn for a [[link]] between docs, rather than by someone. */
  auto?: boolean;
  /** Moving dashes (the ✨ by an arrow's label). */
  flow?: boolean;
}

const SVG = "http://www.w3.org/2000/svg";

export function boards(): void {
  const board = $("#board");
  const svg = $<SVGSVGElement>("#board-edges");
  const cardOf = (id: string) => $(`[data-id="${id}"]`, board);
  const home = new Map<HTMLElement, { left: string; top: string }>();
  for (const el of $$(".board-card, .board-col", board)) home.set(el, { left: el.style.left, top: el.style.top });

  let edges: Edge[] = [];
  /** An arrow being drawn: from a card to a point on the board. */
  let drawing: { from: string; x: number; y: number } | null = null;

  /** Where the line from a's centre towards (x, y) leaves a's box. */
  const exit = (a: HTMLElement, x: number, y: number) => {
    const cx = a.offsetLeft + a.offsetWidth / 2;
    const cy = a.offsetTop + a.offsetHeight / 2;
    const dx = x - cx;
    const dy = y - cy;
    const sx = dx ? a.offsetWidth / 2 / Math.abs(dx) : Infinity;
    const sy = dy ? a.offsetHeight / 2 / Math.abs(dy) : Infinity;
    const s = Math.min(sx, sy, 1);
    return { x: cx + dx * s, y: cy + dy * s };
  };
  const centre = (a: HTMLElement) => ({ x: a.offsetLeft + a.offsetWidth / 2, y: a.offsetTop + a.offsetHeight / 2 });

  const drawEdges = () => {
    svg.replaceChildren();
    for (const old of $$(".board-label", board)) old.remove();
    const defs = document.createElementNS(SVG, "defs");
    defs.innerHTML =
      '<marker id="bh" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0L10 5L0 10z" fill="context-stroke"/></marker>';
    svg.append(defs);
    const line = (a: { x: number; y: number }, b: { x: number; y: number }, className: string) => {
      const path = document.createElementNS(SVG, "path");
      path.setAttribute("d", `M${a.x} ${a.y}L${b.x} ${b.y}`);
      path.setAttribute("class", className);
      path.setAttribute("marker-end", "url(#bh)");
      svg.append(path);
    };
    for (const e of edges) {
      const from = cardOf(e.from);
      const to = cardOf(e.to);
      const a = exit(from, centre(to).x, centre(to).y);
      const b = exit(to, centre(from).x, centre(from).y);
      line(a, b, `${e.auto ? "auto" : "own"}${e.flow ? " flow" : ""}`);
      if (e.label) {
        const label = h("span", { className: `board-label${e.flow ? " flowing" : ""}`, textContent: e.label });
        label.style.left = `${(a.x + b.x) / 2}px`;
        label.style.top = `${(a.y + b.y) / 2}px`;
        board.append(label);
      }
    }
    if (drawing) {
      const from = cardOf(drawing.from);
      line(exit(from, drawing.x, drawing.y), drawing, "own drawing");
    }
  };

  /** Someone's selection box around a card, in their colour with their name, as boards show others' selections. */
  const selectBy = (el: HTMLElement | null, person: Person | null) => {
    for (const other of $$(".board-card.sel", board)) {
      if (other !== el) other.classList.remove("sel");
    }
    if (!el || !person) return;
    el.classList.add("sel");
    el.style.setProperty("--c", person.color);
    el.dataset.who = person.name;
  };

  const moveCard = (el: HTMLElement, left: number, top: number) => {
    el.style.left = `${left}px`;
    el.style.top = `${top}px`;
    drawEdges();
  };

  const stage = new Stage(board);
  const rosie = stage.person(ROSIE);
  const john = stage.person(JOHN);
  const leo = stage.person(LEO);

  const reset = () => {
    for (const [el, at] of home) Object.assign(el.style, at);
    for (const extra of $$(".board-card.added", board)) extra.remove();
    selectBy(null, null);
    drawing = null;
    edges = [{ from: "spec", to: "bugs", auto: true }];
    drawEdges();
    for (const c of [rosie, john, leo]) c.hide();
  };
  reset();

  /** Drags a card to (left, top) on the board, with the person's pointer on it. */
  const drag = async (ctx: Ctx, person: typeof rosie, el: HTMLElement, left: number, top: number, ms = 1300) => {
    await person.moveTo(ctx, { el, x: 0.5, y: 0.25 }, 900);
    const from = { left: el.offsetLeft, top: el.offsetTop };
    await ctx.animate(ms, (t) => {
      moveCard(el, from.left + (left - from.left) * t, from.top + (top - from.top) * t);
      person.place(stageCursor(el));
    });
  };
  const stageCursor = (el: HTMLElement) => {
    const r = el.getBoundingClientRect();
    return { x: r.left + r.width / 2 + scrollX, y: r.top + r.height * 0.25 + scrollY };
  };

  const run = scene(
    $("#boards"),
    async (ctx) => {
      reset();
      await ctx.sleep(600);
      // Rosie files the question into the Checkout column.
      const question = cardOf("n2");
      await rosie.moveTo(ctx, { el: question, x: 0.5, y: 0.25 }, 900);
      selectBy(question, ROSIE);
      await ctx.sleep(300);
      await drag(ctx, rosie, question, 374, 350);
      await ctx.sleep(500);
      // John draws an arrow from the bugs doc to the page they were found on, then sets it moving.
      const bugs = cardOf("bugs");
      const page = cardOf("page");
      await john.moveTo(ctx, { el: bugs, x: 1, y: 0.5 }, 1000);
      selectBy(bugs, JOHN);
      const start = { x: bugs.offsetLeft + bugs.offsetWidth, y: bugs.offsetTop + bugs.offsetHeight / 2 };
      const end = centre(page);
      await ctx.animate(1000, (t) => {
        drawing = { from: "bugs", x: start.x + (end.x - start.x) * t, y: start.y + (end.y - start.y) * t };
        drawEdges();
        const r = board.getBoundingClientRect();
        john.place({ x: r.left + drawing.x + scrollX, y: r.top + drawing.y + scrollY });
      });
      drawing = null;
      const arrow: Edge = { from: "bugs", to: "page", label: "found here" };
      edges.push(arrow);
      drawEdges();
      await ctx.sleep(700);
      await john.moveTo(ctx, { el: $(".board-label:last-of-type", board) }, 700);
      arrow.flow = true;
      drawEdges();
      selectBy(null, null);
      await ctx.sleep(900);
      // Leo double-clicks empty space for a new note.
      await leo.moveTo(ctx, () => {
        const r = board.getBoundingClientRect();
        return { x: r.left + 850 + scrollX, y: r.top + 340 + scrollY };
      });
      const text = h("p");
      const note = h("div", { className: "board-card note yellow added" }, text);
      Object.assign(note.style, { left: "800px", top: "320px", width: "220px" });
      board.append(note);
      selectBy(note, LEO);
      await ctx.type("Ship Friday, after QA signs off?", (s) => (text.textContent = s), 24);
      await ctx.sleep(600);
      selectBy(null, null);
      leo.hide();
      await ctx.sleep(4200);
    },
    { gap: 600, reset },
  );

  // The visitor drags cards: the demo stops where it is, and the arrows follow.
  /** The last card picked up stays on top of the others. */
  let stack = 1;
  board.addEventListener("pointerdown", (event) => {
    const el = (event.target as Element).closest<HTMLElement>(".board-card");
    if (!el) return;
    event.preventDefault();
    run.stop();
    for (const c of [rosie, john, leo]) c.hide();
    drawing = null;
    selectBy(el, null);
    for (const other of $$(".board-card.sel", board)) other.classList.remove("sel");
    el.classList.add("held");
    el.style.zIndex = String(++stack);
    const grab = { x: event.clientX - el.offsetLeft, y: event.clientY - el.offsetTop };
    const move = (e: PointerEvent) => {
      const left = Math.max(0, Math.min(board.offsetWidth - el.offsetWidth, e.clientX - grab.x));
      const top = Math.max(50, Math.min(board.offsetHeight - el.offsetHeight, e.clientY - grab.y));
      moveCard(el, left, top);
    };
    const up = () => {
      el.classList.remove("held");
      removeEventListener("pointermove", move);
      removeEventListener("pointerup", up);
    };
    addEventListener("pointermove", move);
    addEventListener("pointerup", up);
  });
}

/**
 * Kanbans: Michael drags a bug to In progress and the Jira sync says so; Rosie opens a task, ticks its last sub-task in
 * the panel at the side and moves it to Done. The visitor can drag cards between columns and click one to open it.
 *
 * The board has a fixed height and the panel lies over it, so nothing around the section moves.
 */
import { $, $$, h } from "../lib/dom";
import { JOHN, LEO, MICHAEL, type Person, ROSIE } from "../lib/people";
import { type Ctx, scene } from "../lib/scene";
import { Stage } from "../lib/stage";

type Column = "todo" | "doing" | "done";
type Kind = "bug" | "story" | "task";

interface Task {
  key: string;
  title: string;
  kind: Kind;
  priority: "high" | "medium" | "low";
  who: Person | null;
  due?: string;
  subtasks?: [string, boolean][] | undefined;
  linked?: string;
  column: Column;
}

const START: Task[] = [
  {
    key: "NW-14",
    title: "Cookie banner covers the pay button on iPhone SE",
    kind: "bug",
    priority: "high",
    who: MICHAEL,
    due: "Fri",
    linked: "Comment #4 · shop.example/checkout",
    column: "todo",
  },
  {
    key: "NW-16",
    title: "Sale price missing on product cards",
    kind: "bug",
    priority: "medium",
    who: null,
    column: "todo",
  },
  { key: "NW-17", title: "Journal: add the trail map", kind: "story", priority: "low", who: JOHN, column: "todo" },
  {
    key: "NW-15",
    title: "Summer sale banner and countdown",
    kind: "story",
    priority: "medium",
    who: ROSIE,
    due: "Thu",
    subtasks: [
      ["Banner copy signed off", true],
      ["Countdown ends Sunday 23:59", false],
    ],
    linked: "Summer sale spec",
    column: "doing",
  },
  { key: "NW-11", title: "Retina hero images", kind: "task", priority: "low", who: LEO, column: "done" },
];

/** Sets data-* attributes (h() can't: dataset is read-only). */
function withData<T extends HTMLElement>(el: T, data: Record<string, string>): T {
  Object.assign(el.dataset, data);
  return el;
}

const ICON: Record<Kind, string> = { bug: "🐞", story: "★", task: "✓" };
const COLUMN_NAME: Record<Column, string> = { todo: "To do", doing: "In progress", done: "Done" };
const JIRA_STATUS: Record<Column, string> = { todo: "To Do", doing: "In Progress", done: "Done" };

export function kanban(): void {
  const app = $("#kanban-app");
  const panel = $("#kb-panel");
  const sync = $("#kb-sync");
  const syncText = $("#kb-sync-text");
  const lists = Object.fromEntries(
    $$(".kb-col", app).map((col) => [col.dataset.col as Column, $(".kb-list", col)]),
  ) as Record<Column, HTMLElement>;

  let tasks: Task[] = [];
  let open: Task | null = null;
  const cardOf = (key: string) => $(`.kb-card[data-key="${key}"]`, app);

  const render = () => {
    for (const column of Object.keys(lists) as Column[]) {
      const list = lists[column];
      const here = tasks.filter((t) => t.column === column);
      list.replaceChildren(...here.map(card));
      $("h6 span", list.parentElement!).textContent = String(here.length);
    }
    renderPanel();
  };

  const card = (t: Task) => {
    const done = t.subtasks?.filter(([, d]) => d).length ?? 0;
    const el = h(
      "div",
      { className: `kb-card${open === t ? " open" : ""}` },
      h("p", { textContent: t.title }),
      h(
        "div",
        { className: "kb-meta" },
        h("span", { className: `kb-kind ${t.kind}`, textContent: ICON[t.kind] }),
        h("code", { textContent: t.key }),
        t.subtasks ? h("span", { className: "kb-subs", textContent: `${done}/${t.subtasks.length}` }) : "",
        h("span", { className: `kb-pri ${t.priority}`, title: `${t.priority} priority` }),
        t.who
          ? h("span", { className: "face", style: { "--c": t.who.color }, textContent: t.who.name[0] ?? "" })
          : h("span", { className: "face none", textContent: "?" }),
      ),
    );
    return withData(el, { key: t.key });
  };

  const renderPanel = () => {
    panel.classList.toggle("on", Boolean(open));
    panel.setAttribute("aria-hidden", String(!open));
    if (!open) return;
    const t = open;
    const field = (name: string, value: Node | string) =>
      h("div", { className: "kb-field" }, h("span", { textContent: name }), h("span", {}, value));
    const close = h("button", { type: "button", className: "kb-close", textContent: "×", title: "Close" });
    close.addEventListener("click", () => {
      open = null;
      render();
    });
    panel.replaceChildren(
      h(
        "div",
        { className: "kb-phead" },
        h("span", { className: `kb-kind ${t.kind}`, textContent: ICON[t.kind] }),
        h("code", { textContent: t.key }),
        close,
      ),
      h("h5", { textContent: t.title, role: "presentation" }),
      field("Status", h("span", { className: "kb-status", textContent: COLUMN_NAME[t.column] })),
      field("Assignee", t.who ? t.who.name : "Unassigned"),
      field("Priority", t.priority[0]!.toUpperCase() + t.priority.slice(1)),
      field("Due", t.due ?? "None"),
      ...(t.subtasks
        ? [
            h("h6", { textContent: "Sub-tasks", role: "presentation" }),
            ...t.subtasks.map(([name, done], i) => {
              const box = withData(h("span", { className: `kb-check${done ? " on" : ""}` }), { sub: String(i) });
              return h("div", { className: "kb-sub" }, box, h("span", { textContent: name }));
            }),
          ]
        : []),
      ...(t.linked
        ? [
            h("h6", { textContent: "Linked from", role: "presentation" }),
            h("p", { className: "kb-link", textContent: t.linked }),
          ]
        : []),
    );
  };

  /** The Jira sync, saying what it sent. */
  const synced = (t: Task) => {
    sync.classList.remove("pulse");
    void sync.offsetWidth;
    sync.classList.add("pulse");
    syncText.textContent = `${t.key} → ${JIRA_STATUS[t.column]} in Jira`;
  };

  const moveTo = (t: Task, column: Column, before?: Task) => {
    tasks = tasks.filter((x) => x !== t);
    t.column = column;
    const at = before ? tasks.indexOf(before) : -1;
    if (at >= 0) tasks.splice(at, 0, t);
    else tasks.push(t);
    render();
    synced(t);
  };

  const stage = new Stage(app);
  const michael = stage.person(MICHAEL);
  const rosie = stage.person(ROSIE);

  const reset = () => {
    tasks = START.map((t) => ({ ...t, subtasks: t.subtasks?.map(([n, d]) => [n, d] as [string, boolean]) }));
    open = null;
    syncText.textContent = "Follows Jira · NW";
    sync.classList.remove("pulse");
    render();
    michael.hide();
    rosie.hide();
  };
  reset();

  /** Someone drags a card to the end of a column: a ghost follows their pointer, then the card lands. */
  const drag = async (ctx: Ctx, person: typeof michael, t: Task, column: Column) => {
    const el = cardOf(t.key);
    await person.moveTo(ctx, { el, x: 0.4, y: 0.4 }, 1000);
    const from = el.getBoundingClientRect();
    const list = lists[column];
    const target = list.lastElementChild?.getBoundingClientRect();
    const to = {
      x: list.getBoundingClientRect().left,
      y: target ? target.bottom + 8 : list.getBoundingClientRect().top,
    };
    const ghost = el.cloneNode(true) as HTMLElement;
    ghost.classList.add("ghost");
    const appBox = app.getBoundingClientRect();
    Object.assign(ghost.style, {
      width: `${from.width}px`,
      left: `${from.left - appBox.left}px`,
      top: `${from.top - appBox.top}px`,
    });
    app.append(ghost);
    el.classList.add("lifted");
    await ctx.animate(1100, (s) => {
      const x = from.left + (to.x - from.left) * s - appBox.left;
      const y = from.top + (to.y - from.top) * s - appBox.top;
      ghost.style.left = `${x}px`;
      ghost.style.top = `${y}px`;
      const g = ghost.getBoundingClientRect();
      person.place({ x: g.left + g.width * 0.4 + scrollX, y: g.top + g.height * 0.4 + scrollY });
    });
    ghost.remove();
    moveTo(t, column);
  };

  const run = scene(
    $("#kanban"),
    async (ctx) => {
      reset();
      await ctx.sleep(700);
      const bug = tasks.find((t) => t.key === "NW-14")!;
      await drag(ctx, michael, bug, "doing");
      await ctx.sleep(1400);
      // Rosie opens the banner story, ticks the last sub-task and moves it along.
      const story = tasks.find((t) => t.key === "NW-15")!;
      await rosie.moveTo(ctx, { el: cardOf(story.key), x: 0.3, y: 0.3 }, 1000);
      open = story;
      render();
      await ctx.sleep(900);
      await rosie.moveTo(ctx, { el: $('[data-sub="1"]', panel) }, 900);
      story.subtasks![1]![1] = true;
      render();
      await ctx.sleep(900);
      open = null;
      render();
      await ctx.sleep(300);
      await drag(ctx, rosie, story, "done");
      await ctx.sleep(1200);
      michael.hide();
      rosie.hide();
      await ctx.sleep(3200);
    },
    { gap: 600, reset },
  );

  // The visitor: click a card to open it, drag it to another column.
  let stopped = false;
  const takeOver = () => {
    if (stopped) return;
    stopped = true;
    run.stop();
    michael.hide();
    rosie.hide();
  };
  app.addEventListener("pointerdown", (event) => {
    const el = (event.target as Element).closest<HTMLElement>(".kb-card:not(.ghost)");
    if (!el) return;
    takeOver();
    event.preventDefault();
    const t = tasks.find((x) => x.key === el.dataset.key)!;
    const start = { x: event.clientX, y: event.clientY };
    const box = el.getBoundingClientRect();
    const appBox = app.getBoundingClientRect();
    let ghost: HTMLElement | null = null;
    const move = (e: PointerEvent) => {
      if (!ghost && Math.hypot(e.clientX - start.x, e.clientY - start.y) < 5) return;
      if (!ghost) {
        ghost = el.cloneNode(true) as HTMLElement;
        ghost.classList.add("ghost");
        ghost.style.width = `${box.width}px`;
        app.append(ghost);
        el.classList.add("lifted");
      }
      ghost.style.left = `${box.left - appBox.left + e.clientX - start.x}px`;
      ghost.style.top = `${box.top - appBox.top + e.clientY - start.y}px`;
    };
    const up = (e: PointerEvent) => {
      removeEventListener("pointermove", move);
      removeEventListener("pointerup", up);
      if (!ghost) {
        open = open === t ? null : t;
        render();
        return;
      }
      ghost.remove();
      el.classList.remove("lifted");
      const column = $$(".kb-col", app).find((col) => {
        const r = col.getBoundingClientRect();
        return e.clientX >= r.left && e.clientX <= r.right;
      });
      if (column && column.dataset.col !== t.column) moveTo(t, column.dataset.col as Column);
    };
    addEventListener("pointermove", move);
    addEventListener("pointerup", up);
  });
  panel.addEventListener("click", (event) => {
    const sub = (event.target as Element).closest<HTMLElement>("[data-sub]");
    if (!sub || !open?.subtasks) return;
    takeOver();
    const item = open.subtasks[Number(sub.dataset.sub)]!;
    item[1] = !item[1];
    render();
  });
}

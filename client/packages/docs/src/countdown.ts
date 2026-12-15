/**
 * Countdowns in docs ([[countdown:…]], see docMarkdown.ts): reading.ts writes a placeholder with the moment and the date
 * as text, and this keeps each one ticking once a second while it's on the page. One timer serves every countdown on
 * the page; it stops when none are left. The time is worked out from the clock on every tick, so a tab that was in the
 * background is right as soon as it's back.
 */

const units = [
  ["days", 86_400],
  ["hours", 3_600],
  ["minutes", 60],
  ["seconds", 1],
] as const;

/** The parts of the time left: whole days, then hours, minutes and seconds. All zero once it's gone. */
export function timeLeft(ms: number): { days: number; hours: number; minutes: number; seconds: number } {
  let rest = Math.max(0, Math.ceil(ms / 1000));
  const parts = { days: 0, hours: 0, minutes: 0, seconds: 0 };
  for (const [unit, size] of units) {
    parts[unit] = Math.floor(rest / size);
    rest %= size;
  }
  return parts;
}

const pad = (n: number) => String(n).padStart(2, "0");

/** The time left as it reads in a line: 3d 04:12:09, or 04:12:09 within a day. */
export function inlineLeft(ms: number): string {
  const t = timeLeft(ms);
  const clock = `${pad(t.hours)}:${pad(t.minutes)}:${pad(t.seconds)}`;
  return t.days > 0 ? `${t.days}d ${clock}` : clock;
}

/** The moment, in the reader's own words and time: Fri 31 Jan 2027, 17:00. */
function whenText(at: Date, dateOnly: boolean): string {
  return at.toLocaleString(undefined, {
    weekday: "short",
    day: "numeric",
    month: "short",
    year: "numeric",
    ...(dateOnly ? {} : { hour: "2-digit", minute: "2-digit" }),
  });
}

const shown = new Set<HTMLElement>();
let timer = 0;

/** Starts the countdowns in `root` that aren't ticking yet. */
export function startCountdowns(root: ParentNode): void {
  for (const el of root.querySelectorAll<HTMLElement>(".doc-countdown[data-countdown-at]:not([data-done])")) {
    const at = new Date(el.dataset.countdownAt ?? "");
    if (Number.isNaN(at.getTime())) continue;
    el.dataset.done = "";
    build(el, at);
    shown.add(el);
  }
  if (shown.size > 0 && !timer) {
    // On the second, so every countdown on the page turns over together and none skips a number.
    timer = window.setTimeout(
      function tick() {
        tickAll();
        timer = shown.size > 0 ? window.setTimeout(tick, 1000 - (Date.now() % 1000) + 5) : 0;
      },
      1000 - (Date.now() % 1000) + 5,
    );
  }
}

function tickAll(): void {
  const now = Date.now();
  for (const el of shown) {
    if (!el.isConnected) shown.delete(el);
    else update(el, now);
  }
}

/** Countdown parts kept on the element, so each tick changes only the text. */
interface Parts {
  at: number;
  /** Units in the box, or the text in a line. */
  values: Partial<Record<(typeof units)[number][0], HTMLElement>>;
  inline?: HTMLElement;
  status: HTMLElement | null;
  ended: boolean | null;
}
const parts = new WeakMap<HTMLElement, Parts>();

function build(el: HTMLElement, at: Date): void {
  const title = el.dataset.title ?? "";
  const dateOnly = el.dataset.dateOnly !== undefined;
  const when = whenText(at, dateOnly);
  el.setAttribute("role", "timer");
  el.title = when;
  const p: Parts = { at: at.getTime(), values: {}, status: null, ended: null };
  if (el.classList.contains("doc-countdown-block")) {
    const head = document.createElement("span");
    head.className = "doc-countdown-head";
    if (title) {
      const name = document.createElement("span");
      name.className = "doc-countdown-title";
      name.textContent = title;
      head.append(name);
    }
    const status = document.createElement("span");
    status.className = "doc-countdown-when";
    head.append(status);
    p.status = status;
    const row = document.createElement("span");
    row.className = "doc-countdown-units";
    for (const [unit] of units) {
      const box = document.createElement("span");
      box.className = "doc-countdown-unit";
      const value = document.createElement("span");
      value.className = "doc-countdown-value";
      const label = document.createElement("span");
      label.className = "doc-countdown-label";
      label.textContent = unit;
      box.append(value, label);
      row.append(box);
      p.values[unit] = value;
    }
    el.replaceChildren(head, row);
  } else {
    const text = document.createElement("span");
    text.className = "doc-countdown-text";
    if (title) {
      const name = document.createElement("span");
      name.className = "doc-countdown-title";
      name.textContent = title;
      el.replaceChildren(name, " ", text);
    } else el.replaceChildren(text);
    p.inline = text;
  }
  el.dataset.when = when;
  parts.set(el, p);
  update(el, Date.now());
}

function update(el: HTMLElement, now: number): void {
  const p = parts.get(el);
  if (!p) return;
  const ms = p.at - now;
  const ended = ms <= 0;
  if (ended !== p.ended) {
    p.ended = ended;
    el.classList.toggle("doc-countdown-ended", ended);
    if (p.status) p.status.textContent = ended ? `Ended ${el.dataset.when}` : (el.dataset.when ?? "");
  }
  if (p.inline) {
    const title = el.dataset.title;
    p.inline.textContent = ended ? (title ? "has ended" : "Ended") : title ? `in ${inlineLeft(ms)}` : inlineLeft(ms);
    return;
  }
  const t = timeLeft(ms);
  for (const [unit] of units) {
    const value = p.values[unit];
    const text = unit === "days" ? String(t[unit]) : pad(t[unit]);
    if (value && value.textContent !== text) value.textContent = text;
  }
}

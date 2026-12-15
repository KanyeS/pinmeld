import effectsCss from "./styles/effects.css?inline";

/**
 * While the tab is being recorded: rings where the person clicks, so viewers can see the clicks, a short trail behind
 * the cursor, so it's easy to follow, the keys pressed, in the bottom right, and a pen that draws lines that fade, for
 * pointing things out. Drawn on the page (just under Pinmeld's panel) so they're in the recording; nothing shows when
 * it isn't recording.
 */

/** How long a click's ring and a drawn line take to fade, in milliseconds. */
export const RING_MS = 650;
export const FADE_MS = 1500;
const PEN = "#ef4444";
const TRAIL = "#f59e0b";
/** How long the cursor's trail lasts behind it, in milliseconds. */
export const TRAIL_MS = 450;
/** How long a key stays shown after it was last pressed, and how many are shown at once. */
export const KEY_MS = 1800;
const MAX_KEYS = 3;
/** Typing carries on in the same box while the keys come within this long of each other. */
const TYPING_GAP_MS = 1000;

interface Point {
  x: number;
  y: number;
  at: number;
}

/** How visible a drawn point is `age` ms after it was drawn: fully at first, then fading out. Exported for tests. */
export function fadeOf(age: number): number {
  if (age <= FADE_MS * 0.4) return 1;
  return Math.max(0, 1 - (age - FADE_MS * 0.4) / (FADE_MS * 0.6));
}

/** A key press as shown: typed text joins up with the text before it; anything else gets its own box. */
export interface KeyPress {
  text: string;
  typed: boolean;
}

const mac = /Mac|iPhone|iPad/.test(globalThis.navigator?.platform ?? "");

const NAMED: Record<string, string> = {
  Enter: "Enter ⏎",
  Backspace: "⌫",
  Delete: "Del",
  Tab: "Tab ⇥",
  Escape: "Esc",
  ArrowLeft: "←",
  ArrowRight: "→",
  ArrowUp: "↑",
  ArrowDown: "↓",
  PageUp: "PgUp",
  PageDown: "PgDn",
  " ": "Space",
};

/**
 * What a key press shows, or null for none (a modifier on its own). Characters typed in a password box show as dots,
 * so a recording never gives one away. Exported for tests.
 */
export function keyPress(e: KeyboardEvent, secret = false): KeyPress | null {
  const key = e.key;
  if (!key || ["Shift", "Control", "Alt", "Meta", "CapsLock", "AltGraph", "Fn", "Dead", "Unidentified"].includes(key))
    return null;
  const printable = [...key].length === 1;
  // Typing (a space included): joins up with the text before it.
  if (printable && !e.ctrlKey && !e.metaKey && !e.altKey) return { text: secret ? "•" : key, typed: true };
  const parts: string[] = [];
  if (e.ctrlKey) parts.push(mac ? "⌃" : "Ctrl");
  if (e.altKey) parts.push(mac ? "⌥" : "Alt");
  if (e.shiftKey) parts.push(mac ? "⇧" : "Shift");
  if (e.metaKey) parts.push(mac ? "⌘" : "Win");
  parts.push(NAMED[key] ?? (printable ? key.toUpperCase() : key));
  return { text: parts.join(mac ? "" : " + "), typed: false };
}

/** Whether a key press is going into a password box (looked for through open shadow roots). */
function isSecret(e: KeyboardEvent): boolean {
  const target = e.composedPath()[0];
  return target instanceof HTMLInputElement && target.type === "password";
}

interface ShownKey {
  el: HTMLElement;
  text: string;
  typed: boolean;
  count: number;
  last: number;
  timer: number;
}

export class RecordingEffects {
  #recording = false;
  #drawing = false;
  #host: HTMLElement | null = null;
  #root: ShadowRoot | null = null;
  #canvas: HTMLCanvasElement | null = null;
  #hint: HTMLElement | null = null;
  #strokes: Point[][] = [];
  #current: Point[] | null = null;
  #trail: Point[] = [];
  #keysBox: HTMLElement | null = null;
  #keys: ShownKey[] = [];
  #frame = 0;

  readonly #onClick = (e: PointerEvent) => {
    if (this.#recording && !this.#drawing && e.isPrimary) this.#ring(e.clientX, e.clientY);
  };

  readonly #onKey = (e: KeyboardEvent) => {
    if (e.key === "Escape" && this.#drawing) this.#setDrawing(false);
    // Not what's typed in Pinmeld's own panel (the comment being written): only what's done on the page.
    if (this.#recording && !(e.composedPath()[0] as Element | undefined)?.localName?.startsWith("pinmeld-"))
      this.#showKey(e);
  };

  readonly #onMove = (e: PointerEvent) => {
    if (!this.#recording || this.#drawing || e.pointerType !== "mouse") return;
    this.#trail.push({ x: e.clientX, y: e.clientY, at: performance.now() });
    this.#animate();
  };

  /** The tab started or stopped being recorded. */
  setRecording(on: boolean): void {
    if (on === this.#recording) return;
    this.#recording = on;
    if (on) {
      this.#ensureHost();
      document.addEventListener("pointerdown", this.#onClick, { capture: true, passive: true });
      document.addEventListener("keydown", this.#onKey, true);
      document.addEventListener("pointermove", this.#onMove, { capture: true, passive: true });
    } else {
      document.removeEventListener("pointerdown", this.#onClick, true);
      document.removeEventListener("keydown", this.#onKey, true);
      document.removeEventListener("pointermove", this.#onMove, true);
      this.#setDrawing(false);
      for (const key of this.#keys) clearTimeout(key.timer);
      this.#keys = [];
      this.#trail = [];
      this.#host?.remove();
      this.#host = null;
      this.#keysBox = null;
    }
  }

  toggleDrawing(): void {
    if (this.#recording) this.#setDrawing(!this.#drawing);
  }

  #ensureHost(): void {
    if (this.#host?.isConnected) return;
    const host = document.createElement("pinmeld-effects");
    host.setAttribute("style", "all:initial;position:fixed;inset:0;z-index:2147483646;pointer-events:none;");
    const root = host.attachShadow({ mode: "closed" });
    const style = document.createElement("style");
    style.textContent = effectsCss;
    const canvas = document.createElement("canvas");
    canvas.addEventListener("pointerdown", (e) => this.#penDown(e));
    canvas.addEventListener("pointermove", (e) => this.#penMove(e));
    canvas.addEventListener("pointerup", () => this.#penUp());
    canvas.addEventListener("pointercancel", () => this.#penUp());
    const keys = document.createElement("div");
    keys.className = "keys";
    root.append(style, canvas, keys);
    document.documentElement.append(host);
    this.#host = host;
    this.#root = root;
    this.#canvas = canvas;
    this.#keysBox = keys;
  }

  /** Shows a key press in the bottom right: typing joins the box before it, a key pressed again counts up. */
  #showKey(e: KeyboardEvent): void {
    const press = keyPress(e, isSecret(e));
    if (!press || !this.#keysBox) return;
    const now = performance.now();
    const last = this.#keys.at(-1);
    let shown: ShownKey;
    if (last && press.typed && last.typed && now - last.last < TYPING_GAP_MS) {
      shown = last;
      shown.text = (shown.text + press.text).slice(-24);
    } else if (last && !press.typed && !last.typed && last.text === press.text && now - last.last < KEY_MS) {
      shown = last;
      shown.count++;
    } else {
      const el = document.createElement("div");
      el.className = "key";
      this.#keysBox.append(el);
      shown = { el, text: press.text, typed: press.typed, count: 1, last: now, timer: 0 };
      this.#keys.push(shown);
      while (this.#keys.length > MAX_KEYS) this.#dropKey(this.#keys[0] as ShownKey);
    }
    shown.last = now;
    shown.el.textContent = shown.count > 1 ? `${shown.text} ×${shown.count}` : shown.text;
    shown.el.classList.toggle("typed", shown.typed);
    shown.el.classList.remove("fading");
    clearTimeout(shown.timer);
    shown.timer = window.setTimeout(() => {
      shown.el.classList.add("fading");
      shown.timer = window.setTimeout(() => this.#dropKey(shown), 300);
    }, KEY_MS);
  }

  #dropKey(key: ShownKey): void {
    clearTimeout(key.timer);
    key.el.remove();
    this.#keys = this.#keys.filter((k) => k !== key);
  }

  #ring(x: number, y: number): void {
    const ring = document.createElement("div");
    ring.className = "ring";
    ring.style.left = `${x}px`;
    ring.style.top = `${y}px`;
    this.#root?.append(ring);
    setTimeout(() => ring.remove(), RING_MS);
  }

  #setDrawing(on: boolean): void {
    this.#drawing = on;
    this.#canvas?.classList.toggle("drawing", on);
    if (on && !this.#hint) {
      this.#hint = document.createElement("div");
      this.#hint.className = "hint";
      this.#hint.textContent = "Drawing · Esc to stop";
      this.#root?.append(this.#hint);
    } else if (!on) {
      this.#hint?.remove();
      this.#hint = null;
      this.#penUp();
    }
  }

  #penDown(e: PointerEvent): void {
    if (!this.#drawing) return;
    this.#canvas?.setPointerCapture(e.pointerId);
    this.#current = [{ x: e.clientX, y: e.clientY, at: performance.now() }];
    this.#strokes.push(this.#current);
    this.#animate();
  }

  #penMove(e: PointerEvent): void {
    this.#current?.push({ x: e.clientX, y: e.clientY, at: performance.now() });
  }

  #penUp(): void {
    this.#current = null;
  }

  /** Redraws the lines and the cursor's trail each frame, each part fading with its age, until they've all gone. */
  #animate(): void {
    if (this.#frame) return;
    const step = () => {
      this.#frame = 0;
      const canvas = this.#canvas;
      const ctx = canvas?.getContext("2d");
      if (!canvas || !ctx) return;
      const ratio = devicePixelRatio || 1;
      if (canvas.width !== Math.round(innerWidth * ratio) || canvas.height !== Math.round(innerHeight * ratio)) {
        canvas.width = Math.round(innerWidth * ratio);
        canvas.height = Math.round(innerHeight * ratio);
      }
      ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
      ctx.clearRect(0, 0, innerWidth, innerHeight);
      ctx.lineCap = "round";
      ctx.lineJoin = "round";
      ctx.lineWidth = 4;
      ctx.strokeStyle = PEN;
      ctx.shadowColor = PEN;
      ctx.shadowBlur = 6;
      const now = performance.now();
      this.#strokes = this.#strokes
        .map((stroke) => (stroke === this.#current ? stroke : stroke.filter((p) => now - p.at < FADE_MS)))
        .filter((stroke) => stroke.length > 0);
      for (const stroke of this.#strokes) {
        for (let i = 1; i < stroke.length; i++) {
          const [a, b] = [stroke[i - 1] as Point, stroke[i] as Point];
          ctx.globalAlpha = fadeOf(now - b.at);
          ctx.beginPath();
          ctx.moveTo(a.x, a.y);
          ctx.lineTo(b.x, b.y);
          ctx.stroke();
        }
      }
      ctx.globalAlpha = 1;
      // The cursor's trail: thick and solid near the cursor, thin and faint further back.
      this.#trail = this.#trail.filter((p) => now - p.at < TRAIL_MS);
      ctx.strokeStyle = TRAIL;
      ctx.shadowColor = "rgba(0, 0, 0, 0.35)";
      ctx.shadowBlur = 3;
      for (let i = 1; i < this.#trail.length; i++) {
        const [a, b] = [this.#trail[i - 1] as Point, this.#trail[i] as Point];
        const left = 1 - (now - b.at) / TRAIL_MS;
        ctx.globalAlpha = 0.75 * left;
        ctx.lineWidth = 1 + 7 * left;
        ctx.beginPath();
        ctx.moveTo(a.x, a.y);
        ctx.lineTo(b.x, b.y);
        ctx.stroke();
      }
      ctx.globalAlpha = 1;
      if (this.#strokes.length > 0 || this.#trail.length > 0) this.#frame = requestAnimationFrame(step);
    };
    this.#frame = requestAnimationFrame(step);
  }
}

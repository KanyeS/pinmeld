/**
 * A Figma frame drawn over the page, to compare the build with its design. It lives in its own closed shadow root, takes
 * no clicks (the page and the comment marks stay usable under it), and draws from bytes on a canvas, so the page's own
 * image rules (CSP) never see a request.
 *
 * Modes:
 * - onion: the design over the page, see-through (opacity);
 * - difference: the design blended with the page so what matches goes black and what differs shows;
 * - swipe: the design to the left of a line across the window, the page to the right;
 * - side: the design in the right half of the window, scrolled along with the page.
 */

export type DesignMode = "onion" | "difference" | "swipe" | "side";

export interface DesignLayout {
  mode: DesignMode;
  /** Onion skin: how much of the design shows, 0–1. */
  opacity: number;
  /** Swipe: where the line is, 0–1 across the window. */
  split: number;
  /** Scale the frame to the page's width; otherwise its own size, centred. */
  fit: boolean;
  /** Moved by hand, in page pixels. */
  offsetX: number;
  offsetY: number;
}

/** Canvases can't be any size; very tall frames are drawn smaller and stretched back. */
const MAX_CANVAS_SIDE = 16_384;

export class DesignView {
  readonly #host: HTMLElement;
  readonly #canvas: HTMLCanvasElement;
  readonly #line: HTMLElement;
  readonly #stopping = new AbortController();
  #frameWidth = 0;
  /** Height over width, of the frame. */
  readonly #aspect: number;
  #layout: DesignLayout;
  #frame = 0;

  constructor(bitmap: ImageBitmap, frameWidth: number, layout: DesignLayout) {
    this.#frameWidth = frameWidth;
    this.#layout = layout;
    this.#host = document.createElement("pinmeld-design");
    const root = this.#host.attachShadow({ mode: "closed" });
    const style = document.createElement("style");
    style.textContent = `
      :host { all: initial; }
      canvas { position: absolute; left: 0; top: 0; display: block; transform-origin: 0 0; }
      .line { position: fixed; top: 0; bottom: 0; width: 2px; margin-left: -1px; background: #f43f5e;
              box-shadow: 0 0 0 1px rgba(255, 255, 255, 0.6); display: none; }
    `;
    this.#canvas = document.createElement("canvas");
    const shrink = Math.min(1, MAX_CANVAS_SIDE / Math.max(bitmap.width, bitmap.height));
    this.#canvas.width = Math.max(1, Math.round(bitmap.width * shrink));
    this.#canvas.height = Math.max(1, Math.round(bitmap.height * shrink));
    this.#canvas.getContext("2d")?.drawImage(bitmap, 0, 0, this.#canvas.width, this.#canvas.height);
    this.#aspect = bitmap.height / bitmap.width;
    this.#line = document.createElement("div");
    this.#line.className = "line";
    root.append(style, this.#canvas, this.#line);
    document.documentElement.append(this.#host);

    const signal = this.#stopping.signal;
    const later = () => this.#schedule();
    window.addEventListener("scroll", later, { passive: true, signal });
    window.addEventListener("resize", later, { passive: true, signal });
    this.#draw();
  }

  set layout(layout: DesignLayout) {
    this.#layout = layout;
    this.#draw();
  }

  /** Keeps the drawing on the page when a single-page app replaces the document's children. */
  ensureAttached(): void {
    if (!this.#host.isConnected) document.documentElement.append(this.#host);
  }

  /**
   * Where a point of the page (document coordinates) falls in the frame, in the frame's own pixels; null in side-by-side
   * mode, where the design isn't over the page.
   */
  designPoint(pageX: number, pageY: number): { x: number; y: number } | null {
    if (this.#layout.mode === "side") return null;
    const { left, top, scale } = this.#placement();
    return { x: (pageX - left) / scale, y: (pageY - top) / scale };
  }

  destroy(): void {
    this.#stopping.abort();
    cancelAnimationFrame(this.#frame);
    this.#host.remove();
  }

  #schedule(): void {
    if (this.#layout.mode !== "side" && this.#layout.mode !== "swipe") return;
    cancelAnimationFrame(this.#frame);
    this.#frame = requestAnimationFrame(() => this.#draw());
  }

  /** The frame's place over the page: its left and top edges, in document coordinates, and page pixels per frame pixel. */
  #placement(): { left: number; top: number; scale: number } {
    const pageWidth = document.documentElement.clientWidth;
    const { fit, offsetX, offsetY } = this.#layout;
    const scale = fit ? pageWidth / this.#frameWidth : 1;
    const left = (fit ? 0 : Math.max(0, (pageWidth - this.#frameWidth) / 2)) + offsetX;
    return { left, top: offsetY, scale };
  }

  #draw(): void {
    const { mode, opacity, split } = this.#layout;
    const host = this.#host.style;
    const canvas = this.#canvas.style;
    const set = (style: CSSStyleDeclaration, name: string, value: string) =>
      style.setProperty(name, value, "important");
    set(host, "pointer-events", "none");
    set(host, "z-index", "2147483640"); // under the comment marks and the panel
    set(host, "mix-blend-mode", mode === "difference" ? "difference" : "normal");
    this.#line.style.display = mode === "swipe" ? "block" : "none";

    if (mode === "side") {
      // The right half of the window, a page's width of design scrolled as far down as the page is.
      const half = window.innerWidth / 2;
      const scale = half / this.#frameWidth;
      set(host, "position", "fixed");
      set(host, "left", `${half}px`);
      set(host, "top", "0");
      set(host, "width", `${half}px`);
      set(host, "height", "100vh");
      set(host, "overflow", "hidden");
      set(host, "background", "#fff");
      set(host, "box-shadow", "-2px 0 0 #f43f5e");
      set(host, "opacity", "1");
      const pageScale = document.documentElement.clientWidth / this.#frameWidth;
      const y = -(window.scrollY / pageScale) * scale + this.#layout.offsetY * scale;
      canvas.width = `${this.#frameWidth * scale}px`;
      canvas.height = `${this.#frameWidth * this.#aspect * scale}px`;
      canvas.transform = `translate(${this.#layout.offsetX * scale}px, ${y}px)`;
      canvas.clipPath = "none";
      return;
    }

    const { left, top, scale } = this.#placement();
    const width = this.#frameWidth * scale;
    set(host, "position", "absolute");
    set(host, "left", "0");
    set(host, "top", "0");
    set(host, "width", "0");
    set(host, "height", "0");
    set(host, "overflow", "visible");
    set(host, "background", "none");
    set(host, "box-shadow", "none");
    set(host, "opacity", mode === "onion" ? String(opacity) : "1");
    canvas.width = `${width}px`;
    canvas.height = `${width * this.#aspect}px`;
    canvas.transform = `translate(${left}px, ${top}px)`;
    if (mode === "swipe") {
      const lineX = window.innerWidth * split;
      this.#line.style.left = `${lineX}px`;
      const shownWidth = window.scrollX + lineX - left;
      canvas.clipPath = `inset(0 ${Math.max(0, width - shownWidth)}px 0 0)`;
    } else {
      canvas.clipPath = "none";
    }
  }
}

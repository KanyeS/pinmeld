/** @jsxImportSource preact */
import type { ComponentChild } from "preact";
import type { PageDesign } from "../lib/live-types";
import { call, messageOf } from "./call";
import { type DesignLayout, type DesignMode, DesignView } from "./design-view";
import { base64ToBytes } from "./page-io";

const MODES: { mode: DesignMode; label: string; title: string }[] = [
  { mode: "onion", label: "Overlay", title: "The design over the page, see-through" },
  { mode: "difference", label: "Difference", title: "What matches goes dark; what differs shows" },
  { mode: "swipe", label: "Swipe", title: "The design left of the line, the page right of it" },
  { mode: "side", label: "Side by side", title: "The design beside the page, scrolled with it" },
];

/**
 * The page's Figma designs (frames linked to the product for this address), and the design view that draws one over the
 * page. While it's on, a new comment notes the frame and the point in it, so people see what the build was compared with.
 */
export class Designs {
  #designs: PageDesign[] = [];
  #loadedFor = "";
  #shown: PageDesign | null = null;
  /** The design picked in the list, shown or not. */
  #chosen: string | null = null;
  #view: DesignView | null = null;
  #loading = false;
  #layout: DesignLayout = { mode: "onion", opacity: 0.5, split: 0.5, fit: true, offsetX: 0, offsetY: 0 };
  /** Where the page was last pressed, in document coordinates: where a new comment's mark went. */
  #lastPress: { x: number; y: number } | null = null;
  /** The frame and point the draft comment was made at. */
  #draftPoint: { frameId: string; x: number; y: number } | null = null;
  readonly #stopping = new AbortController();

  constructor(
    private readonly render: () => void,
    private readonly notes: { show(text: string): void },
  ) {
    window.addEventListener(
      "pointerdown",
      (e) => {
        if (this.#view) this.#lastPress = { x: e.pageX, y: e.pageY };
      },
      { capture: true, passive: true, signal: this.#stopping.signal },
    );
  }

  /** Asks which designs the page has in `projectId`, once per address and product. */
  async load(projectId: string | null, url: string): Promise<void> {
    const key = `${projectId}\n${url}`;
    if (key === this.#loadedFor) return;
    this.#loadedFor = key;
    let designs: PageDesign[] = [];
    if (projectId) {
      try {
        designs = await call<PageDesign[]>({ type: "live.designs", projectId, url });
      } catch {
        // No designs is fine: the page works the same without them.
      }
    }
    if (key !== this.#loadedFor) return;
    this.#designs = designs;
    if (this.#shown && !designs.some((d) => d.frame.id === this.#shown?.frame.id)) this.#close();
    this.render();
  }

  /** A new comment's mark was placed: remembers where it falls in the design being shown. */
  noteDraft(): void {
    const point = this.#lastPress && this.#view?.designPoint(this.#lastPress.x, this.#lastPress.y);
    this.#draftPoint = point && this.#shown ? { frameId: this.#shown.frame.id, ...point } : null;
  }

  /** Notes on a saved comment the design it was made against, if it was made over one. */
  async attach(annotationId: string): Promise<void> {
    const point = this.#draftPoint;
    this.#draftPoint = null;
    if (!point) return;
    try {
      await call({ type: "live.commentDesign", annotationId, ...point });
    } catch (e) {
      this.notes.show(`The comment is saved, but not which design it was made against: ${messageOf(e)}`);
    }
  }

  ensureAttached(): void {
    this.#view?.ensureAttached();
  }

  destroy(): void {
    this.#stopping.abort();
    this.#view?.destroy();
    this.#view = null;
  }

  /**
   * Under the comment tools: a way to show the page's design, and its controls while it's shown. Asks for the page's
   * designs in `projectId` (null: none) the first time for each address and product; the answer renders again.
   */
  parts(projectId: string | null): ComponentChild {
    void this.load(projectId, location.href);
    if (this.#designs.length === 0) return null;
    const shown = this.#shown;
    const chosen = this.#designs.find((d) => d.frame.id === this.#chosen) ?? (this.#designs[0] as PageDesign);
    return (
      <div className="design-bar">
        <div className="row">
          <span className="design-label">Design</span>
          {this.#designs.length > 1 ? (
            <select
              aria-label="Design to compare with"
              value={chosen.frame.id}
              onChange={(e) => {
                this.#chosen = e.currentTarget.value;
                if (shown) void this.#show(this.#chosen);
                else this.render();
              }}
            >
              {this.#designs.map((d) => (
                <option key={d.frame.id} value={d.frame.id}>
                  {d.frame.name} · {d.fileName}
                </option>
              ))}
            </select>
          ) : (
            <span className="design-name">{chosen.frame.name}</span>
          )}
          <button
            type="button"
            className={shown ? "primary" : ""}
            disabled={this.#loading}
            aria-pressed={shown !== null}
            onClick={() => (shown ? this.#close() : void this.#show(chosen.frame.id))}
          >
            {this.#loading ? "Loading…" : shown ? "Hide" : "Compare"}
          </button>
        </div>
        {shown && this.#controls(shown)}
      </div>
    );
  }

  #controls(shown: PageDesign): ComponentChild {
    const layout = this.#layout;
    const nudge = (dx: number, dy: number) => (e: MouseEvent) => {
      const step = e.shiftKey ? 10 : 1;
      this.#set({ offsetX: layout.offsetX + dx * step, offsetY: layout.offsetY + dy * step });
    };
    return (
      <>
        <div className="row design-modes">
          {MODES.map((m) => (
            <button
              key={m.mode}
              type="button"
              title={m.title}
              aria-pressed={layout.mode === m.mode}
              className={layout.mode === m.mode ? "on" : ""}
              onClick={() => this.#set({ mode: m.mode })}
            >
              {m.label}
            </button>
          ))}
        </div>
        {(layout.mode === "onion" || layout.mode === "swipe") && (
          <label className="row design-slider">
            <span>{layout.mode === "onion" ? "See-through" : "Line"}</span>
            <input
              type="range"
              min={0}
              max={100}
              value={Math.round((layout.mode === "onion" ? layout.opacity : layout.split) * 100)}
              onInput={(e) => {
                const value = Number(e.currentTarget.value) / 100;
                this.#set(layout.mode === "onion" ? { opacity: value } : { split: value });
              }}
            />
          </label>
        )}
        <div className="row design-align">
          <label>
            <input type="checkbox" checked={layout.fit} onChange={(e) => this.#set({ fit: e.currentTarget.checked })} />{" "}
            Fit width
          </label>
          <span className="design-nudge" title="Move the design (Shift: 10px at a time)">
            <button type="button" aria-label="Move left" onClick={nudge(-1, 0)}>
              ←
            </button>
            <button type="button" aria-label="Move up" onClick={nudge(0, -1)}>
              ↑
            </button>
            <button type="button" aria-label="Move down" onClick={nudge(0, 1)}>
              ↓
            </button>
            <button type="button" aria-label="Move right" onClick={nudge(1, 0)}>
              →
            </button>
          </span>
          {(layout.offsetX !== 0 || layout.offsetY !== 0) && (
            <button type="button" className="link" onClick={() => this.#set({ offsetX: 0, offsetY: 0 })}>
              {layout.offsetX}, {layout.offsetY} · Reset
            </button>
          )}
          <a className="design-open" href={shown.frame.figmaUrl} target="_blank" rel="noopener noreferrer">
            Open in Figma
          </a>
        </div>
        <p className="design-hint">
          {shown.frame.width}px wide frame. New comments note this design and the point in it.
        </p>
      </>
    );
  }

  #set(change: Partial<DesignLayout>): void {
    this.#layout = { ...this.#layout, ...change };
    if (this.#view) this.#view.layout = this.#layout;
    this.render();
  }

  async #show(frameId: string): Promise<void> {
    const design = this.#designs.find((d) => d.frame.id === frameId);
    if (!design) return;
    this.#loading = true;
    this.render();
    try {
      const image = await call<{ base64: string; type: string }>({ type: "live.designImage", frameId });
      const bitmap = await createImageBitmap(new Blob([base64ToBytes(image.base64)], { type: image.type }));
      this.#view?.destroy();
      // A frame as wide as the window is shown at its own size; otherwise it's fitted, so it lines up at a glance.
      const fit = Math.abs(design.frame.width - document.documentElement.clientWidth) > 1;
      this.#layout = { ...this.#layout, fit, offsetX: 0, offsetY: 0 };
      this.#view = new DesignView(bitmap, design.frame.width, this.#layout);
      bitmap.close();
      this.#shown = design;
    } catch (e) {
      this.notes.show(`Couldn't show the design: ${messageOf(e)}`);
    } finally {
      this.#loading = false;
      this.render();
    }
  }

  #close(): void {
    this.#view?.destroy();
    this.#view = null;
    this.#shown = null;
    this.#lastPress = null;
    this.render();
  }
}

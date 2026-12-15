import type { ComponentChild } from "preact";
import type { LiveInit } from "../lib/live";
import { type Assistant, assistantOf } from "./assistant";
import { threadContext, threadLabel } from "./claude-context";
import type { PageAnnotation, PanelContext } from "./context";
import { ClaudeView } from "./views/claude";

/**
 * The session's side of the Claude tab: whether it's offered, the view, and "Ask Claude" on comments, which opens the
 * tab with the comment's thread attached.
 */
export class ClaudeTab {
  readonly #init: LiveInit;
  readonly #ctx: PanelContext;
  readonly #view: ClaudeView;

  constructor(init: LiveInit, ctx: PanelContext) {
    this.#init = init;
    this.#ctx = ctx;
    this.#view = new ClaudeView({ ctx, enabled: () => this.#enabled, assistant: () => this.assistant });
  }

  /** The helper is on (popup → Settings) and answered last time. */
  get #enabled(): boolean {
    return this.#init.claudeImprove === true;
  }

  /** The model picked (popup → Settings), which names the tab. */
  get assistant(): Assistant {
    return assistantOf(this.#init);
  }

  /** The tab is offered: the helper is on, or this browser can set it up and the offer wasn't hidden. */
  get offered(): boolean {
    return this.#enabled || this.#init.claudeImproveHint === true;
  }

  parts(): ComponentChild {
    return this.#view.parts();
  }

  /** "Ask Claude" on a comment; undefined when Claude isn't offered, so the button isn't shown. */
  askFor(a: PageAnnotation): (() => void) | undefined {
    if (!this.offered) return undefined;
    return () => {
      const number = this.#ctx.labelOf(a.id);
      this.#ctx.openView("claude");
      if (this.#enabled) void this.#view.attach(a.id, threadLabel(a, number), threadContext(a, number));
    };
  }
}

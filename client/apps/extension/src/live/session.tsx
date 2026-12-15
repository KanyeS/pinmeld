/** @jsxImportSource preact */
import {
  type Anchor,
  type AnchorQuality,
  type Draft,
  Overlay,
  type OverlayMessage,
  shadowTokens,
  type Tool,
} from "@pinmeld/overlay";
import themeTokens from "@pinmeld/ui/tokens.css?inline";
import { type ComponentChild, render } from "preact";
import type { LiveAnnotation, LiveInit, LivePage, LiveProject, PullRequestPage } from "../lib/live";
import type { RecorderState } from "../lib/recorder-protocol";
import { withAccent } from "./accent-css";
import { call, messageOf, remember } from "./call";
import { Captures } from "./captures";
import { Carry, scopeFor } from "./carry";
import { ClaudeTab } from "./claude-tab";
import { commentActions } from "./comment-actions";
import { overlayAnnotation, type PageAnnotation, type PanelContext, type View } from "./context";
import { Designs } from "./designs";
import { FeaturePick, startingProduct } from "./feature-pick";
import { FlashNote } from "./flash-note";
import type { Scope } from "./format";
import { HoverBubbles } from "./hover-bubbles";
import { Improver } from "./improve";
import { COLORS } from "./labels";
import { NextFrame } from "./next-frame";
import { panelHost } from "./page-io";
import { watchPage } from "./page-watch";
import { PanelMover } from "./panel-mover";
import { SettleTimer } from "./settle-timer";
import { ShareFlow } from "./share";
import { SiteProduct } from "./site-product";
import { type SettingChanges, type StoredSettings, watchSettings } from "./stored-settings";
import panelCss from "./styles/panel.css?inline";
import { draftBody, EMPTY_DRAFT, type TextDraft } from "./suggestions";
import { ActivityView } from "./views/activity";
import { cornerPin, header, launcher, sizeBar } from "./views/chrome";
import { bubbleContent, type CommentActions, listEntry } from "./views/comment";
import { CommentParts } from "./views/comment-parts";
import { cannotComment, composer, draftBox, draftInput, scopeChooser } from "./views/composer";
import { CommentsSection } from "./views/filter";
import { InboxView } from "./views/inbox";
import { pullRequestBox } from "./views/pull-request";
import { SizeMatcher } from "./window-size";

/** The panel's and bubbles' styles: the theme's tokens scoped to the shadow root, then the panel's own CSS. */
export const PANEL_STYLES = `${shadowTokens(themeTokens)}\n${panelCss}`;

const REANCHOR_DELAY_MS = 400;
const REANCHOR_MAX_WAIT_MS = 1500;
const REFRESH_EVERY_MS = 60_000;
const WATCH_ADDRESS_MS = 1000;

/**
 * Live mode on a real page.
 * <ul>
 * <li>Draws the comments for this page from all of the user's projects with the shared overlay, re-anchored to the page's current DOM.</li>
 * <li>Adds a small panel, in a closed shadow root, for the tools and the comment list.</li>
 * <li>All API calls go through the background worker, which checks them against this page's origin; the page never sees a token.</li>
 * </ul>
 * Everything shown is rendered as text by Preact, never parsed as HTML. This class keeps the state and decides what's
 * shown; the panel's pieces come from the modules in views/, and bubbles, dragging and bug context have modules of their own.
 */
export class LiveSession {
  readonly #init: LiveInit;
  /** On a pull request's page: the comments linked to it. */
  #pullRequest: PullRequestPage | null;
  readonly #host: HTMLElement;
  readonly #shadow: ShadowRoot;
  readonly #root: HTMLDivElement;
  readonly #overlay: Overlay;
  readonly #bubbles: HoverBubbles;
  readonly #mover: PanelMover;
  readonly #ctx: PanelContext;
  readonly #parts: CommentParts;
  readonly #activity: ActivityView;
  readonly #inbox: InboxView;
  readonly #claude: ClaudeTab; // the chat tab: with the model picked in Settings, the same on every page

  readonly #projects: Map<string, LiveProject>;
  /** Where new comments go: a project the user can comment in, or null if they can only view. */
  #target: LiveProject | null;
  #annotations: PageAnnotation[] = [];
  #quality: Record<string, AnchorQuality> = {};

  // Making a comment
  #draft: Draft | null = null;
  #draftText: TextDraft = EMPTY_DRAFT;
  /** Counts drafts, so each new one gets a fresh (and focused) comment box. */
  #draftNumber = 0;
  #editing: { id: string; draft: TextDraft } | null = null;
  /** The Improve button in comment boxes: the local Claude helper rewrites what's written (see improve.ts). */
  readonly #improver = new Improver({
    enabled: () => this.#init.claudeImprove === true,
    assistant: () => this.#claude.assistant,
    offerSetUp: () => this.#init.claudeImproveHint === true,
    render: () => this.#render(),
    draft: () =>
      this.#draft && { draft: this.#draft, text: this.#draftText, url: this.#carry.url, number: this.#draftNumber },
    setDraftText: (text) => this.#setDraftText(text),
    editing: () => this.#editing,
    setEditing: (editing) => this.#setEditing(editing),
  });
  #tool: Tool = "select";
  #color: string = COLORS[0];
  #scope: Scope = { query: false, hash: false };
  /** Attach a screenshot and page details to new comments (remembered; on unless turned off). */
  readonly #nextFrame = new NextFrame((bubbles) => {
    this.#mover.place();
    if (bubbles) this.#bubbles.render();
  });
  /** The tab is being recorded: the comment tool is paused (see recordingTab). */
  #recordingTab = false;
  /** The screenshot, page details, full page and recording sent with a new comment. */
  readonly #captures = new Captures(
    () => this.#init.features.bugContext,
    () => this.#render(),
    (note) => this.#note.show(note),
    () => this.#carry.start(),
  );
  /** The comment being written, kept with the tab's recording so it can be picked up on the next page. */
  readonly #carry = new Carry(() => this.#draft && this.#target && { draft: this.#draft, ...this.#writing() });

  // What's shown
  #open = false;
  #view: View = "comments";
  #selected: string | null = null;
  /** The comments section: open or not, resolved comments listed or not, and the "Showing" menu's narrowing. */
  readonly #list = new CommentsSection(
    () => this.#render(),
    () => {
      this.#syncOverlay();
      this.#render();
    },
  );
  /** The product whose comments are shown ("Showing"), or all; remembered per site. */
  readonly #site: SiteProduct;
  #marksVisible = true;
  /** Every comment's bubble open, not just on hover (the user's choice, remembered). */
  #bubblesOpen = false;
  #busy = false;
  #error = "";
  /** A short message under the header (sharing results, how to move the panel). */
  readonly #note = new FlashNote(() => this.#render());
  readonly #features = new FeaturePick(() => this.#render());
  readonly #designs = new Designs(() => this.#render(), this.#note); // the page's Figma designs
  /** The last "Share this page" link, shown until closed. */
  readonly #share = new ShareFlow(
    () => this.#render(),
    (text) => this.#note.show(text),
  );
  /** This window resized to a commenter's size; "Back to my size" puts it back. */
  readonly #size = new SizeMatcher(
    (text) => this.#note.show(text),
    () => this.#render(),
  );

  // Following the page
  #href = location.href;
  /** Aborted by stop(): ends the timers and listeners that follow the page. */
  readonly #stopping = new AbortController();
  /** Re-anchors the marks once the page's content stops changing. */
  readonly #reanchor = new SettleTimer(
    () => !this.#stopping.signal.aborted && this.#annotations.length > 0 && this.#overlay.reanchor(),
    REANCHOR_DELAY_MS,
    REANCHOR_MAX_WAIT_MS,
  );

  constructor(init: LiveInit) {
    this.#init = init;
    this.#pullRequest = init.pullRequest;
    this.#projects = new Map(init.projects.map((p) => [p.id, p]));
    this.#site = new SiteProduct((init.siteProjectIds ?? []).filter((id) => this.#projects.has(id)));
    this.#target = startingProduct(init, (id) => this.#site.shows(id));
    this.#setPages(init.pages);

    [this.#host, this.#shadow, this.#root] = panelHost(withAccent(PANEL_STYLES, init.accent));

    this.#ctx = this.#panelContext();
    this.#mover = new PanelMover(
      this.#host,
      (text) => this.#note.show(text),
      () => this.#render(),
    );
    this.#parts = new CommentParts(this.#ctx, {
      canCommentIn: (projectId) => this.#canCommentIn(projectId),
      organizationOf: (projectId) => this.#organizationOf(projectId),
      lightboxParent: this.#shadow,
      matchSize: (id, width, height, zoom) =>
        void this.#size.match(
          { width, height },
          zoom,
          () => this.#overlay.handle({ type: "select", id, scroll: true }),
          REANCHOR_MAX_WAIT_MS,
        ),
    });
    this.#bubbles = new HoverBubbles(withAccent(PANEL_STYLES, init.accent), {
      visible: () => this.#visible(),
      marksVisible: () => this.#marksVisible,
      allOpen: () => this.#bubblesOpen,
      hoverOpens: () => this.#tool === "select",
      keepOpen: (id) => this.#parts.hasReplyDraft("bubble", id),
      content: (a, pinned, togglePin) =>
        bubbleContent(this.#ctx, this.#parts, a, {
          pinned,
          canComment: this.#canCommentIn(a.projectId),
          onTogglePin: togglePin,
          onShowInList: () => this.focusComment(a.id),
          actions: this.#actionsFor(a),
          askClaude: this.#claude.askFor(a),
        }),
    });
    this.#overlay = new Overlay(document, (m) => this.#onOverlay(m), {
      ignoreEventsFrom: [this.#host, this.#bubbles.host],
    });
    this.#activity = new ActivityView(this.#ctx);
    this.#inbox = new InboxView(this.#ctx);
    this.#claude = new ClaudeTab(init, this.#ctx);

    document.documentElement.append(this.#host);
    watchSettings(
      (stored) => this.#restoreSettings(stored),
      (changes) => this.#followSettings(changes),
    );
    this.#mover.followWindowSize();
  }

  /** What the views in views/ may see and do. */
  #panelContext(): PanelContext {
    const session = this;
    return {
      init: this.#init,
      get busy() {
        return session.#busy;
      },
      render: () => this.#render(),
      mutate: (action) => void this.#mutate(action),
      flashNote: (text) => this.#note.show(text),
      showError: (message) => {
        this.#error = message;
        this.#render();
      },
      isOnThisPage: (id) => this.#annotations.some((a) => a.id === id),
      showOnPage: (id) => this.#showOnPage(id),
      annotation: (id) => this.#annotations.find((a) => a.id === id) ?? null,
      labelOf: (id) => this.#labelOf(id),
      openView: (view) => this.open(view),
    };
  }

  /* ------------------------------------------------------------------ public */

  /** A recording is ready: attach it, or (made away from the comment's page) go back there, where it's picked up. */
  recordingReady(id: string, seconds: number): void {
    if (this.#carry.from) this.#carry.goBack();
    else if (this.#captures.recordingReady(id, seconds, this.#draft !== null)) {
      this.#open = true;
      this.#render();
    }
  }

  /** The tab's recording, picked up on this page: its bar, and the comment it's for (maybe from another page). */
  resumeRecording(state: RecorderState): void {
    const kept = state.draft;
    if (kept && (!this.#draft || this.#carry.active)) {
      ({
        draft: this.#draft,
        text: this.#draftText,
        color: this.#color,
        scope: this.#scope,
      } = this.#carry.pickUp(kept));
      this.#draftNumber++;
      this.#target = this.#projects.get(kept.projectId) ?? this.#target;
    }
    this.#carry.active = true;
    this.#captures.resume(state);
    this.recordingTab(state.phase === "recording");
    this.#open = state.phase !== "recording";
    this.#render();
  }

  /** Back to a page whose comment was since saved or cancelled on another page of the tab: it's gone here too. */
  recorderGone(): void {
    if (!this.#carry.active) return;
    this.#carry.drop();
    this.#captures.forget();
    this.#draft = null;
    this.#draftText = EMPTY_DRAFT;
    this.#overlay.handle({ type: "clearDraft" });
    this.recordingTab(false);
    this.#render();
  }

  /** Opens the panel on one comment, e.g. from "Open on the page" in the web viewer. */
  focusComment(id: string): void {
    this.#open = true;
    this.#view = "comments";
    const annotation = this.#annotations.find((a) => a.id === id);
    if (!annotation) {
      this.#error = "That comment isn't on this version of the page, or was deleted.";
      this.#render();
      return;
    }
    this.#reveal(annotation);
    this.#selected = id;
    this.#list.open = true;
    this.#syncOverlay();
    this.#overlay.handle({ type: "select", id, scroll: true });
    this.#render();
    this.#scrollToEntry(id);
  }

  /** Expands the panel, e.g. when the user picks "Comment on this page" in the toolbar. */
  open(view: View = "comments"): void {
    this.#open = true;
    this.#setView(view);
  }

  async start(open: boolean, view: View = "comments"): Promise<void> {
    this.#open = open;
    if (open && view === "activity") this.#setView(view);
    this.#syncOverlay();
    this.#render();

    watchPage(
      this.#stopping.signal,
      {
        tick: () => this.#followAddress(),
        refresh: () => {
          if (document.visibilityState === "visible" && !this.#draft && !this.#editing) void this.#load();
        },
        mutated: () => this.#reanchor.poke(), // find the annotated elements again, but not on every mutation
        escape: () => {
          if (this.#draft) this.#cancelDraft();
        },
      },
      { tickMs: WATCH_ADDRESS_MS, refreshMs: REFRESH_EVERY_MS },
    );
  }

  /** Pinmeld was paused: takes the panel, marks and bubbles off the page, and stops following it. */
  stop(): void {
    if (this.#stopping.signal.aborted) return;
    this.#stopping.abort();
    this.#overlay.destroy();
    this.#bubbles.destroy();
    this.#designs.destroy();
    this.#mover.showDocked(false);
    this.#host.remove();
  }

  /* ------------------------------------------------------------------ settings */

  #restoreSettings(stored: StoredSettings): void {
    this.#inbox.unread = typeof stored.unreadCount === "number" ? stored.unreadCount : 0;
    this.#bubblesOpen = stored.bubblesOpen === true;
    this.#list.restore(stored.productMenu);
    this.#captures.restore(stored);
    this.#mover.restore(stored);
    this.#render();
  }

  /** Another tab moved or pinned the panel, or the unread count changed: follow. */
  #followSettings(changes: SettingChanges): void {
    if (changes.unreadCount) {
      this.#inbox.unread = typeof changes.unreadCount.newValue === "number" ? changes.unreadCount.newValue : 0;
      if (this.#view === "inbox" && this.#inbox.idle) void this.#inbox.load();
      else this.#render();
    }
    if (this.#mover.follow(changes)) this.#render();
  }

  #setBubblesOpen(open: boolean): void {
    this.#bubblesOpen = open;
    remember({ bubblesOpen: open });
    this.#render();
  }

  /* ------------------------------------------------------------------ data */

  /** Keeps the panel and bubbles attached, and reloads when a single-page app moves to another address. */
  #followAddress(): void {
    if (this.#overlay.ensureAttached() || !this.#host.isConnected) document.documentElement.append(this.#host);
    this.#bubbles.ensureAttached();
    this.#designs.ensureAttached();
    if (location.href === this.#href) return;
    if (!this.#carry.moved(this.#href, this.#target?.id ?? "", this.#draft !== null)) {
      this.#draft = null;
      this.#scope = { query: false, hash: false };
    }
    this.#href = location.href;
    void this.#load();
  }

  async #load(): Promise<void> {
    try {
      const [pages, pullRequest] = await Promise.all([
        call<LivePage[]>({ type: "live.list", url: location.href }),
        call<PullRequestPage | null>({ type: "live.pullRequest", url: location.href }).catch(() => this.#pullRequest),
      ]);
      this.#setPages(pages);
      this.#pullRequest = pullRequest;
      this.#error = "";
    } catch (e) {
      this.#error = messageOf(e);
    }
    this.#syncOverlay();
    this.#render();
  }

  async #mutate(action: () => Promise<unknown>): Promise<void> {
    this.#busy = true;
    this.#render();
    try {
      await action();
      this.#error = "";
    } catch (e) {
      this.#error = messageOf(e);
    }
    this.#busy = false;
    await this.#load();
  }

  #setPages(pages: LivePage[]): void {
    this.#annotations = pages
      .flatMap((page) => page.annotations.map((a) => ({ ...a, projectId: page.projectId })))
      .sort((a, b) => a.createdAt.localeCompare(b.createdAt));
  }

  #canCommentIn(projectId: string): boolean {
    return this.#projects.get(projectId)?.canComment ?? false;
  }

  #organizationOf(projectId: string): string | null {
    return this.#projects.get(projectId)?.organizationId ?? null;
  }

  /** A comment's number on the page (its badge), by when it was made, among the comments of the products shown. */
  #labelOf(id: string): number {
    return this.#site.shown(this.#annotations).findIndex((a) => a.id === id) + 1;
  }

  #visible(): PageAnnotation[] {
    return this.#site.shown(this.#annotations).filter((a) => this.#list.showResolved || a.status === "Open");
  }

  /** Shows some products' comments (empty, or every product: all). New comments move to a shown product if they can. */
  #setFilter(projectIds: string[], remember = true): void {
    this.#site.set(projectIds.length === this.#projects.size ? [] : projectIds, remember);
    if (this.#target && !this.#site.shows(this.#target.id)) {
      this.#target = [...this.#projects.values()].find((p) => p.canComment && this.#site.shows(p.id)) ?? this.#target;
    }
    if (this.#selected && !this.#visible().some((a) => a.id === this.#selected)) this.#selected = null;
    this.#syncOverlay();
    this.#render();
  }

  #syncOverlay(): void {
    const annotations = this.#visible().map((a) => overlayAnnotation(a, this.#labelOf(a.id)));
    this.#overlay.handle({ type: "setAnnotations", annotations });
    this.#overlay.handle({ type: "select", id: this.#selected, scroll: false });
  }

  /** Changes to one comment, for the views' buttons. */
  #actionsFor(a: PageAnnotation): CommentActions {
    return commentActions(a, {
      mutate: (action) => void this.#mutate(action),
      setEditing: (editing) => {
        this.#improver.reset();
        this.#setEditing(editing);
      },
    });
  }

  /* ------------------------------------------------------------------ overlay events */

  #onOverlay(message: OverlayMessage): void {
    switch (message.type) {
      case "draft":
        this.#draft = message.draft;
        this.#designs.noteDraft();
        this.#draftText = EMPTY_DRAFT;
        this.#draftNumber++;
        this.#open = true;
        this.#render(); // a new comment box, focused
        break;
      case "selected":
        this.#selected = message.id;
        if (message.id) this.#list.open = true;
        this.#open = true;
        this.#render();
        this.#scrollToEntry(message.id ?? "");
        break;
      case "anchors":
        this.#quality = message.quality;
        this.#render();
        break;
      case "marks":
        this.#bubbles.setPositions(message.positions);
        break;
      case "hover":
        this.#bubbles.hover(message.id);
        break;
      case "ready":
        break;
    }
  }

  #scrollToEntry(id: string): void {
    this.#root.querySelector(`[data-id="${CSS.escape(id)}"]`)?.scrollIntoView({ block: "nearest" });
  }

  /* ------------------------------------------------------------------ making comments */

  #setTool(tool: Tool): void {
    this.#tool = tool;
    // While recording, clicks belong to the page: the tool takes effect when it stops.
    if (!this.#recordingTab) this.#overlay.handle({ type: "setTool", tool, color: this.#color });
    this.#render();
  }

  /** The tab is being recorded, or not: while it is, the tool steps aside so clicks don't move the draft. */
  recordingTab(on: boolean): void {
    if (on === this.#recordingTab) return;
    this.#recordingTab = on;
    this.#overlay.handle({ type: "setTool", tool: on ? "select" : this.#tool, color: this.#color });
    // Recording from the bar on the page, the panel gets out of the way until it stops.
    if (this.#captures.recorderOnPage) {
      this.#open = !on;
      this.#render();
    }
  }

  #writing() {
    return { text: this.#draftText, color: this.#color, scope: this.#scope, projectId: this.#target?.id ?? "" };
  }

  #cancelDraft(): void {
    this.#improver.reset();
    this.#captures.closeRecorder();
    this.#captures.discardRecording();
    this.#carry.clear();
    this.#draft = null;
    this.#draftText = EMPTY_DRAFT;
    this.#overlay.handle({ type: "clearDraft" });
    this.#render();
  }

  async #saveDraft(): Promise<void> {
    const draft = this.#draft;
    const body = draftBody(this.#draftText);
    const target = this.#target;
    if (!draft || !target || this.#busy) return;
    await this.#mutate(async () => {
      const from = this.#carry.from;
      const created = await call<LiveAnnotation>({
        type: "live.create",
        projectId: from?.projectId ?? target.id,
        url: this.#carry.url,
        ...scopeFor(this.#carry.url, this.#scope),
        kind: draft.kind,
        body,
        color: this.#color,
        anchor: draft.anchor,
        geometry: draft.geometry,
        viewportWidth: draft.viewportWidth,
        ...this.#features.request(this.#draftNumber, from?.projectId ?? target.id),
      });
      const note = await this.#captures.attach(created.id, draft, [this.#host, this.#bubbles.host], !from);
      if (!from) await this.#designs.attach(created.id);
      this.#carry.clear();
      await this.#load(); // the new comment, with what attached, even if something didn't
      if (note) this.#note.show(note);
      this.#draft = null;
      this.#draftText = EMPTY_DRAFT;
      this.#improver.reset();
      this.#selected = created.id;
      this.#list.open = true;
      this.#overlay.handle({ type: "clearDraft" });
      this.#setTool("select");
    });
  }

  /* ------------------------------------------------------------------ views */

  #setView(view: View): void {
    this.#view = view;
    if (view === "inbox") void this.#inbox.load();
    if (view === "activity") this.#activity.open();
    this.#render();
  }

  /** Lists a comment being opened: shows resolved ones, or all products (not the site's choice) for another's. */
  #reveal(a: PageAnnotation | undefined): void {
    if (a?.status === "Resolved") this.#list.showResolved = true;
    if (a && !this.#site.shows(a.projectId)) this.#site.set([], false);
  }

  /** Selects a comment on this page and switches to the comments list. */
  #showOnPage(id: string): void {
    this.#reveal(this.#annotations.find((a) => a.id === id));
    this.#syncOverlay();
    this.#selected = id;
    this.#list.open = true;
    this.#overlay.handle({ type: "select", id, scroll: true });
    this.#setView("comments");
  }

  /* ------------------------------------------------------------------ rendering */

  /** Draws the panel (Preact keeps typed text and focus); places it and, unless only it changed, the bubbles next frame. */
  #render(bubbles = true): void {
    render(this.#draw(), this.#root);
    if (this.#mover.showDocked(this.#open && this.#mover.docked)) this.#reanchor.poke();
    this.#nextFrame.request(bubbles);
  }

  #draw(): ComponentChild {
    if (!this.#open) {
      return launcher({
        openCount:
          this.#site.shown(this.#annotations).filter((a) => a.status === "Open").length +
          (this.#pullRequest?.comments.filter((c) => c.status === "Open").length ?? 0),
        unread: this.#inbox.unread,
        pinned: this.#mover.pinned,
        onOpen: () => {
          if (this.#mover.justDragged) return;
          this.#open = true;
          this.#render();
        },
        onDragStart: (e) => this.#mover.startDrag(e),
      });
    }
    const { docked } = this.#mover;
    return (
      <>
        <div className={`panel${docked ? " docked" : ""}${this.#view === "claude" ? " chat" : ""}`}>
          {this.#panelTop()}
          {this.#viewContent()}
        </div>
        {!docked && cornerPin(this.#mover.pinned, () => this.#mover.setPinned(!this.#mover.pinned))}
        <div className="dock-preview" aria-hidden="true" />
      </>
    );
  }

  /** The header and any notices under it. */
  #panelTop(): ComponentChild[] {
    return [
      header({
        view: this.#view,
        claudeTab: this.#claude.offered ? this.#claude.assistant.name : null,
        ...this.#mover.headerControls(),
        busy: this.#busy,
        unread: this.#inbox.unread,
        shareProject: this.#init.features.sharing && this.#target ? this.#target.name : null,
        bubblesOpen: this.#bubblesOpen,
        marksVisible: this.#marksVisible,
        onView: (view) => this.#setView(view),
        onShare: () => this.#share.ask(),
        onBubblesOpen: (open) => this.#setBubblesOpen(open),
        onMarksVisible: (visible) => {
          this.#marksVisible = visible;
          this.#overlay.setVisible(visible);
          this.#render();
        },
        onMinimise: () => {
          this.#open = false;
          this.#render();
        },
      }),
      this.#size.matched && sizeBar(this.#size.matched, () => void this.#size.restore()),
      this.#share.parts(this.#target, this.#busy),
      this.#note.text && <p className="hint">{this.#note.text}</p>,
    ];
  }

  #viewContent(): ComponentChild {
    if (this.#view === "inbox") return this.#inbox.parts();
    if (this.#view === "activity") return this.#activity.parts();
    if (this.#view === "claude") return this.#claude.parts();
    return this.#commentsView();
  }

  /** The Comments tab: tools for a new comment, the draft being written, and the page's comments. */
  #commentsView(): ComponentChild[] {
    return [
      this.#target ? this.#toolbar(this.#target) : cannotComment(this.#init.projects.length > 0),
      this.#designs.parts(this.#init.features.figma ? (this.#target?.id ?? null) : null),
      this.#draft && this.#carry.from && <p className="hint">On {this.#carry.from.url}: it's saved there.</p>,
      this.#draft && this.#draftBox(),
      this.#error && <p className="error">{this.#error}</p>,
      this.#pullRequest && pullRequestBox(this.#pullRequest, this.#init.serverUrl),
      this.#commentList(),
    ];
  }

  #toolbar(target: LiveProject): ComponentChild {
    return composer(this.#init.features.demo, location.href, {
      commentable: this.#init.projects.filter((p) => p.canComment),
      target,
      tool: this.#tool,
      color: this.#color,
      drafting: this.#draft !== null,
      offerVault: !this.#init.features.demo?.limited && !this.#init.projects.some((p) => p.inVault && p.canComment),
      onTarget: (projectId) => this.#setTarget(projectId),
      onVault: () =>
        void this.#mutate(async () => {
          const product = await call<LiveProject>({ type: "live.vault" });
          if (!this.#projects.has(product.id)) this.#init.projects.push(product);
          this.#projects.set(product.id, product);
          this.#setTarget(product.id);
        }),
      onTool: (tool) => this.#setTool(tool),
      onColor: (color) => {
        this.#color = color;
        this.#setTool(this.#tool);
      },
    });
  }

  /** New comments go to this product; it's added to the products shown, so what's written there stays in view. */
  #setTarget(projectId: string): void {
    this.#target = this.#projects.get(projectId) ?? this.#target;
    if (!this.#site.shows(projectId)) this.#setFilter([...this.#site.ids, projectId]);
    else this.#render();
  }

  #setEditing(editing: { id: string; draft: TextDraft } | null): void {
    this.#editing = editing;
    this.#render();
  }

  #setDraftText(draft: TextDraft): void {
    this.#draftText = draft;
    this.#carry.keepSoon();
    this.#render(false);
  }

  #draftBox(): ComponentChild {
    const input = draftInput({
      number: this.#draftNumber,
      draft: this.#draftText,
      onChange: (draft) => this.#setDraftText(draft),
      organizationId: () => this.#target?.organizationId ?? null,
      docsOn: this.#init.features.docs,
      onSave: () => void this.#saveDraft(),
      onCancel: () => this.#cancelDraft(),
    });
    return draftBox({
      input,
      scope: scopeChooser(this.#carry.url, scopeFor(this.#carry.url, this.#scope), (scope) => {
        this.#scope = scope;
        this.#render();
      }),
      feature: this.#target && this.#features.view(this.#draftNumber, this.#target.id),
      busy: this.#busy,
      issueTitleHint: this.#init.features.issueTrackers,
      improve: this.#improver.forDraft(),
      improveHint: this.#improver.setUpHint(),
      ...this.#captures.options(),
      onSave: () => void this.#saveDraft(),
      onCancel: () => this.#cancelDraft(),
    });
  }

  #commentList(): ComponentChild {
    return this.#list.view({
      all: this.#annotations,
      shown: this.#site.shown(this.#annotations),
      visible: this.#visible(),
      projects: [...this.#projects.values()],
      selected: this.#site.ids,
      onFilter: (projectIds) => this.#setFilter(projectIds),
      entry: (a) => this.#listEntry(a),
    });
  }

  #listEntry(a: PageAnnotation): ComponentChild {
    const multiProject = new Set(this.#site.shown(this.#annotations).map((x) => x.projectId)).size > 1;
    const editing = this.#editing?.id === a.id ? this.#editing : null;
    return listEntry(this.#ctx, this.#parts, a, {
      label: this.#labelOf(a.id),
      selected: a.id === this.#selected,
      orphaned: this.#quality[a.id] === "orphaned",
      projectName: multiProject ? (this.#projects.get(a.projectId)?.name ?? "") : null,
      showAddress: location.search.length > 1 || location.hash.length > 1,
      canComment: this.#canCommentIn(a.projectId),
      editing: editing && {
        draft: editing.draft,
        onChange: (draft) => this.#setEditing({ id: a.id, draft }),
        organizationId: () => this.#organizationOf(a.projectId),
        improve: this.#improver.forEdit(a.id, a.anchor as Anchor),
      },
      askClaude: this.#claude.askFor(a),
      onSelect: () => {
        this.#selected = a.id;
        this.#overlay.handle({ type: "select", id: a.id, scroll: true });
        this.#render();
      },
      actions: this.#actionsFor(a),
    });
  }
}

import { textEdit } from "@pinmeld/docs/docMarkdown";
import { enhance } from "@pinmeld/docs/enhance";
import { escapeHtml, renderMarkdown } from "@pinmeld/docs/reading";
import { dropParked, parkVideos, startVideos } from "@pinmeld/docs/videos";
import { type ChangeEvent, type MouseEvent, type RefObject, useEffect, useLayoutEffect, useRef, useState } from "react";
import type { DocSession } from "@/docs/collab";
import { commentCard, loadComment } from "@/docs/doc-view/comments";
import { showDocEmbeds } from "@/docs/doc-view/docEmbeds";
import { setTaskChecked } from "@/docs/doc-view/docViewText";
import { fillFeedEmbed, loadFeed } from "@/docs/doc-view/feedEmbeds";
import { fillFigmaEmbed, loadFigmaFrame } from "@/docs/doc-view/figmaEmbeds";
import { coordsInReading, textPosAtPoint } from "@/docs/doc-view/readingPositions";
import { fillTaskLink, loadTask, openTask } from "@/docs/doc-view/taskLinks";
import { type LinkTarget, linkTarget, spaceOf } from "@/docs/links";
import { type DocTree, docPath } from "@/lib/docsApi";
import { navigate } from "@/lib/router";
import { logicSources, onLogicData } from "./logicSources";

/** How long typing (by anyone) must pause before the reading view is redrawn. */
const RERENDER_DELAY_MS = 250;

/** Pointer positions are sent to others at most this often (as in the editor). */
const POINTER_EVERY_MS = 50;

export interface DocReadingProps {
  orgId: string;
  session: DocSession;
  tree: DocTree;
  canEdit: boolean;
  onTag: (tag: string) => void;
  openLink: (target: string | null, resolved: LinkTarget | null, newTab: boolean) => Promise<void>;
  person: (id: string) => { displayName: string; fullName: string } | undefined;
  /** Makes a board of a flowchart in the doc; without it, diagrams don't offer to. */
  diagramToBoard?: ((source: string) => Promise<void>) | undefined;
  /** Set to the rendered doc, for placing others' pointers and selections over it. */
  rootRef?: RefObject<HTMLDivElement | null>;
  /** Where this person's pointer is in the text, for others to see; null when it leaves. Off without it. */
  onPointer?: ((pointer: { pos: number; dx: number; dy: number } | null) => void) | undefined;
}

/**
 * Re-renders the doc's Markdown as it changes, a moment after typing stops. Videos being watched in `ref` are moved aside
 * first, and put back once the new text is in, so someone else's edit doesn't stop them.
 */
function useRenderedHtml(
  { orgId, session, tree, canEdit, person }: DocReadingProps,
  ref: RefObject<HTMLDivElement | null>,
): string {
  const [html, setHtml] = useState("");
  const shown = useRef("");
  // biome-ignore lint/correctness/useExhaustiveDependencies: `person` reads a ref, so it never needs a re-render
  useEffect(() => {
    let timer = 0;
    const sources = logicSources(orgId, tree, session.docId);
    const render = () => {
      const next = renderMarkdown(session.text.toString(), {
        sources,
        doc: (link) => {
          const doc = linkTarget(tree, orgId, link, spaceOf(tree, session.docId));
          if (!doc) return null;
          // Boards are drawn from this organisation's; another's (from a vault) is a link to it.
          const board = doc.kind === "board" && doc.orgId === orgId ? doc.id : undefined;
          return {
            href: docPath(doc.orgId, doc.id),
            board,
            embed: doc.kind === "doc" ? doc.id : undefined,
            elsewhere: doc.elsewhere,
          };
        },
        person,
        tickable: canEdit,
        sourceLines: true,
      });
      if (next === shown.current) return;
      shown.current = next;
      if (ref.current) parkVideos(ref.current);
      setHtml(next);
    };
    render();
    const update = () => {
      clearTimeout(timer);
      timer = window.setTimeout(render, RERENDER_DELAY_MS);
    };
    session.text.observe(update);
    // Data the doc's {{ }} and {% for %} asked for has come: draw it again.
    const stopData = onLogicData(update);
    return () => {
      clearTimeout(timer);
      session.text.unobserve(update);
      stopData();
    };
  }, [session, tree, orgId, canEdit]);
  // biome-ignore lint/correctness/useExhaustiveDependencies: runs after each render of the HTML, before it's painted
  useLayoutEffect(() => {
    if (ref.current) startVideos(ref.current);
  }, [html]);
  useLayoutEffect(() => {
    const root = ref.current;
    return () => {
      if (root) dropParked(root);
    };
  }, [ref]);
  return html;
}

/** Which diagram a link points at (?diagram=2: the doc's second), if any. */
export function diagramInUrl(): number | null {
  const n = Number(new URLSearchParams(window.location.search).get("diagram"));
  return Number.isInteger(n) && n > 0 ? n : null;
}

/** The reading view: rendered Markdown with links, tags, ticked tasks, comment cards, maths and diagrams. */
export function DocReading(props: DocReadingProps) {
  const { orgId, session, canEdit, onTag, openLink } = props;
  const ownRef = useRef<HTMLDivElement>(null);
  const ref = props.rootRef ?? ownRef;
  const html = useRenderedHtml(props, ref);
  const pointer = useReadingPointer(session, ref, props.onPointer);
  // Read when diagrams are drawn, so a new callback doesn't need the doc redrawn.
  const diagramToBoard = useRef(props.diagramToBoard);
  diagramToBoard.current = props.diagramToBoard;
  // The diagram a link points at, until it's been scrolled to.
  const linkedDiagram = useRef(diagramInUrl());

  // biome-ignore lint/correctness/useExhaustiveDependencies: runs after each render of the HTML
  useEffect(() => {
    const root = ref.current;
    if (!root) return;
    // Comment embeds: fill in each one's card.
    for (const el of root.querySelectorAll<HTMLElement>("[data-comment-id]")) {
      const id = el.dataset.commentId ?? "";
      void loadComment(id).then((c) => el.replaceChildren(commentCard(c, id)));
    }
    // ![[Board]]: a picture of the board with a diagram's buttons, and a link to it. The link stays if it can't be drawn.
    for (const el of root.querySelectorAll<HTMLElement>("[data-board-id]")) {
      const link = el.querySelector<HTMLAnchorElement>("a");
      void Promise.all([import("@/boards/boardPicture"), import("@pinmeld/docs/diagramTools")])
        .then(async ([{ boardPicture }, { addPictureTools }]) => {
          const board = await boardPicture(orgId, el.dataset.boardId ?? "", el.dataset.title ?? "");
          if (!link || !el.isConnected) return;
          showBoardPicture(el, link, board.svg);
          addPictureTools(el, board.picture);
        })
        .catch(() => undefined);
    }
    // ![[figma:…]]: the frame's picture, from a product the reader can see; the link to Figma otherwise.
    for (const el of root.querySelectorAll<HTMLElement>("[data-figma-file]")) {
      const space = spaceOf(props.tree, session.docId);
      void loadFigmaFrame(orgId, el.dataset.figmaFile ?? "", el.dataset.figmaNode ?? "", space).then(
        (frame) => el.isConnected && fillFigmaEmbed(el, frame),
      );
    }
    // ![[feed:…]]: the feed's newest entries, read by the server; the link to the feed otherwise.
    for (const el of root.querySelectorAll<HTMLElement>("[data-feed-url]")) {
      void loadFeed(orgId, el.dataset.feedUrl ?? "").then((loaded) => el.isConnected && fillFeedEmbed(el, loaded));
    }
    // ![[Doc]]: its text, kept up to date while it's showing.
    const stopEmbeds = showDocEmbeds(root);
    // Task links: the task's title and status.
    for (const el of root.querySelectorAll<HTMLAnchorElement>("a[data-task-key]")) {
      const key = el.dataset.taskKey ?? "";
      void loadTask(orgId, key).then((t) => fillTaskLink(el, t, key));
    }
    // Charts: live ones by name in the doc's space, frozen ones by id. Taken down before the next render.
    let undoCharts: (() => void) | undefined;
    let gone = false;
    if (root.querySelector(".doc-metric-embed")) {
      void import("@/metrics/DocChart").then(({ mountDocCharts }) => {
        if (gone) return;
        undoCharts = mountDocCharts(root, {
          space: { orgId, projectId: spaceOf(props.tree, session.docId) },
          docId: session.docId,
          freeze: canEdit ? freezeChart : undefined,
        });
      });
    }
    // Data sources' tables and diagrams, from their schema maps.
    let undoSchemas: (() => void) | undefined;
    if (root.querySelector(".doc-schema-embed")) {
      void import("@/metrics/schema/DocSchema").then(({ mountDocSchemas }) => {
        if (gone) return;
        undoSchemas = mountDocSchemas(root, { orgId, projectId: spaceOf(props.tree, session.docId) });
      });
    }
    // Maths, diagrams and code colours.
    void enhance(root, { toBoard: diagramToBoard.current && ((source) => diagramToBoard.current?.(source)) }).then(
      () => {
        const target = linkedDiagram.current && root.querySelector(`[data-diagram="${linkedDiagram.current}"]`);
        if (!target) return;
        linkedDiagram.current = null;
        target.scrollIntoView({ block: "center" });
      },
    );
    return () => {
      gone = true;
      stopEmbeds();
      undoCharts?.();
      undoSchemas?.();
    };
  }, [html]);

  // Freezing a live chart: its link becomes the snapshot's, for everyone.
  const freezeChart = (raw: string, snapshotId: string) => {
    const at = session.text.toString().indexOf(raw);
    if (at < 0) return;
    session.doc.transact(() => {
      session.text.delete(at, raw.length);
      session.text.insert(at, `![[snapshot:${snapshotId}]]`);
    });
  };

  // Ticking a checkbox ticks it in the doc's text, on its line, for everyone.
  const onChange = (e: ChangeEvent<HTMLDivElement>) => {
    const box = e.target as unknown as HTMLInputElement;
    if (!canEdit || !box.classList.contains("task-checkbox")) return;
    const text = session.text.toString();
    const next = setTaskChecked(text, Number(box.dataset.line), box.checked);
    const edit = next === null ? null : textEdit(text, next);
    if (!edit) return;
    session.doc.transact(() => {
      session.text.delete(edit.from, edit.to - edit.from);
      session.text.insert(edit.from, edit.insert);
    });
  };

  const onClick = (e: MouseEvent<HTMLDivElement>) => {
    const a = (e.target as Element).closest<HTMLAnchorElement>("a");
    if (!a) return;
    const href = a.getAttribute("href");
    if (a.dataset.tag) {
      e.preventDefault();
      onTag(a.dataset.tag);
    } else if (a.dataset.taskKey) {
      if (e.metaKey || e.ctrlKey || e.shiftKey) return;
      e.preventDefault();
      void openTask(orgId, a.dataset.taskKey, false);
    } else if (a.dataset.create !== undefined) {
      e.preventDefault();
      void openLink(a.dataset.create, null, false);
    } else if (href && (a.classList.contains("doc-wikilink") || (href.startsWith("/") && !a.target))) {
      if (e.metaKey || e.ctrlKey || e.shiftKey) return;
      e.preventDefault();
      navigate(href);
    }
  };

  return (
    <div
      ref={ref}
      className="doc-reading"
      onClick={onClick}
      onChange={onChange}
      onMouseMove={pointer.move}
      onMouseLeave={pointer.leave}
      // biome-ignore lint/security/noDangerouslySetInnerHtml: rendered by renderMarkdown, which escapes all raw HTML
      dangerouslySetInnerHTML={{
        __html: html || `<p class="text-muted-foreground">${escapeHtml("This doc is empty.")}</p>`,
      }}
    />
  );
}

/** A board's picture in a doc: the SVG, then the board's name, leading to it. */
function showBoardPicture(el: HTMLElement, link: HTMLAnchorElement, svg: string) {
  const caption = document.createElement("a");
  caption.className = "doc-wikilink doc-board-caption";
  caption.href = link.getAttribute("href") ?? "#";
  caption.textContent = `Open the board: ${link.textContent ?? ""}`;
  el.classList.add("doc-board-picture");
  // Drawn by boardSvg, which escapes everything people wrote; pictures in it are data: URLs of the board's own images.
  el.innerHTML = svg;
  el.append(caption);
}

/** Shares this person's pointer while they read, as a text position (throttled), like the editor does. */
function useReadingPointer(
  session: DocSession,
  ref: RefObject<HTMLDivElement | null>,
  onPointer: DocReadingProps["onPointer"],
) {
  const timer = useRef(0);
  const last = useRef({ x: 0, y: 0 });
  // Gone from others' screens when reading stops (switching to editing, or leaving the doc).
  useEffect(
    () => () => {
      clearTimeout(timer.current);
      timer.current = 0;
      onPointer?.(null);
    },
    [onPointer],
  );
  return {
    move: (e: MouseEvent<HTMLDivElement>) => {
      last.current = { x: e.clientX, y: e.clientY };
      if (!onPointer || timer.current) return;
      timer.current = window.setTimeout(() => {
        timer.current = 0;
        const root = ref.current;
        if (!root) return;
        const text = session.text.toString();
        const { x, y } = last.current;
        const pos = textPosAtPoint(root, text, x, y);
        const coords = pos === null ? null : coordsInReading(root, text, pos);
        if (pos === null || !coords) return;
        onPointer({ pos, dx: Math.round(x - coords.left), dy: Math.round(y - coords.top) });
      }, POINTER_EVERY_MS);
    },
    leave: () => {
      clearTimeout(timer.current);
      timer.current = 0;
      onPointer?.(null);
    },
  };
}

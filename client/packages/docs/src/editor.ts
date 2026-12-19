import { autocompletion } from "@codemirror/autocomplete";
import { defaultKeymap, indentWithTab } from "@codemirror/commands";
import { markdown, markdownLanguage } from "@codemirror/lang-markdown";
import { syntaxHighlighting } from "@codemirror/language";
import { Compartment, EditorState } from "@codemirror/state";
import { drawSelection, dropCursor, EditorView, keymap, placeholder } from "@codemirror/view";
import { yCollab, yUndoManagerKeymap } from "y-codemirror.next";
import * as Y from "yjs";
import { commentUrlPattern, figmaFrameOf, figmaUrl, parseLink } from "./docMarkdown";
import { linkCompletion, mentionCompletion, metricCompletion, taskCompletion } from "./editor/completions";
import {
  chartChips,
  commentChips,
  linkMarks,
  logicMarks,
  mentionChips,
  openModifier,
  tagMarks,
  taskChips,
} from "./editor/decorations";
import { diagramPreviews } from "./editor/diagramPreview";
import type { DocEditor, EditorHooks, EditorSession } from "./editor/hooks";
import { obsidianStyle, theme } from "./editor/theme";
import { applyFormat } from "./formatting";
import { DATA_PICTURE, dataUrlPicture, PICTURE_TYPES, pictureName, preparePicture } from "./pictures";
import { VIDEO_TYPES } from "./videoLinks";

export type { DocEditor, EditorHooks, EditorSession } from "./editor/hooks";

/**
 * The docs editor: CodeMirror on the doc's shared Yjs text, with Markdown highlighting, everyone's carets, [[link]] and
 * @mention suggestions, chips for linked comments and people, and live diagram previews. The pieces are in editor/.
 */

/** Pointer positions are sent to others at most this often. */
const POINTER_EVERY_MS = 50;

export function createEditor(parent: HTMLElement, session: EditorSession, hooks: EditorHooks): DocEditor {
  const editable = new Compartment();
  const undoManager = new Y.UndoManager(session.text);
  const events = editorEvents(hooks);

  const view = new EditorView({
    parent,
    state: EditorState.create({
      doc: session.text.toString(),
      extensions: [
        // Formatting shortcuts first, so Ctrl/⌘+I is italic rather than CodeMirror's "select parent syntax".
        keymap.of([
          { key: "Mod-b", run: (v) => applyFormat(v, "bold") },
          { key: "Mod-i", run: (v) => applyFormat(v, "italic") },
          { key: "Mod-e", run: (v) => applyFormat(v, "code") },
          ...yUndoManagerKeymap,
          ...defaultKeymap,
          indentWithTab,
        ]),
        drawSelection(),
        dropCursor(),
        EditorView.lineWrapping,
        markdown({ base: markdownLanguage }),
        syntaxHighlighting(obsidianStyle),
        yCollab(session.text, session.awareness, { undoManager }),
        editable.of(editableExtensions(session.canEdit)),
        placeholder(session.canEdit ? "Start writing. [[ links a doc, # adds a tag." : "This doc is empty."),
        // Suggestions start 40 ms after a keystroke rather than CodeMirror's 100. Any edit that isn't the user's own
        // typing, such as a collaborator's arriving, restarts that wait (and cancels a lookup in progress), so a short
        // wait still finishes between the batches of others' edits, which arrive about every 250 ms.
        autocompletion({
          override: [taskCompletion(hooks), metricCompletion(hooks), linkCompletion(hooks), mentionCompletion(hooks)],
          icons: false,
          activateOnTypingDelay: 40,
        }),
        linkMarks,
        logicMarks,
        tagMarks,
        commentChips(hooks),
        taskChips(hooks),
        chartChips(),
        mentionChips(hooks),
        diagramPreviews({ toBoard: hooks.diagramToBoard }),
        events.extension,
        theme,
      ],
    }),
  });

  return {
    view,
    setEditable: (value) => view.dispatch({ effects: editable.reconfigure(editableExtensions(value)) }),
    refreshChips: () => view.dispatch({ effects: [] }),
    destroy: () => {
      events.dispose();
      undoManager.destroy();
      view.destroy();
    },
  };
}

function editableExtensions(value: boolean) {
  return [EditorView.editable.of(value), EditorState.readOnly.of(!value)];
}

/**
 * ⌘/Ctrl+click opens links; pointer moves are shared (throttled) as a text position; a pasted link to a page comment
 * becomes [[comment:…]], and one to a Figma frame ![[figma:…]].
 */
/** The biggest .json file dropped in as a data block (as docLogic.ts reads them). */
const MAX_JSON_BYTES = 256 * 1024;

/**
 * A dropped .json file as a ```json data=name block, named after the file. Valid JSON is tidily indented; anything else
 * goes in as it is, and the reading view says what's wrong with it. Too big a file is a warning instead.
 */
async function jsonDataBlock(file: File): Promise<string> {
  if (file.size > MAX_JSON_BYTES)
    return `> [!warning] ${file.name} is too big to add\n> Data blocks can be at most ${MAX_JSON_BYTES / 1024} KB.`;
  const text = await file.text();
  let body = text.trim();
  try {
    body = JSON.stringify(JSON.parse(text), null, 2);
  } catch {
    // shown as it is: the reading view says it isn't valid JSON
  }
  const base = file.name
    .replace(/\.json$/i, "")
    .replace(/[^A-Za-z0-9_]+/g, "_")
    .replace(/^_+|_+$/g, "");
  const name = /^[A-Za-z_]/.test(base) ? base : `data_${base || "file"}`;
  return `\`\`\`json data=${name}\n${body}\n\`\`\``;
}

let uploads = 0;

/**
 * Puts `insert` in place of `from`–`to`, its pictures (and videos) uploading: each `#uploading-N` address in it (N an index into
 * `pictures`) becomes the picture's own address once it's kept. One that can't be kept becomes a note saying why. The
 * placeholders are found again by their address, so edits made meanwhile (by anyone) don't matter.
 */
function putPictures(
  view: EditorView,
  hooks: EditorHooks,
  from: number,
  to: number,
  insert: string,
  pictures: { blob: Blob; name: string }[],
) {
  const tags = pictures.map(() => `#uploading-${Date.now().toString(36)}-${++uploads}`);
  const text = insert.replace(/#uploading-(\d+)/g, (_, n: string) => tags[Number(n)] ?? "");
  view.dispatch({ changes: { from, to, insert: text }, selection: { anchor: from + text.length } });
  pictures.forEach(({ blob, name }, i) => {
    const tag = tags[i]!;
    const replace = (pattern: RegExp, by: string) => {
      const doc = view.state.doc.toString();
      const found = pattern.exec(doc);
      if (found) view.dispatch({ changes: { from: found.index, to: found.index + found[0].length, insert: by } });
    };
    void keepFile(hooks, blob).then(
      (url) => replace(new RegExp(`${escapeRegExp(tag)}(?![\\w-])`), url),
      (error: unknown) =>
        replace(
          new RegExp(
            `!\\[[^\\]\\n]*\\]\\(${escapeRegExp(tag)}\\)|!\\[\\[video:${escapeRegExp(tag)}(?:\\|[^\\]\\n]*)?\\]\\]`,
          ),
          `*(${name} couldn't be added: ${(error as Error).message || "the upload failed"})*`,
        ),
    );
  });
}

const escapeRegExp = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");

/** Uploads a picture or a video, and returns its address. */
async function keepFile(hooks: EditorHooks, file: Blob): Promise<string> {
  const video = VIDEO_TYPES.includes(file.type);
  const upload = video ? hooks.uploadVideo : hooks.uploadPicture;
  if (!upload) throw new Error("files can't be added here");
  return upload(video ? file : await preparePicture(file));
}

/** Pictures and videos among pasted or dropped files. */
const pictureFiles = (files: FileList | undefined, hooks: EditorHooks) =>
  [...(files ?? [])].filter(
    (f) =>
      (hooks.uploadPicture && PICTURE_TYPES.includes(f.type)) || (hooks.uploadVideo && VIDEO_TYPES.includes(f.type)),
  );

/** Dropped or pasted files, each on its own line: pictures as `![name](…)`, videos as `![[video:…|name]]`. */
function putPictureFiles(view: EditorView, hooks: EditorHooks, at: number, files: File[]) {
  const line = view.state.doc.lineAt(Math.min(at, view.state.doc.length));
  const before = line.length && at > line.from ? "\n" : "";
  const markdown = files
    .map((f, i) =>
      VIDEO_TYPES.includes(f.type)
        ? `![[video:#uploading-${i}|${pictureName(f.name).replaceAll("|", " ")}]]`
        : `![${pictureName(f.name)}](#uploading-${i})`,
    )
    .join("\n");
  putPictures(
    view,
    hooks,
    at,
    at,
    `${before}${markdown}\n`,
    files.map((f) => ({ blob: f, name: f.name || "picture" })),
  );
}

function editorEvents(hooks: EditorHooks) {
  let pointerTimer = 0;
  const extension = EditorView.domEventHandlers({
    click(event) {
      const el = (event.target as Element).closest<HTMLElement>(".cm-wikilink");
      if (!el || !openModifier(event)) return false;
      const link = parseLink(el.dataset.link ?? "", false, 0, 0);
      // A countdown goes nowhere.
      if (!link || link.countdown) return false;
      event.preventDefault();
      if (link.commentId) hooks.openComment(link.commentId);
      else if (link.taskKey) hooks.openTask?.(link.taskKey, event.shiftKey);
      else if (link.figma) window.open(figmaUrl(link.figma), "_blank", "noopener,noreferrer");
      else if (link.feed) window.open(link.feed.url, "_blank", "noopener,noreferrer");
      else if (link.video) window.open(link.video.url, "_blank", "noopener,noreferrer");
      else hooks.openLink(link, event.shiftKey);
      return true;
    },
    mousemove(event, view) {
      if (pointerTimer) return false;
      pointerTimer = window.setTimeout(() => {
        pointerTimer = 0;
        const pos = view.posAtCoords({ x: event.clientX, y: event.clientY }, false);
        const coords = view.coordsAtPos(pos);
        if (!coords) return;
        hooks.onPointer({
          pos,
          dx: Math.round(event.clientX - coords.left),
          dy: Math.round(event.clientY - coords.top),
        });
      }, POINTER_EVERY_MS);
      return false;
    },
    mouseleave() {
      hooks.onPointer(null);
      return false;
    },
    drop(event, view) {
      // Pictures and videos are kept as files, and linked where they're dropped.
      const pictures = pictureFiles(event.dataTransfer?.files, hooks);
      if (pictures.length && view.state.facet(EditorView.editable)) {
        event.preventDefault();
        const pos = view.posAtCoords({ x: event.clientX, y: event.clientY }) ?? view.state.selection.main.head;
        putPictureFiles(view, hooks, pos, pictures);
        return true;
      }
      // A .json file becomes a data block where it's dropped, for {{ }} and {% for %} to read.
      const file = [...(event.dataTransfer?.files ?? [])].find(
        (f) => f.type === "application/json" || f.name.toLowerCase().endsWith(".json"),
      );
      if (!file || !view.state.facet(EditorView.editable)) return false;
      event.preventDefault();
      const pos = view.posAtCoords({ x: event.clientX, y: event.clientY }) ?? view.state.selection.main.head;
      void jsonDataBlock(file).then((block) => {
        const line = view.state.doc.lineAt(Math.min(pos, view.state.doc.length));
        // On a line of its own, after the line it was dropped on.
        const at = line.to;
        const insert = `${line.length ? "\n" : ""}${block}\n`;
        view.dispatch({ changes: { from: at, insert }, selection: { anchor: at + insert.length } });
      });
      return true;
    },
    paste(event, view) {
      if (hooks.uploadPicture && view.state.facet(EditorView.editable)) {
        const { from, to } = view.state.selection.main;
        // A copied picture (a screenshot, an image from a page) is kept as a file.
        const pictures = pictureFiles(event.clipboardData?.files, hooks);
        if (pictures.length) {
          event.preventDefault();
          view.dispatch({ changes: { from, to } });
          putPictureFiles(view, hooks, from, pictures);
          return true;
        }
        // So is Markdown with the picture in it (![…](data:image/…)): it would be copied into every edit and history entry.
        const raw = event.clipboardData?.getData("text/plain") ?? "";
        const found = [...raw.matchAll(DATA_PICTURE)]
          .map((m) => ({ match: m[0], blob: dataUrlPicture(m[0]) }))
          .filter((p): p is { match: string; blob: Blob } => p.blob !== null);
        if (found.length) {
          event.preventDefault();
          let n = 0;
          const insert = raw.replace(DATA_PICTURE, (m) => (dataUrlPicture(m) ? `#uploading-${n++}` : m));
          putPictures(
            view,
            hooks,
            from,
            to,
            insert,
            found.map((p) => ({ blob: p.blob, name: "picture" })),
          );
          return true;
        }
      }
      const text = event.clipboardData?.getData("text/plain").trim() ?? "";
      // A Figma frame's address shows the frame.
      const frame = figmaFrameOf(text);
      if (frame) {
        event.preventDefault();
        view.dispatch(view.state.replaceSelection(`![[figma:${frame.fileKey}/${frame.nodeId}]]`));
        return true;
      }
      const id = commentUrlPattern().exec(text)?.[1];
      if (!id) return false;
      event.preventDefault();
      view.dispatch(view.state.replaceSelection(`[[comment:${id.toLowerCase()}]]`));
      return true;
    },
  });
  return { extension, dispose: () => clearTimeout(pointerTimer) };
}

/**
 * Finishes a rendered doc (from reading.ts): draws $maths$ with KaTeX, mermaid diagrams, colours code, starts
 * countdowns and puts in videos' players. Each library is loaded only when a doc first needs it, so docs without them cost nothing.
 *
 * Safety: KaTeX runs with trust off (no \href, \url or HTML); mermaid runs in its strict security mode (see diagrams.ts),
 * which escapes labels and sanitises the SVG it makes; highlight.js only wraps text it has escaped.
 */

import { startCountdowns } from "./countdown";
import { type DiagramError, describeError, onDiagramThemeChange, renderDiagram } from "./diagrams";
import { addDiagramTools, type DiagramHooks, diagramErrorNote } from "./diagramTools";
import { startVideos } from "./videos";

export type { DiagramHooks } from "./diagramTools";

/**
 * Finishes the doc in `root`. `hooks` are what the app can do with its diagrams (such as make a board of a flowchart).
 */
export async function enhance(root: HTMLElement, hooks: DiagramHooks = {}): Promise<void> {
  startCountdowns(root);
  startVideos(root);
  await Promise.all([maths(root), diagrams(root, hooks), code(root)]);
}

async function maths(root: HTMLElement): Promise<void> {
  const elements = root.querySelectorAll<HTMLElement>(".math[data-tex]:not([data-done])");
  if (elements.length === 0) return;
  const [{ default: katex }] = await Promise.all([import("katex"), import("katex/dist/katex.min.css")]);
  for (const el of elements) {
    katex.render(el.dataset.tex ?? "", el, {
      displayMode: el.classList.contains("math-block"),
      throwOnError: false,
      trust: false,
      strict: "ignore",
    });
    el.dataset.done = "";
  }
}

/** Each drawn diagram's hooks, so it can be redrawn with them when the theme changes. */
const diagramHooks = new WeakMap<HTMLElement, DiagramHooks>();
let watchingTheme = false;

async function diagrams(root: HTMLElement, hooks: DiagramHooks): Promise<void> {
  // Numbered from 1 in the doc's order, as the server counts them (diagram problems, links with ?diagram=2), so a
  // browser can find one: [data-diagram="2"].
  root.querySelectorAll<HTMLElement>(".mermaid-diagram[data-source]").forEach((el, i) => {
    el.dataset.diagram = String(i + 1);
  });
  const elements = root.querySelectorAll<HTMLElement>(".mermaid-diagram[data-source]:not([data-done])");
  if (elements.length === 0) return;
  // Diagrams on the page are redrawn in the new colours when the theme changes.
  if (!watchingTheme) {
    watchingTheme = true;
    onDiagramThemeChange(() => {
      for (const el of document.querySelectorAll<HTMLElement>(".mermaid-diagram[data-source][data-done]")) {
        void drawDiagram(el, diagramHooks.get(el) ?? {});
      }
    });
  }
  await Promise.all([...elements].map((el) => drawDiagram(el, hooks)));
}

async function drawDiagram(el: HTMLElement, hooks: DiagramHooks): Promise<void> {
  const source = el.dataset.source ?? "";
  el.dataset.done = "";
  diagramHooks.set(el, hooks);
  try {
    const svg = await renderDiagram(source);
    if (el.dataset.source !== source) return;
    el.innerHTML = svg;
    el.classList.remove("has-error");
    addDiagramTools(el, source, hooks);
  } catch (e) {
    // Leave the diagram's text showing, with why it couldn't be drawn and on which line.
    if (el.dataset.source !== source) return;
    showDiagramError(el, describeError(e), source);
  }
}

/** The diagram's text, with the line that's wrong marked, and what's wrong. */
function showDiagramError(el: HTMLElement, error: DiagramError, source: string) {
  el.classList.add("has-error");
  const pre = document.createElement("pre");
  const code = document.createElement("code");
  source.split("\n").forEach((text, i, lines) => {
    if (i === lines.length - 1 && text === "") return;
    const line = document.createElement("span");
    line.className = error.line === i + 1 ? "diagram-line diagram-line-error" : "diagram-line";
    line.textContent = `${text}\n`;
    code.append(line);
  });
  pre.append(code);
  el.replaceChildren(pre, diagramErrorNote(error));
}

async function code(root: HTMLElement): Promise<void> {
  const elements = root.querySelectorAll<HTMLElement>("pre code[class*='language-']:not([data-highlighted])");
  if (elements.length === 0) return;
  const { default: hljs } = await import("highlight.js/lib/common");
  for (const el of elements) {
    const language = /language-([\w+#-]+)/.exec(el.className)?.[1];
    if (language && hljs.getLanguage(language)) hljs.highlightElement(el);
  }
}

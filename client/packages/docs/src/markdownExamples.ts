/**
 * The markdown cheat sheet's examples, shared by the viewer's cheat sheet (MarkdownGuide.tsx) and the showcase site's.
 * Plain data: what to type, notes, and which formatting action (formatting.ts) inserts it.
 */
import type { FormatId } from "./formatting";

export interface MarkdownExample {
  label: string;
  /** What to type. Copied as is, unless `copy` is false (things you don't type, like a mention picked from a list). */
  snippet: string;
  copy?: boolean;
  /** HTML shown instead of rendering the snippet, where a rendered example wouldn't help (our own, never user text). */
  preview?: string;
  note?: string;
  /** What Insert does to the editor's selection (see formatting.ts). */
  format?: FormatId;
}

/**
 * Everything docs understand. Previews are drawn by the reading view's own renderer (reading.ts), so they show exactly
 * what a doc will look like. Only what renders is listed.
 */
export const MARKDOWN_EXAMPLES: { title: string; examples: MarkdownExample[] }[] = [
  {
    title: "Text",
    examples: [
      { label: "Bold", snippet: "**bold**", format: "bold" },
      { label: "Italic", snippet: "*italic*", format: "italic" },
      { label: "Bold and italic", snippet: "***both***" },
      { label: "Strikethrough", snippet: "~~no longer true~~", format: "strike" },
      { label: "Highlight", snippet: "==the important bit==", format: "highlight" },
      { label: "Inline code", snippet: "`npm run build`", format: "code" },
    ],
  },
  {
    title: "Headings",
    examples: [
      { label: "Heading 1", snippet: "# Release plan", format: "h1" },
      { label: "Heading 2", snippet: "## Before launch", format: "h2" },
      { label: "Heading 3", snippet: "### Checks", format: "h3" },
    ],
  },
  {
    title: "Checkboxes, lists and callouts",
    examples: [
      {
        label: "Checkboxes",
        snippet: "- [ ] Retest on Safari\n- [x] Fix the banner",
        format: "task",
        note: "Insert puts a checkbox before every selected line. Tick them in the reading view.",
      },
      { label: "Bulleted list", snippet: "- Checkout\n- Cart\n  - Nested: indent two spaces", format: "bullet" },
      { label: "Numbered list", snippet: "1. Reproduce\n2. Fix\n3. Retest", format: "numbered" },
      { label: "Quote", snippet: "> Works on my machine.", format: "quote" },
      {
        label: "Callout",
        snippet: "> [!warning] Before release\n> Check Safari and Firefox.",
        format: "callout",
        note: "Kinds: note, tip, success, question, warning, danger, bug, example, quote, important.",
      },
      { label: "Divider", snippet: "---", format: "divider" },
    ],
  },
  {
    title: "Links, images, tables and code",
    examples: [
      { label: "Link", snippet: "[Pinmeld](https://pinmeld.online)", format: "link" },
      { label: "Bare address", snippet: "https://pinmeld.online", note: "Becomes a link by itself." },
      {
        label: "Image",
        snippet: "![Checkout on iPhone SE](https://example.com/checkout.png)",
        preview: '<span class="muted">Shows the image (https addresses only).</span>',
      },
      {
        label: "Table",
        snippet: "| Page | Status |\n| --- | --- |\n| Checkout | Fixed |\n| Cart | Open |",
        format: "table",
        note: "Select lines split by commas or tabs (say, pasted from a spreadsheet) and Insert turns them into a table.",
      },
      {
        label: "Code block",
        snippet: "```js\nconst total = items.reduce((sum, i) => sum + i.price, 0);\n```",
        format: "codeblock",
        note: "Name the language after ``` for colours.",
      },
    ],
  },
  {
    title: "Diagrams, maths and more",
    examples: [
      {
        label: "Diagram",
        snippet:
          "```mermaid\nflowchart LR\n  A[Report] --> B{Can reproduce?}\n  B -- Yes --> C[Fix]\n  B -- No --> D[Ask]\n```",
        format: "mermaid",
        note: "Flowcharts, sequence diagrams, Gantt charts and more: mermaid.js.org",
      },
      {
        label: "Animated arrows",
        snippet:
          "```mermaid\nflowchart LR\n  A[Request] e1@--> B[Queue]\n  B e2@--> C[Worker]\n  e1@{ animate: true }\n  e2@{ animation: slow }\n```",
        note: "Give an arrow an id (e1@-->), then animate it. Or use the ✨ button on a diagram in the editor to animate them all.",
      },
      { label: "Maths", snippet: "$E = mc^2$", format: "math" },
      { label: "Maths block", snippet: "$$\n\\sum_{i=1}^{n} i = \\frac{n(n+1)}{2}\n$$" },
      { label: "Footnote", snippet: "Tested on Safari.[^1]\n\n[^1]: Version 17, on an iPhone SE.", format: "footnote" },
      { label: "Emoji", snippet: ":rocket: :white_check_mark: :warning:" },
    ],
  },
  {
    title: "Pinmeld",
    examples: [
      {
        label: "Link a doc",
        snippet: "[[Roadmap]]",
        format: "doclink",
        note: "Type [[ for suggestions. A doc that doesn't exist yet can be created from the link.",
      },
      { label: "In a folder", snippet: "[[Planning/Roadmap]]" },
      { label: "To a heading", snippet: "[[Roadmap#Before launch]]" },
      { label: "With your own text", snippet: "[[Roadmap|the plan]]" },
      { label: "Tag", snippet: "#launch", format: "tag", note: "No space after #, or it's a heading." },
      {
        label: "Mention someone",
        snippet: "Type @ and pick a person",
        copy: false,
        format: "mention",
        preview: '<span class="doc-mention">@Alex</span>',
        note: "They're notified.",
      },
      {
        label: "Page comment",
        snippet: "Paste a link to a page comment",
        copy: false,
        preview: '<span class="muted">Shows the comment as a card, kept up to date.</span>',
        note: "Stored as [[comment:…]].",
      },
      {
        label: "Video",
        snippet: "![[video:https://www.youtube.com/watch?v=aqz-KE-bpKQ|Demo]]",
        preview: '<span class="muted">Plays the video in the doc.</span>',
        note: "YouTube, Vimeo, or the https address of an MP4 or WebM file. Or drop a video file into the editor. Without the ! it's a link.",
      },
      {
        label: "Countdown",
        snippet: "![[countdown:2027-01-31 17:00|Launch]]",
        note: "Ticks while the doc is open. Without the ! it's in the line. Add UTC or +01:00 so everyone counts to the same moment.",
      },
    ],
  },
  {
    title: "Logic and data",
    examples: [
      {
        label: "Values",
        snippet: "---\nplan: pro\nseats: 12\n---\nOn {{ plan }}: {{ seats * 8 }} a month.",
        note: "A header at the very top: --- then key: value lines then ---. It's hidden when reading; {{ }} shows a value or a sum.",
      },
      {
        label: "If",
        snippet:
          '---\nplan: pro\n---\n{% if plan == "pro" %}\nYou get single sign-on.\n{% elif plan == "team" %}\nAsk us about single sign-on.\n{% else %}\nUpgrade for single sign-on.\n{% endif %}',
        note: "Each {% %} on a line of its own. Compare with == != < > <= >= and in; combine with and, or, not.",
      },
      {
        label: "For each",
        snippet: '{% for step in ["Design", "Build", "Ship"] %}\n1. {{ step }}\n{% endfor %}',
        note: "Add limit: 5, offset: 2 or reversed. Inside: loop.index, loop.first, loop.last. {% else %} shows when there's nothing.",
      },
      {
        label: "Data",
        snippet:
          '```json data=prices\n[{"plan": "Basic", "cost": 5}, {"plan": "Pro", "cost": 12}]\n```\n{% for p in prices %}\n- {{ p.plan }}: {{ p.cost }} a month\n{% endfor %}',
        note: "JSON folded away under its name. Drop a .json file into the editor to add one.",
      },
      {
        label: "Docs",
        snippet: '{% for d in sort_by(docs("#launch"), "title") %}\n- {{ d }} (updated {{ d.updated }})\n{% endfor %}',
        preview:
          '<ul><li><a class="doc-wikilink" href="#">Launch checklist</a> (updated 2026-12-10)</li><li><a class="doc-wikilink" href="#">Press kit</a> (updated 2026-12-02)</li></ul>',
        note: 'docs() is every doc you can open; docs("#tag") or docs("Folder/") narrow it. Each has title, folder, tags, kind and updated.',
      },
      {
        label: "Tasks",
        snippet:
          '{% for t in where(tasks("Website"), "done", false) limit: 10 %}\n- {{ t }}: {{ t.column }}, due {{ default(t.due, "whenever") }}\n{% else %}\nAll done!\n{% endfor %}',
        preview:
          '<ul><li><a class="doc-task-link" href="#">WEB-12 Fix the nav on Safari</a>: In progress, due 2026-12-20</li></ul>',
        note: 'tasks("Kanban") is that kanban\'s tasks; tasks() is every open task. Fields: key, title, column, status, done, type, priority, due, assignees, tags.',
      },
      {
        label: "Board cards",
        snippet: '{% for c in where(board("Launch map"), "type", "note") %}\n> {{ c.text }}\n{% endfor %}',
        preview: "<blockquote><p>Ship the pricing page first</p></blockquote>",
        note: "Each card has type (note, doc, task, link, column, image), column, and text, title, key or url.",
      },
      {
        label: "Functions",
        snippet:
          '{{ round(4.567, 1) }} · {{ len(tasks("Website")) }} tasks · {{ days_until("2027-01-31") }} days to go',
        preview: "4.6 · 24 tasks · 49 days to go",
        note: "round floor ceil abs min max sum len upper lower join map where sort sort_by reverse unique default days_until; today is today's date.",
      },
    ],
  },
];
